using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PetEyes.VPet;

internal sealed class SearchHit
{
    public string Title = "";
    public string Url = "";
    public string Summary = "";
    public string Site = "";
}

/// <summary>DeepSeek 独立 Search API（0.005 元/次，成功且非空才计费）。</summary>
internal static class WebSearch
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<List<SearchHit>> SearchAsync(string endpoint, string key, string query, int count = 5)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(endpoint)) return hits;

        var payload = new JsonObject
        {
            ["query"] = query.Length > 120 ? query[..120] : query,
            ["ori_question"] = query.Length > 120 ? query[..120] : query,
            ["count"] = Math.Clamp(count, 1, 10),
            ["need_content"] = false
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

            using var resp = await Http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                PluginLog.Write($"搜索失败 {(int)resp.StatusCode}：{Clip(body, 160)}");
                return hits;
            }

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("results", out var arr)) return hits;
            foreach (var r in arr.EnumerateArray())
            {
                hits.Add(new SearchHit
                {
                    Title = Str(r, "title"),
                    Url = Str(r, "url"),
                    Summary = Str(r, "summary") is { Length: > 0 } s ? s : Str(r, "snippet"),
                    Site = Str(r, "site_name")
                });
            }
        }
        catch (Exception ex)
        {
            PluginLog.Write("搜索异常：" + ex.GetBaseException().Message);
        }
        return hits;
    }

    /// <summary>把结果给模型读（控制长度省 token）。</summary>
    public static string Render(string question, List<SearchHit> hits)
    {
        var sb = new StringBuilder();
        sb.Append("[检索结果] 刚刚联网查的（问题：").Append(question).Append("）：\n");
        var i = 1;
        foreach (var h in hits.Take(5))
        {
            sb.Append(i++).Append(". ").Append(h.Title).Append('\n')
              .Append("   ").Append(h.Summary.Replace('\n', ' ')).Append('\n');
        }
        sb.Append("[规则] 只依据上面的结果回答；不要复述结果列表；结果不相关就直说没查到。");
        return sb.ToString();
    }

    /// <summary>来源只留站点名 + 域名，最多 3 条。</summary>
    public static string Sources(List<SearchHit> hits)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<string>();
        foreach (var h in hits)
        {
            string host;
            try { host = new Uri(h.Url).Host; } catch { continue; }
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
            if (!seen.Add(host)) continue;
            var name = h.Site.Length is > 0 and <= 12 ? h.Site : host;
            items.Add(string.Equals(name, host, StringComparison.OrdinalIgnoreCase) ? host : $"{name}（{host}）");
            if (items.Count >= 3) break;
        }
        return items.Count == 0 ? "" : "来源：" + string.Join("；", items);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
