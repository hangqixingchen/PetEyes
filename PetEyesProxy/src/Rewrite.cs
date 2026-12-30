using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PetEyes;

internal sealed class Intent
{
    public bool WantsScreen;
    public bool WantsSearch;
    public bool WantsDetail;
    public string Matched = "";

    private static readonly string[] ScreenStrong =
    {
        "屏幕", "桌面", "截图", "看得见", "看到我", "看我的", "看看我", "帮我看看", "看一眼",
        "我在干", "我在做", "我在看", "干嘛", "干什么", "在做什么", "报错", "错误", "异常", "弹窗",
        "这段代码", "这行", "这个页面", "这个窗口", "这个界面", "上面写", "图里", "截图里",
        "你看一下", "你看下", "什么鬼", "这啥", "这是啥", "什么情况",
        "在看什么", "看什么", "在看啥", "视频里", "这段视频", "这个视频", "画面", "界面里",
        "看看这", "这是谁", "这是啥", "这是什么", "认一下", "认人", "认脸", "识别一下",
        "这张图", "那张图", "这张", "那张", "图片", "壁纸", "截图", "刚才那张", "看一下这"
    };

    private static readonly string[] ScreenWeak = { "这个", "这里", "这段", "它", "这玩意", "那玩意" };

    private static readonly string[] DetailWords = { "报错", "错误", "代码", "仔细", "放大", "详情", "文字", "看不清", "写什么" };

    private static readonly string[] SearchVerbs = { "搜一下", "搜索", "帮我查", "查一下", "查询", "查查", "找一下", "百度", "必应" };

    private static readonly string[] SearchNouns =
    {
        "天气", "新闻", "热搜", "股价", "汇率", "票价", "油价", "金价", "比分", "赛程",
        "最新", "官网", "多少钱", "几点开始", "什么时候", "是哪一年", "发布", "上映"
    };

    public static Intent Classify(string text, bool lastTurnHadImage)
    {
        var t = text ?? "";
        var i = new Intent();

        var strong = ScreenStrong.FirstOrDefault(k => t.Contains(k, StringComparison.OrdinalIgnoreCase));
        if (strong != null) { i.WantsScreen = true; i.Matched = strong; }
        else if (lastTurnHadImage && ScreenWeak.Any(k => t.Contains(k, StringComparison.OrdinalIgnoreCase)))
        { i.WantsScreen = true; i.Matched = "弱指代+上一轮有图"; }
        else
        {
            // 兜底：只要同时在"看"和"指代/疑问"，就当他在问屏幕
            var look = t.Contains("看", StringComparison.Ordinal) || t.Contains("瞧", StringComparison.Ordinal)
                       || t.Contains("认", StringComparison.Ordinal);
            var ask = t.Contains("什么", StringComparison.Ordinal) || t.Contains("啥", StringComparison.Ordinal)
                      || t.Contains("哪", StringComparison.Ordinal) || t.Contains("这个", StringComparison.Ordinal)
                      || t.Contains("这段", StringComparison.Ordinal) || t.Contains("这是", StringComparison.Ordinal)
                      || t.Contains("这张", StringComparison.Ordinal) || t.Contains("那是", StringComparison.Ordinal)
                      || t.Contains("那张", StringComparison.Ordinal) || t.Contains("谁", StringComparison.Ordinal);
            if (look && ask) { i.WantsScreen = true; i.Matched = "看+疑问"; }
        }

        i.WantsDetail = DetailWords.Any(k => t.Contains(k, StringComparison.OrdinalIgnoreCase));

        var verb = SearchVerbs.FirstOrDefault(k => t.Contains(k, StringComparison.OrdinalIgnoreCase));
        var noun = SearchNouns.FirstOrDefault(k => t.Contains(k, StringComparison.OrdinalIgnoreCase));
        var hasUrl = t.Contains("http://", StringComparison.OrdinalIgnoreCase)
                     || t.Contains("https://", StringComparison.OrdinalIgnoreCase)
                     || t.Contains("www.", StringComparison.OrdinalIgnoreCase);

        if (verb != null || noun != null || hasUrl)
        {
            i.WantsSearch = true;
            i.Matched += (i.Matched.Length > 0 ? "|" : "") + (verb ?? noun ?? "url");
        }
        return i;
    }
}

internal sealed class SessionState
{
    public bool LastTurnHadImage;
    public string LastReply = "";
}

internal sealed class RewriteOutcome
{
    public string UpstreamJson = "";
    public bool WithImage;
    public bool WithSearch;
    public bool WithEnv;
    public bool Paused;
    public int DroppedMessages;
    public int DroppedTools;
    public int EstimatedInputTokens;
    public string Note = "";
    public string EnvCard = "";
    public string ImageSource = "";
    public List<SearchHit> Sources = new();
}

