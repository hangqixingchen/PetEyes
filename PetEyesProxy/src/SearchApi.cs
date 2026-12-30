using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PetEyes;

internal sealed class SearchHit
{
    public string Title = "";
    public string Url = "";
    public string Summary = "";
    public string Site = "";
    public string Date = "";
    public double Score;
}

/// <summary>DeepSeek 独立 Search API：POST /v1/tools/search，0.005 元/次（成功且非空才计费）。</summary>
internal static class SearchApi
{
    public static async Task<List<SearchHit>> SearchAsync(
        HttpClient http, Config cfg, string apiKey, string query, string oriQuestion, int count)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return hits;

        var url = cfg.UpstreamBaseUrl.TrimEnd('/') + cfg.SearchApiPath;
        var payload = new JsonObject
        {
            ["query"] = Util.Truncate(query.Trim(), 120),
            ["ori_question"] = Util.Truncate(oriQuestion.Trim(), 120),
            ["count"] = Math.Clamp(count, 1, 10),
            ["need_content"] = false
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var resp = await http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            Log.Warn($"Search API {(int)resp.StatusCode}: {Util.Truncate(body, 200)}");
            return hits;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("results", out var arr)) return hits;
            foreach (var r in arr.EnumerateArray())
            {
                hits.Add(new SearchHit
                {
                    Title = Str(r, "title"),
                    Url = Str(r, "url"),
                    Site = Str(r, "site_name"),
                    Summary = Str(r, "summary") is { Length: > 0 } s ? s : Str(r, "snippet"),
                    Date = Str(r, "date"),
                    Score = r.TryGetProperty("rerank_score", out var sc) && sc.ValueKind == JsonValueKind.Number
                        ? sc.GetDouble() : 0
                });
            }
        }
        catch (Exception ex) { Log.Warn("解析搜索结果失败：" + ex.Message); }

        Log.Info($"Search API 返回 {hits.Count} 条（query={Util.Truncate(query, 40)}）");
        return hits;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>把结果拼成一段给模型读的文本（控制长度，避免烧 token）。</summary>
    public static string Render(string question, List<SearchHit> hits)
    {
        var sb = new StringBuilder();
        sb.Append("[检索结果] 刚刚联网查的（问题：").Append(Util.Truncate(question, 60)).Append("）：\n");
        var i = 1;
        foreach (var h in hits.Take(5))
        {
            sb.Append(i++).Append(". ").Append(Util.Truncate(h.Title, 60));
            if (h.Date.Length >= 10) sb.Append("（").Append(h.Date[..10]).Append("）");
            sb.Append('\n').Append("   ").Append(Util.Truncate(h.Summary.Replace('\n', ' '), 260)).Append('\n');
        }
        sb.Append("[规则] 只依据上面的结果回答；不要复述结果列表，不要写判断过程；");
        sb.Append("结果与问题无关时只回一句“没查到”。来源链接不用你写，系统会附在后面。");
        return sb.ToString();
    }
}
