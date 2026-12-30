using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PetEyes;

/// <summary>
/// 主动问候：插件每隔几分钟叫一次，这里决定"要不要说、说什么"。
/// 预算、间隔、安静时段、每日上限都在这里拦住，插件只管把结果念出来。
/// </summary>
internal sealed class ProactiveService
{
    private readonly Config _cfg;
    private readonly ActivityMonitor _monitor;
    private readonly Ledger _ledger;
    private readonly HttpClient _http;
    private readonly string _apiKey;

    private DateTime _lastSpoke = DateTime.MinValue;
    private string _day = Util.TodayCn();
    private int _spokenToday;
    private readonly Queue<string> _recent = new();
    private string _persona = "";
    private DateTime _personaStamp = DateTime.MinValue;

    public ProactiveService(Config cfg, ActivityMonitor monitor, Ledger ledger, HttpClient http, string apiKey)
    {
        _cfg = cfg;
        _monitor = monitor;
        _ledger = ledger;
        _http = http;
        _apiKey = apiKey;
    }

    public sealed class Result
    {
        public bool Speak;
        public string Text = "";
        public string Reason = "";
        public double Cost;
    }

    public async Task<Result> RunAsync(bool force, JsonObject? state)
    {
        var r = new Result();
        if (!_cfg.Proactive.Enabled && !force) { r.Reason = "已关闭"; return r; }
        if (Program.Paused && !force) { r.Reason = "已暂停"; return r; }

        Roll();

        if (!force)
        {
            if (IsQuietNow()) { r.Reason = "安静时段"; return r; }
            if (_spokenToday >= _cfg.Proactive.DailyLimit) { r.Reason = "今日主动发言已达上限"; return r; }
            var gap = (DateTime.Now - _lastSpoke).TotalMinutes;
            if (gap < _cfg.Proactive.MinGapMinutes) { r.Reason = $"距上次只有 {gap:0} 分钟"; return r; }
            var ratio = _ledger.Ratio(_cfg.Budget.DailyYuan);
            if (ratio >= 0.9) { r.Reason = "预算快用完"; return r; }
        }

        try { Maintenance.CleanupImages(_cfg); } catch { }   // 顺手清掉过期截图，防止堆垃圾
        var shot = ScreenCapture.Capture(_monitor, _cfg, out var note, _cfg.Proactive.MaxEdge);

        var persona = ReadPersona();
        var env = Rewriter.BuildEnvCard(_monitor, _cfg);
        var stateText = state is null ? "" : "\n[桌宠状态] " + state.ToJsonString();

        var system = (persona.Length > 0 ? persona : "你是主人的桌宠。") + "\n\n" +
            "[主动问候任务] 你刚刚瞄了一眼主人的屏幕。根据 [环境] / [屏幕] 的信息，主动说一句 1~12 个字的话" +
            "（问候、吐槽、关心、提醒都行）。只在真的值得开口时说；没什么可说就只回复 SKIP。" +
            "不要解释、不要复述屏幕内容、不要问“需要帮忙吗”这类客服话，不要每次都打招呼。" +
            "你已经说过的话不要重复。";

        var userText = env + stateText;
        JsonNode userContent = shot is null
            ? userText
            : new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = userText },
                new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject
                    {
                        ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(shot.Jpeg),
                        ["detail"] = "low"
                    }
                }
            };

        var payload = new JsonObject
        {
            ["model"] = ReadModel(),
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
            ["stream"] = false,
            ["max_tokens"] = _cfg.Proactive.MaxTokens,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = userContent }
            }
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, _cfg.UpstreamBaseUrl.TrimEnd('/') + _cfg.UpstreamChatPath)
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrEmpty(_apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            using var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                r.Reason = $"上游 {(int)resp.StatusCode}: {Util.Truncate(body, 120)}";
                return r;
            }

            var node = JsonNode.Parse(body)!.AsObject();
            var text = node["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
            text = Clean(text);

            var usage = new UsageInfo();
            if (node["usage"] is JsonObject u) Relay.ReadUsage(u, usage);
            usage.Cost(Util.IsPeakNow(), _cfg.Prices);
            var cost = usage.Cost(Util.IsPeakNow(), _cfg.Prices);
            _ledger.Record(usage.Prompt, usage.Completion, usage.CacheHit, cost, false);
            r.Cost = cost;

            if (text.Length == 0 || text.Contains("SKIP", StringComparison.OrdinalIgnoreCase))
            {
                r.Reason = "模型觉得没什么可说";
                return r;
            }
            if (_recent.Contains(text))
            {
                r.Reason = "和之前说过的一样，跳过";
                return r;
            }

            r.Speak = true;
            r.Text = text;
            r.Reason = shot is null ? "没截到图（" + note + "）" : "带图问候";
            _lastSpoke = DateTime.Now;
            _spokenToday++;
            _recent.Enqueue(text);
            while (_recent.Count > 8) _recent.Dequeue();
            Log.Info($"主动问候：{text}（{r.Reason}，¥{cost:0.00000}）");
            return r;
        }
        catch (Exception ex)
        {
            r.Reason = "调用失败：" + ex.GetBaseException().Message;
            Log.Warn("主动问候失败：" + ex.GetBaseException().Message);
            return r;
        }
    }

    private static string Clean(string s)
    {
        var t = s.Replace("<ds_system>", "").Replace("</ds_system>", "").Trim();
        if (t.Length > 40) t = Util.Truncate(t, 30);
        return t;
    }

    private void Roll()
    {
        var today = Util.TodayCn();
        if (today != _day) { _day = today; _spokenToday = 0; }
    }

    private bool IsQuietNow()
    {
        if (!TimeSpan.TryParse(_cfg.Proactive.QuietStart, out var start)) return false;
        if (!TimeSpan.TryParse(_cfg.Proactive.QuietEnd, out var end)) return false;
        var now = Util.NowCn().TimeOfDay;
        return start <= end ? now >= start && now < end : now >= start || now < end;
    }

    private string ReadPersona()
    {
        try
        {
            var path = _cfg.ModChatJson;
            if (!File.Exists(path)) return _persona;
            var stamp = File.GetLastWriteTime(path);
            if (stamp == _personaStamp && _persona.Length > 0) return _persona;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            _persona = doc.RootElement.TryGetProperty("Persona", out var p) ? p.GetString() ?? "" : "";
            _personaStamp = stamp;
        }
        catch { }
        return _persona;
    }

    private string ReadModel()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_cfg.ModChatJson));
            var m = doc.RootElement.TryGetProperty("Model", out var v) ? v.GetString() : null;
            if (!string.IsNullOrWhiteSpace(m)) return m!;
        }
        catch { }
        return "deepseek-flash";
    }
}