internal static class Rewriter
{
    private static readonly JsonSerializerOptions Plain = new() { WriteIndented = false };

    public static async Task<RewriteOutcome> BuildAsync(
        string body,
        Config cfg,
        ActivityMonitor monitor,
        Ledger ledger,
        SessionState session,
        bool paused,
        HttpClient http,
        string apiKey)
    {
        var outcome = new RewriteOutcome { Paused = paused };
        JsonObject root;
        try { root = JsonNode.Parse(body)!.AsObject(); }
        catch
        {
            outcome.UpstreamJson = body;   // 解析不了就原样转发
            outcome.Note = "请求不是合法 JSON，原样转发";
            return outcome;
        }

        if (root["messages"] is not JsonArray msgs || msgs.Count == 0)
        {
            outcome.UpstreamJson = body;
            outcome.Note = "没有 messages，原样转发";
            return outcome;
        }

        var daily = cfg.Budget.DailyYuan <= 0 ? 0.35 : cfg.Budget.DailyYuan;
        var ratio = ledger.Ratio(daily);
        var hourly = cfg.Budget.HourlyYuan <= 0 ? 0.08 : cfg.Budget.HourlyYuan;
        var hourRatio = ledger.Snapshot().SpentThisHour / hourly;

        var lastUser = FindLastUser(msgs);
        var text = lastUser >= 0 ? ExtractText(msgs[lastUser]?["content"]) : "";
        var intent = Intent.Classify(text, session.LastTurnHadImage);

        // —— 预算降级阶梯 ——
        var overBudget = ratio >= cfg.Budget.PlainCutAt || hourRatio >= 1.0;
        var noSearch = ratio >= cfg.Budget.SearchCutAt || hourRatio >= 1.0;
        var noImage = ratio >= cfg.Budget.ImageCutAt || hourRatio >= 1.0;

        var turns = cfg.HistoryTurns;
        if (overBudget) turns = Math.Min(turns, 4);
        outcome.DroppedMessages = TrimHistory(msgs, Math.Max(1, turns));

        StripImages(msgs);

        // —— 联网 ——
        string? searchCard = null;
        var searchBlocked = cfg.Search.Enabled && intent.WantsSearch
                            && (noSearch || paused || ledger.SearchesToday >= cfg.Search.DailyLimit);
        var wantsSearch = cfg.Search.Enabled && intent.WantsSearch && !noSearch && !paused
                          && ledger.SearchesToday < cfg.Search.DailyLimit;
        if (searchBlocked)
        {
            // 想查但查不了：必须明确告知，否则模型会编“刚查的”
            searchCard = "[检索] 本轮没有联网结果（今日次数已满、已暂停或超出预算）。"
                       + "不要声称查过，也不要用旧记忆冒充最新信息；只说“没查到”或让主人稍后再问。";
            outcome.Note = "检索被限制（次数/预算/暂停）";
        }
        if (wantsSearch)
        {
            if (cfg.Search.UseServerTool)
            {
                // 备用路线：服务端搜索工具。实测与客户端动作工具在非思考模式下不能共存（400），
                // 且模型不一定会真的去查，所以默认不用。
                outcome.DroppedTools = StripClientTools(root);
                MergeServerTools(root, text);
                outcome.WithSearch = true;
            }
            else
            {
                // 默认路线：代理自己先查，把结果注入上下文。确定性高、不动本地动作工具。
                try
                {
                    var hits = await SearchApi.SearchAsync(http, cfg, apiKey, text, text, cfg.Search.ResultCount);
                    if (hits.Count > 0)
                    {
                        outcome.Sources.AddRange(hits);
                        searchCard = SearchApi.Render(text, hits);
                        outcome.WithSearch = true;
                    }
                    else
                    {
                        searchCard = "[检索] 已经查过，但没有搜到相关结果。只说“没查到”，不要猜、不要编来源。";
                        outcome.Note = "检索无结果";
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("联网检索失败：" + ex.GetBaseException().Message);
                    outcome.Note = "检索失败：" + ex.GetBaseException().Message;
                }
            }
        }

        // —— 环境卡片 + 检索结果 ——
        if (cfg.InjectEnvironment && !overBudget && !paused)
        {
            var card = BuildEnvCard(monitor, cfg);
            if (!string.IsNullOrEmpty(card))
            {
                var idx = FindLastUser(msgs);
                msgs.Insert(idx, new JsonObject { ["role"] = "system", ["content"] = card });
                outcome.WithEnv = true;
                outcome.EnvCard = card;
            }
        }

        if (!string.IsNullOrEmpty(searchCard))
        {
            var idx = FindLastUser(msgs);
            msgs.Insert(idx, new JsonObject { ["role"] = "system", ["content"] = searchCard });
        }

        // —— 截图 ——
        var screenMode = cfg.Screen.Mode?.ToLowerInvariant() ?? "auto";
        var wantImage = cfg.Screen.Enabled && screenMode != "never" && !noImage && !paused
                        && (screenMode == "always" || intent.WantsScreen);

        if (wantImage)
        {
            // 主人主动问的，给高清图（能看清字）；主动问候走低清（省钱）
            var userAsked = intent.WantsScreen || screenMode == "always";
            var edge = userAsked ? cfg.Screen.UserMaxEdge : cfg.Screen.MaxEdge;
            var shot = ScreenCapture.Capture(monitor, cfg, out var note, edge);
            if (shot is not null && shot.Jpeg.Length > 0)
            {
                var idx = FindLastUser(msgs);
                if (idx >= 0 && msgs[idx] is JsonObject userObj)
                {
                    var detail = userAsked ? "original" : "low";
                    AttachImage(userObj, shot, detail, cfg.Screen.MaxEdge);
                    outcome.WithImage = true;
                    outcome.ImageSource = shot.Source;
                    outcome.Note = $"附图 {shot.Width}x{shot.Height} {shot.Jpeg.Length / 1024}KB detail={detail} ({shot.Source})";
                    if (!string.IsNullOrEmpty(note)) outcome.Note += " " + note;
                }
            }
            else
            {
                outcome.Note = "未附图：" + (string.IsNullOrEmpty(note) ? "截图失败" : note);
            }
        }

        // —— 省钱参数 ——
        root["thinking"] = new JsonObject
        {
            ["type"] = cfg.ThinkingEnabled ? "enabled" : "disabled"
        };
        if (cfg.ThinkingEnabled) root["reasoning_effort"] = "low";

        var maxTokens = root["max_tokens"]?.GetValue<int>() ?? cfg.MaxTokens;
        root["max_tokens"] = Math.Min(maxTokens, cfg.MaxTokens);

        var streaming = root["stream"]?.GetValue<bool>() ?? false;
        if (streaming)
            root["stream_options"] = new JsonObject { ["include_usage"] = true };

        outcome.UpstreamJson = root.ToJsonString(Plain);
        outcome.EstimatedInputTokens = EstimateRequestTokens(root, outcome.WithImage);
        if (outcome.Note.Length == 0)
            outcome.Note = $"预算比 {ratio:P0}  轮次 {turns}";
        return outcome;
    }

    private static int FindLastUser(JsonArray msgs)
    {
        for (var i = msgs.Count - 1; i >= 0; i--)
            if (Role(msgs[i]) == "user") return i;
        return -1;
    }

    private static string Role(JsonNode? n) =>
        n?["role"]?.GetValue<string>() ?? "";

    public static string ExtractText(JsonNode? content)
    {
        if (content is null) return "";
        if (content is JsonValue v)
            return v.TryGetValue<string>(out var s) ? s ?? "" : "";
        if (content is JsonArray arr)
        {
            var sb = new StringBuilder();
            foreach (var part in arr)
            {
                if (part is JsonObject o
                    && o["type"]?.GetValue<string>() == "text"
                    && o["text"] is JsonValue tv
                    && tv.TryGetValue<string>(out var ts))
                    sb.Append(ts);
            }
            return sb.ToString();
        }
        return "";
    }

    private static int TrimHistory(JsonArray msgs, int maxTurns)
    {
        var users = new List<int>();
        for (var i = 0; i < msgs.Count; i++)
            if (Role(msgs[i]) == "user") users.Add(i);
        if (users.Count <= maxTurns) return 0;

        var cut = users[users.Count - maxTurns];
        for (var i = 0; i < cut; i++) msgs.RemoveAt(0);
        return cut;
    }

    private static void StripImages(JsonArray msgs)
    {
        foreach (var m in msgs)
        {
            if (m is not JsonObject o) continue;
            if (o["content"] is not JsonArray arr) continue;
            if (!arr.Any(p => p?["type"]?.GetValue<string>() == "image_url")) continue;

            var sb = new StringBuilder();
            foreach (var p in arr)
            {
                if (p?["type"]?.GetValue<string>() == "text" && p["text"] is JsonValue tv)
                    sb.Append(tv.GetValue<string>());
            }
            sb.Append("（这一轮之前看过一张截图，内容已省略）");
            o["content"] = sb.ToString();
        }
    }

    private static void AttachImage(JsonObject userMsg, CaptureResult shot, string detail, int maxEdge)
    {
        var text = ExtractText(userMsg["content"]);
        var b64 = Convert.ToBase64String(shot.Jpeg);
        var arr = new JsonArray
        {
            new JsonObject { ["type"] = "text", ["text"] = text },
            new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject
                {
                    ["url"] = "data:image/jpeg;base64," + b64,
                    ["detail"] = detail
                }
            }
        };
        userMsg["content"] = arr;
    }

