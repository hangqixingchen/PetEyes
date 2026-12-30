using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PetEyes.VPet;

/// <summary>最小可用的 OpenAI 兼容客户端：只用来生成"主动说一句"。</summary>
internal sealed class Llm
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(20)
    })
    { Timeout = TimeSpan.FromSeconds(60) };

    public sealed class Reply
    {
        public string Text = "";
        public int PromptTokens, CompletionTokens;
        public double Cost;
        public bool UsedSearch;
        public List<(string Title, string Url)> Sources = new();
    }

    public static async Task<Reply?> AskAsync(ModConfig cfg, string key, string system, string user, byte[]? jpeg, bool allowServerSearch = false)
    {
        JsonNode userContent = jpeg is null
            ? user
            : new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = user },
                new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject
                    {
                        ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg),
                        ["detail"] = "low"
                    }
                }
            };

        var payload = new JsonObject
        {
            ["model"] = cfg.Model,
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
            ["stream"] = false,
            ["max_tokens"] = cfg.MaxTokens,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = userContent }
            }
        };
        if (allowServerSearch)
            payload["tools"] = new JsonArray
            {
                new JsonObject { ["type"] = "deepseek_web_search", ["name"] = "deepseek_web_search" }
            };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, cfg.ApiUrl.TrimEnd('/') + "/chat/completions")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

            using var resp = await Http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if ((int)resp.StatusCode == 400 && allowServerSearch)
            {
                // 该服务商不支持服务端搜索工具：去掉工具重来一次
                PluginLog.Write("服务商不支持服务端搜索，改为不联网重试");
                return await AskAsync(cfg, key, system, user, jpeg, false);
            }
            if (!resp.IsSuccessStatusCode)
            {
                PluginLog.Write($"上游 {(int)resp.StatusCode}：{Clip(body, 160)}");
                return null;
            }

            var node = JsonNode.Parse(body)!.AsObject();
            var text = node["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
            var r = new Reply { Text = text.Trim() };
            if (node["choices"]?[0]?["message"]?["annotations"] is JsonArray anns)
            {
                foreach (var a in anns)
                {
                    var c = a?["url_citation"];
                    var url = c?["url"]?.GetValue<string>();
                    var title = c?["title"]?.GetValue<string>() ?? url ?? "";
                    if (!string.IsNullOrEmpty(url) && r.Sources.All(x => x.Url != url))
                        r.Sources.Add((title, url));
                }
                r.UsedSearch = r.Sources.Count > 0;
            }
            if (node["usage"] is JsonObject u)
            {
                r.PromptTokens = Int(u["prompt_tokens"]);
                r.CompletionTokens = Int(u["completion_tokens"]);
                var hit = Int(u["prompt_cache_hit_tokens"]);
                var miss = Int(u["prompt_cache_miss_tokens"]);
                r.Cost = (0.04 * hit + 2.0 * miss + 8.0 * r.CompletionTokens) / 1_000_000.0;
                if (u["server_tool_use"] is JsonObject st && Int(st["tool_search"]) > 0) r.UsedSearch = true;
            }
            return r;
        }
        catch (Exception ex)
        {
            PluginLog.Write("调用模型失败：" + ex.GetBaseException().Message);
            return null;
        }
    }

    /// <summary>
    /// 先花一次极便宜的调用问模型：这个问题要不要联网。
    /// 实测 8/8 准确，成本约 45 tokens（≈¥0.00005），比固定搜索（0.005/次）划算得多。
    /// </summary>
    public static async Task<bool> NeedsSearchAsync(ModConfig cfg, string key, string question)
    {
        var payload = new JsonObject
        {
            ["model"] = cfg.Model,
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
            ["stream"] = false,
            ["max_tokens"] = 4,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = "判断：回答这个问题是否必须先查外部实时信息。\n" +
                                  "需要查：天气、新闻、股价汇率、赛事比分、刚发布的产品/价格、今天或明天发生的具体事件。\n" +
                                  "不需要查：闲聊、问你的能力或身份、常识、数学、翻译、写作、代码、解释概念。\n" +
                                  "只回答 是 或 否。"
                },
                new JsonObject { ["role"] = "user", ["content"] = question }
            }
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, cfg.ApiUrl.TrimEnd('/') + "/chat/completions")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

            using var resp = await Http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                PluginLog.Write($"判断联网失败 {(int)resp.StatusCode}，按关键词兜底");
                return Heuristic(question);
            }
            var body = await resp.Content.ReadAsStringAsync();
            var node = JsonNode.Parse(body)!.AsObject();
            var ans = node["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
            var need = ans.Contains('是');
            PluginLog.Write($"联网判断：{ans.Trim().Replace("\n", " ")} → {(need ? "查" : "不查")}");
            return need;
        }
        catch (Exception ex)
        {
            PluginLog.Write("判断联网异常：" + ex.GetBaseException().Message);
            return Heuristic(question);
        }
    }

    private static readonly string[] FreshWords =
    {
        "天气", "气温", "下雨", "新闻", "股价", "汇率", "油价", "金价", "票价",
        "最新", "今天", "明天", "现在", "实时", "发布", "上映", "比分", "赛程", "多少钱"
    };

    private static bool Heuristic(string q) => FreshWords.Any(w => q.Contains(w, StringComparison.Ordinal));
    private static int Int(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}

/// <summary>当天花费，防止无人看管时烧钱。</summary>
internal sealed class Budget
{
    private readonly string _path;
    private string _day = DateTime.Now.ToString("yyyy-MM-dd");
    private double _spent;

    public Budget(string dataDir)
    {
        _path = Path.Combine(dataDir, "plugin-spend.json");
        try
        {
            if (!File.Exists(_path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            _day = doc.RootElement.TryGetProperty("date", out var d) ? d.GetString() ?? _day : _day;
            _spent = doc.RootElement.TryGetProperty("spent", out var s) ? s.GetDouble() : 0;
        }
        catch { }
        Roll();
    }

    public double Spent { get { Roll(); return _spent; } }

    public bool Allow(double daily) { Roll(); return _spent < daily; }

    public void Add(double cost)
    {
        Roll();
        _spent += Math.Max(0, cost);
        try
        {
            File.WriteAllText(_path,
                new JsonObject { ["date"] = _day, ["spent"] = Math.Round(_spent, 6) }.ToJsonString(),
                new UTF8Encoding(false));
        }
        catch { }
    }

    private void Roll()
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (today == _day) return;
        _day = today;
        _spent = 0;
    }
}
