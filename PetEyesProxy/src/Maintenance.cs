using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PetEyes;

/// <summary>
/// 维护任务：压缩过长的对话历史、清理截图垃圾。
/// 压缩只在 VPet 关着的时候做（否则模组退出时会把旧文件写回去）。
/// </summary>
internal static class Maintenance
{
    public static async Task<JsonObject> RunAsync(Config cfg, HttpClient http, string apiKey, bool force, string? pathOverride = null)
    {
        var result = new JsonObject();
        var conversationPath = string.IsNullOrWhiteSpace(pathOverride)
            ? Path.Combine(Path.GetDirectoryName(cfg.ModChatJson)!, "conversation.json")
            : pathOverride!;

        try
        {
            result["images"] = CleanupImages(cfg);
        }
        catch (Exception ex) { result["images"] = "清理失败：" + ex.Message; }

        if (!cfg.Memory.Enabled)
        {
            result["memory"] = "已关闭";
            return result;
        }
        if (!File.Exists(conversationPath))
        {
            result["memory"] = "没有 conversation.json";
            return result;
        }

        var game = Process.GetProcessesByName("VPet-Simulator.Windows").Length > 0;
        if (game && !force)
        {
            result["memory"] = "游戏正在运行，等它关掉再压缩（避免被覆盖）";
            return result;
        }

        try
        {
            var raw = File.ReadAllText(conversationPath);
            var bytes = Encoding.UTF8.GetByteCount(raw);
            var node = JsonNode.Parse(raw)!.AsObject();
            if (node["Messages"] is not JsonArray msgs)
            {
                result["memory"] = "结构不认识，跳过";
                return result;
            }

            var before = msgs.Count;
            result["messagesBefore"] = before;
            result["bytesBefore"] = bytes;

            if (before <= cfg.Memory.MaxMessages && bytes <= cfg.Memory.MaxBytes)
            {
                result["memory"] = $"不需要压缩（{before} 条 / {bytes} 字节）";
                return result;
            }

            var keep = Math.Max(4, cfg.Memory.KeepMessages);
            var older = msgs.Count - keep;
            if (older <= 2)
            {
                result["memory"] = "太短，无需压缩";
                return result;
            }

            var olderText = new StringBuilder();
            for (var i = 0; i < older; i++)
            {
                var role = msgs[i]?["role"]?.GetValue<string>() ?? "";
                var content = Rewriter.ExtractText(msgs[i]?["content"]);
                if (content.Length == 0) continue;
                olderText.Append(role == "user" ? "主人：" : "你：").Append(Util.Truncate(content, 200)).Append('\n');
            }
            if (olderText.Length < 40)
            {
                result["memory"] = "可压缩内容太少";
                return result;
            }

            var summary = await SummarizeAsync(cfg, http, apiKey, olderText.ToString());
            if (string.IsNullOrWhiteSpace(summary))
            {
                result["memory"] = "摘要失败，保留原文件";
                return result;
            }

            // 新文件 = 一条摘要 + 最近 keep 条
            var replaced = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = "[以往对话摘要] " + summary
                }
            };
            for (var i = older; i < msgs.Count; i++)
                replaced.Add(msgs[i]!.DeepClone());

            var backup = conversationPath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(conversationPath, backup, true);

            var doc = new JsonObject { ["Messages"] = replaced };
            var tmp = conversationPath + ".tmp";
            File.WriteAllText(tmp, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(tmp, conversationPath, true);

            result["messagesAfter"] = replaced.Count;
            result["bytesAfter"] = new FileInfo(conversationPath).Length;
            result["backup"] = backup;
            result["summaryChars"] = summary.Length;
            result["memory"] = "已压缩";
            Log.Info($"记忆压缩：{before} 条 → {replaced.Count} 条，摘要 {summary.Length} 字，备份 {Path.GetFileName(backup)}");
        }
        catch (Exception ex)
        {
            result["memory"] = "压缩失败：" + ex.GetBaseException().Message;
            Log.Warn("记忆压缩失败：" + ex.GetBaseException().Message);
        }
        return result;
    }

    /// <summary>删掉数据目录里过期的截图/临时文件。</summary>
    public static string CleanupImages(Config cfg)
    {
        var dir = cfg.DataDir;
        if (!Directory.Exists(dir)) return "目录不存在";
        var maxAge = TimeSpan.FromMinutes(Math.Max(0, cfg.Cleanup.ImageMaxAgeMinutes));
        var cutoff = DateTime.Now - maxAge;
        var deleted = 0;
        long freed = 0;
        foreach (var pattern in new[] { "*.jpg", "*.png", "*.tmp" })
        {
            foreach (var f in Directory.GetFiles(dir, pattern, SearchOption.AllDirectories))
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.LastWriteTime > cutoff) continue;
                    freed += fi.Length;
                    fi.Delete();
                    deleted++;
                }
                catch { }
            }
        }
        return deleted == 0 ? "没有需要清理的截图" : $"已清理 {deleted} 个文件（{freed / 1024} KB）";
    }

    private static async Task<string> SummarizeAsync(Config cfg, HttpClient http, string apiKey, string text)
    {
        var payload = new JsonObject
        {
            ["model"] = "deepseek-flash",
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
            ["stream"] = false,
            ["max_tokens"] = 500,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = "把下面这段桌宠与主人的旧对话压缩成一段不超过 250 字的中文摘要。" +
                                  "只保留：主人是谁/在做什么、重要偏好与习惯、约定与承诺、发生过的重要事件。" +
                                  "不要编造，不要写成点评，不要列出对话条目。直接给摘要正文。"
                },
                new JsonObject { ["role"] = "user", ["content"] = Util.Truncate(text, 12000) }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.UpstreamBaseUrl.TrimEnd('/') + cfg.UpstreamChatPath)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var resp = await http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            Log.Warn($"摘要请求失败 {(int)resp.StatusCode}：{Util.Truncate(body, 160)}");
            return "";
        }
        var node = JsonNode.Parse(body)!.AsObject();
        return (node["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "").Trim();
    }
}