    private static int StripClientTools(JsonObject root)
    {
        if (root["tools"] is not JsonArray tools) return 0;
        var removed = 0;
        for (var i = tools.Count - 1; i >= 0; i--)
        {
            var type = tools[i]?["type"]?.GetValue<string>() ?? "function";
            if (string.Equals(type, "function", StringComparison.OrdinalIgnoreCase))
            {
                tools.RemoveAt(i);
                removed++;
            }
        }
        if (tools.Count == 0) root.Remove("tools");
        root.Remove("tool_choice");
        return removed;
    }

    private static void MergeServerTools(JsonObject root, string text)
    {
        if (root["tools"] is not JsonArray tools)
        {
            tools = new JsonArray();
            root["tools"] = tools;
        }

        var names = new HashSet<string>(
            tools.Select(t => t?["name"]?.GetValue<string>() ?? t?["function"]?["name"]?.GetValue<string>() ?? "")
                 .Where(n => n.Length > 0));

        if (!names.Contains("deepseek_web_search"))
            tools.Add(new JsonObject { ["type"] = "deepseek_web_search", ["name"] = "deepseek_web_search" });

        var hasUrl = text.Contains("http://", StringComparison.OrdinalIgnoreCase)
                     || text.Contains("https://", StringComparison.OrdinalIgnoreCase);
        if (hasUrl && !names.Contains("deepseek_read_url"))
            tools.Add(new JsonObject { ["type"] = "deepseek_read_url", ["name"] = "deepseek_read_url" });

        root["tools"] = tools;
    }

