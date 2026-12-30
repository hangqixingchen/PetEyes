using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PetEyes;

internal sealed class UsageInfo
{
    public int Prompt;
    public int Completion;
    public int CacheHit;
    public int CacheMiss;
    public bool Searched;
    public bool HasUsage;

    public double Cost(bool peak, PricesCfg p)
    {
        var hit = CacheHit > 0 ? CacheHit : 0;
        var miss = CacheMiss > 0 ? CacheMiss : Math.Max(0, Prompt - hit);
        return ((peak ? p.InHitPeak : p.InHitIdle) * hit
                + (peak ? p.InMissPeak : p.InMissIdle) * miss
                + (peak ? p.OutPeak : p.OutIdle) * Completion) / 1_000_000.0;
    }
}

internal sealed class ToolCallAcc
{
    public string Id = "";
    public string Name = "";
    public readonly StringBuilder Args = new();
}

internal static class Relay
{
    private static readonly Regex DsTag = new(@"<ds_system>[\s\S]*?</ds_system>", RegexOptions.Compiled);
    private static readonly Regex SourceTail = new(@"(?m)\n*[\*【\[]?\s*(来源|参考|出处)\s*[\*】\]]?\s*[：:][\s\S]*$", RegexOptions.Compiled);

    /// <summary>模型把"内心戏"写进正文时的特征句，按行剔除。</summary>
    private static readonly string[] MetaMarkers =
    {
        "用户想知道", "我不应该", "按角色设定", "我应该直接说", "上下文里没有", "我应该先", "根据角色设定"
    };

    /// <summary>
    /// 读取上游 SSE，收集内容后一次性下发（桌宠回复很短，缓冲几乎无感），
    /// 好处是能统一清掉内心独白、服务端状态标签、模型自己写的重复"来源"行。
    /// </summary>
    public static async Task<(UsageInfo usage, string text)> StreamAsync(
        Stream upstream,
        Conn conn,
        bool appendCitations,
        List<SearchHit>? preSources = null)
    {
        using var reader = new StreamReader(upstream, Encoding.UTF8);
        var usage = new UsageInfo();
        var buffer = new StringBuilder();
        var citations = new List<(string Title, string Url)>();
        var toolSources = new List<(string Title, string Url)>();
        var toolCalls = new SortedDictionary<int, ToolCallAcc>();
        string id = "", model = "";
        long created = 0;

        while (true)
        {
            var line = await reader.ReadLineAsync();
            if (line is null) break;
            if (line.Length == 0) continue;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var payload = line[5..].Trim();
            if (payload.Length == 0) continue;
            if (payload == "[DONE]") break;

            JsonObject node;
            try { node = JsonNode.Parse(payload)!.AsObject(); }
            catch { continue; }

            id = node["id"]?.GetValue<string>() ?? id;
            model = node["model"]?.GetValue<string>() ?? model;
            if (node["created"] is JsonValue cv && cv.TryGetValue<long>(out var cr)) created = cr;

            if (node["usage"] is JsonObject u && !usage.HasUsage) ReadUsage(u, usage);

            if (node["choices"] is not JsonArray choices || choices.Count == 0) continue;
            if (choices[0] is not JsonObject ch) continue;

            var delta = ch["delta"] as JsonObject;

            if (delta?["annotations"] is JsonArray anns)
            {
                foreach (var a in anns)
                {
                    var c = a?["url_citation"];
                    var url = c?["url"]?.GetValue<string>();
                    var title = c?["title"]?.GetValue<string>() ?? url ?? "";
                    if (!string.IsNullOrEmpty(url) && citations.All(x => x.Url != url))
                        citations.Add((title, url));
                }
            }

            if (ch["server_tool_event"] is JsonObject evt
                && evt["type"]?.GetValue<string>() == "call_completed"
                && evt["call"]?["sources"] is JsonArray sources)
            {
                foreach (var s in sources)
                {
                    var url = s?["url"]?.GetValue<string>();
                    var title = s?["title"]?.GetValue<string>() ?? url ?? "";
                    if (!string.IsNullOrEmpty(url) && toolSources.All(x => x.Url != url))
                        toolSources.Add((title, url));
                }
            }

            if (delta?["tool_calls"] is JsonArray tcs)
            {
                foreach (var t in tcs)
                {
                    if (t is not JsonObject call) continue;
                    var idx = call["index"] is JsonValue iv0 && iv0.TryGetValue<int>(out var i0) ? i0 : 0;
                    if (!toolCalls.TryGetValue(idx, out var acc))
                    {
                        acc = new ToolCallAcc();
                        toolCalls[idx] = acc;
                    }
                    if (call["id"] is JsonValue idv && idv.TryGetValue<string>(out var ids) && !string.IsNullOrEmpty(ids))
                        acc.Id = ids;
                    var fn = call["function"];
                    if (fn?["name"] is JsonValue nv && nv.TryGetValue<string>(out var ns2) && !string.IsNullOrEmpty(ns2))
                        acc.Name = ns2;
                    if (fn?["arguments"] is JsonValue av && av.TryGetValue<string>(out var args))
                        acc.Args.Append(args);
                }
            }

            if (delta?["content"] is JsonValue contentValue
                && contentValue.TryGetValue<string>(out var cs) && !string.IsNullOrEmpty(cs))
                buffer.Append(cs);
        }

        var hasSources = (preSources is { Count: > 0 }) || citations.Count > 0 || toolSources.Count > 0;
        var text = Sanitize(buffer.ToString(), hasSources);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // 正文一次性下发
        if (text.Length > 0)
        {
            var chunk = Chunk(id, model, created == 0 ? now : created,
                new JsonObject { ["content"] = text }, null);
            await conn.WriteSseAsync(chunk.ToJsonString());
        }

        // 工具调用：合并分片后整块重发（模组靠它执行桌宠动作）
        if (toolCalls.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var (idx, acc) in toolCalls)
            {
                arr.Add(new JsonObject
                {
                    ["index"] = idx,
                    ["id"] = string.IsNullOrEmpty(acc.Id) ? $"call_peteyes_{idx}" : acc.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = acc.Name,
                        ["arguments"] = acc.Args.ToString()
                    }
                });
            }
            var tcChunk = Chunk(id, model, created == 0 ? now : created,
                new JsonObject { ["tool_calls"] = arr }, null);
            await conn.WriteSseAsync(tcChunk.ToJsonString());