    public static string BuildEnvCard(ActivityMonitor monitor, Config cfg)
    {
        var now = Util.NowCn();
        var cur = monitor.GetSnapshot();
        var sb = new StringBuilder();
        var peak = Util.IsPeakNow() ? "高峰" : "空闲";
        sb.Append($"[环境] {now:yyyy-MM-dd} {Util.WeekdayCn(now.DayOfWeek)} {now:HH:mm}（北京时间，{peak}时段）。");

        if (cur.Sensitive)
        {
            sb.Append("[屏幕] 当前窗口涉及隐私，已跳过，不要追问画面内容。");
        }
        else if (cur.IsSelf)
        {
            var last = monitor.LastForeign;
            if (last is not null)
                sb.Append($"[屏幕] 主人正在和你聊天；聊天之前在做：{last.Process} —— {Util.Truncate(CleanTitle(last.Title), 60)}（停留 {last.DwellText}）。");
            else
                sb.Append("[屏幕] 主人正在和你聊天，桌面没有其他可识别的窗口。");
        }
        else
        {
            sb.Append($"[屏幕] 前台：{cur.Process} —— {Util.Truncate(CleanTitle(cur.Title), 70)}（已停留 {cur.DwellText}）。");
            if (cur.IdleSeconds > 180) sb.Append($"键鼠已 {cur.IdleSeconds / 60:0} 分钟无输入。");
        }

        sb.Append("[规则] 这些是后台感知到的信息：只在相关时自然使用，不要逐条复述，不要说“我一直在看你的屏幕”；");
        sb.Append("看不清就说看不清，不要猜。今天是 ");
        sb.Append(now.ToString("yyyy-MM-dd"));
        sb.Append("，涉及“今天/最新”的联网搜索请以这个日期为准，不要用训练数据里的旧日期。");
        sb.Append("你有联网搜索能力：被问到就说能；需要时效信息时会自动查。");
        return sb.ToString();
    }

    private static string CleanTitle(string t)
    {
        // 去掉浏览器/编辑器尾巴，减少噪声
        foreach (var suffix in new[] { " - Google Chrome", " - Microsoft Edge", " - Mozilla Firefox", " - Visual Studio Code", " - 记事本" })
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) t = t[..^suffix.Length];
        return t.Trim();
    }

    private static int EstimateRequestTokens(JsonObject root, bool hasImage)
    {
        var clone = root.DeepClone().AsObject();
        if (clone["messages"] is JsonArray msgs)
        {
            foreach (var m in msgs)
            {
                if (m is JsonObject o && o["content"] is JsonArray arr)
                {
                    foreach (var p in arr.ToList())
                    {
                        if (p?["type"]?.GetValue<string>() == "image_url") arr.Remove(p);
                    }
                }
            }
        }
        var text = clone.ToJsonString(Plain);
        return Util.EstimateTokens(text) + (hasImage ? 700 : 0);
    }
}