            var tcStop = Chunk(id, model, created == 0 ? now : created, new JsonObject(), "tool_calls");
            await conn.WriteSseAsync(tcStop.ToJsonString());
        }
        else if (text.Length == 0)
        {
            var chunk = Chunk(id, model, created == 0 ? now : created,
                new JsonObject { ["content"] = "（没收到内容）" }, "stop");
            await conn.WriteSseAsync(chunk.ToJsonString());
        }

        // 来源
        var finalSources = new List<(string Title, string Url)>();
        if (citations.Count > 0) finalSources.AddRange(citations);
        else if (toolSources.Count > 0) finalSources.AddRange(toolSources);
        else if (preSources is { Count: > 0 }) finalSources.AddRange(preSources.Select(h => (h.Title, h.Url)));

        if (appendCitations && finalSources.Count > 0)
        {
            var tail = preSources is { Count: > 0 } && citations.Count == 0 && toolSources.Count == 0
                ? RenderSourcesFromHits(preSources)
                : RenderSources(finalSources);
            if (tail.Length > 0)
            {
                var chunk = Chunk(id, model, created == 0 ? now : created,
                    new JsonObject { ["content"] = "\n" + tail }, null);
                await conn.WriteSseAsync(chunk.ToJsonString());
                text += "\n" + tail;
            }
        }

        // 结束标记
        if (toolCalls.Count == 0)
        {
            var stop = Chunk(id, model, created == 0 ? now : created, new JsonObject(), "stop");
            await conn.WriteSseAsync(stop.ToJsonString());
        }

        if (usage.HasUsage)
        {
            var usageChunk = new JsonObject
            {
                ["id"] = id,
                ["object"] = "chat.completion.chunk",
                ["created"] = created == 0 ? now : created,
                ["model"] = string.IsNullOrEmpty(model) ? "deepseek-flash" : model,
                ["choices"] = new JsonArray(),
                ["usage"] = UsageNode(usage)
            };
            await conn.WriteSseAsync(usageChunk.ToJsonString());
        }

        await conn.WriteRawAsync("data: [DONE]\n\n");
        return (usage, text);
    }

    private static JsonObject Chunk(string id, string model, long created, JsonObject delta, string? finish) => new()
    {
        ["id"] = string.IsNullOrEmpty(id) ? "peteyes" : id,
        ["object"] = "chat.completion.chunk",
        ["created"] = created,
        ["model"] = string.IsNullOrEmpty(model) ? "deepseek-flash" : model,
        ["choices"] = new JsonArray
        {
            new JsonObject
            {
                ["index"] = 0,
                ["delta"] = delta,
                ["finish_reason"] = finish
            }
        },
        ["usage"] = null
    };

    private static string Sanitize(string raw, bool willAppendSources)
    {
        var s = DsTag.Replace(raw, "").Trim();
        if (s.Length == 0) return s;

        // 剔除"内心戏"整行
        var lines = s.Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (t.Length > 0 && MetaMarkers.Any(m => t.Contains(m, StringComparison.Ordinal)))
                continue;
            kept.Add(l);
        }
        s = string.Join("\n", kept).Trim();

        // 模型自己写的"来源：…"会被我们统一的来源行取代
        if (willAppendSources) s = SourceTail.Replace(s, "").Trim();
        return s;
    }

    /// <summary>来源只保留站点名 + 域名，避免又长又乱的追踪 URL 灌满气泡。</summary>
    private static string RenderSources(List<(string Title, string Url)> sources)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<string>();
        foreach (var (title, url) in sources)
        {
            string host;
            try { host = new Uri(url).Host; }
            catch { continue; }
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
            if (!seen.Add(host)) continue;

            var name = CleanSiteName(title, host);
            items.Add(name.Length > 0 && name != host ? $"{name}（{host}）" : host);
            if (items.Count >= 3) break;
        }
        return items.Count == 0 ? "" : "来源：" + string.Join("；", items);
    }

    /// <summary>自搜路线的来源：优先用搜索结果的站点名，只留域名，最多 3 条。</summary>
    private static string RenderSourcesFromHits(List<SearchHit> hits)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<string>();
        foreach (var h in hits)
        {
            string host;
            try { host = new Uri(h.Url).Host; }
            catch { continue; }
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
            if (!seen.Add(host)) continue;

            var name = (h.Site ?? "").Trim();
            if (name.Length == 0 || name.Length > 12) name = host;
            items.Add(string.Equals(name, host, StringComparison.OrdinalIgnoreCase) ? host : $"{name}（{host}）");
            if (items.Count >= 3) break;
        }
        return items.Count == 0 ? "" : "来源：" + string.Join("；", items);
    }

    private static string CleanSiteName(string title, string host)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var t = title.Replace("\n", " ").Trim();
        // 标题常见尾巴："_上海天气_中国天气网" 之类，取最前一段
        foreach (var sep in new[] { "_", " - ", "|", "—" })
        {
            var idx = t.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0) { t = t[..idx]; break; }
        }
        return Util.Truncate(t.Trim(), 18);
    }

    private static JsonObject UsageNode(UsageInfo u) => new()
    {
        ["prompt_tokens"] = u.Prompt,
        ["completion_tokens"] = u.Completion,
        ["total_tokens"] = u.Prompt + u.Completion,
        ["prompt_cache_hit_tokens"] = u.CacheHit,
        ["prompt_cache_miss_tokens"] = u.CacheMiss
    };

    public static void ReadUsage(JsonObject u, UsageInfo usage)
    {
        usage.HasUsage = true;
        usage.Prompt = Int(u["prompt_tokens"]);
        usage.Completion = Int(u["completion_tokens"]);
        usage.CacheHit = Int(u["prompt_cache_hit_tokens"]);
        usage.CacheMiss = Int(u["prompt_cache_miss_tokens"]);
        if (usage.CacheHit == 0 && u["prompt_tokens_details"] is JsonObject d)
            usage.CacheHit = Int(d["cached_tokens"]);
        if (u["server_tool_use"] is JsonObject st && Int(st["tool_search"]) > 0)
            usage.Searched = true;
    }

    private static int Int(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<double>(out var d)) return (int)d;
        }
        return 0;
    }
}
