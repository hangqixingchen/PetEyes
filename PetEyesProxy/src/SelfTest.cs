using System.Text;
using System.Text.Json;

namespace PetEyes;

internal static class SelfTest
{
    public static int Run(Config cfg)
    {
        try
        {
            return RunAsync(cfg).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.WriteLine("自检异常：" + ex.GetBaseException().Message);
            return 20;
        }
    }

    private static async Task<int> RunAsync(Config cfg)
    {
        var port = cfg.Port + 7;
        var testCfg = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(cfg))!;
        testCfg.Port = port;
        testCfg.Screen.Mode = "auto";
        testCfg.Search.Enabled = true;
        testCfg.Budget.DailyYuan = 5;

        var ledgerDir = Path.Combine(cfg.DataDir, "selftest");
        Directory.CreateDirectory(ledgerDir);
        var ledgerFile = Path.Combine(ledgerDir, "ledger.json");
        if (File.Exists(ledgerFile)) File.Delete(ledgerFile);

        var monitor = new ActivityMonitor(testCfg.SelfProcesses, testCfg.Screen.BlacklistProcesses, testCfg.Screen.BlacklistTitleKeywords);
        monitor.Start();
        var ledger = new Ledger(ledgerDir);
        var proxy = new HttpProxy(testCfg, monitor, ledger);
        using var cts = new CancellationTokenSource();
        var server = proxy.RunAsync(cts.Token);
        await Task.Delay(400);

        Console.WriteLine();
        Console.WriteLine($"=== PetEyes 自检（端口 {port}）===");
        var act = monitor.GetSnapshot();
        Console.WriteLine($"当前前台：{act.Process} / {Util.Truncate(act.Title, 50)} / self={act.IsSelf}");

        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(90)
        };
        var cases = new[]
        {
            ("纯聊天（不该带图/联网）", "你好呀", false, false),
            ("看屏幕（该带图）", "我在干嘛？用一句话说", true, false),
            ("联网（该带引用）", "上海今天天气怎么样？简短说", false, true)
        };

        var failures = 0;
        foreach (var (name, text, expectImage, expectSearch) in cases)
        {
            Console.WriteLine();
            Console.WriteLine($"--- {name}：「{text}」");
            var before = ledger.Snapshot();
            var reply = await PostAsync(http, port, text);
            var after = ledger.Snapshot();
            var cost = after.SpentToday - before.SpentToday;
            var inTok = after.TokensIn - before.TokensIn;
            var outTok = after.TokensOut - before.TokensOut;
            var searches = after.Searches - before.Searches;

            Console.WriteLine($"回复：{Util.Truncate(reply.Replace("\n", " "), 160)}");
            Console.WriteLine($"计费：¥{cost:0.00000}  in={inTok} out={outTok} 搜索={searches}");

            // 用「搜索次数」和「输入 token 量级」交叉判断，避免把搜索结果误判成图片
            if (expectImage && inTok < 500) { Console.WriteLine("✗ 预期带图，但输入 token 太小（图片没带上）"); failures++; }
            if (expectSearch && searches < 1) { Console.WriteLine("✗ 预期联网，但没有触发搜索"); failures++; }
            if (!expectSearch && searches > 0) { Console.WriteLine("✗ 不该联网却联网了"); failures++; }
            if (!expectImage && !expectSearch && inTok > 800) { Console.WriteLine("✗ 纯聊天输入 token 异常大（可能带了图）"); failures++; }
        }

        var total = ledger.Snapshot();
        Console.WriteLine();
        Console.WriteLine($"合计：¥{total.SpentToday:0.00000}，{total.Requests} 次请求，{total.Searches} 次搜索");
        Console.WriteLine(failures == 0 ? "✓ 自检通过" : $"✗ 有 {failures} 项不符合预期（详见上面的 ✗）");

        cts.Cancel();
        proxy.Stop();
        try { await server.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        return failures == 0 ? 0 : 1;
    }

    private static async Task<string> PostAsync(HttpClient http, int port, string userText)
    {
        var body = new
        {
            model = "deepseek-flash",
            messages = new object[]
            {
                new { role = "system", content = "你是小鲸鱼，陪伴用户的桌宠。回复要短，1~12 个字，除非用户需要事实答案。" },
                new { role = "user", content = userText }
            },
            stream = true,
            max_tokens = 800,
            tools = new object[]
            {
                new
                {
                    type = "function",
                    function = new
                    {
                        name = "pet_sleep",
                        description = "让桌宠睡觉",
                        parameters = new { type = "object", properties = new { } }
                    }
                }
            },
            tool_choice = "auto"
        };

        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync($"http://127.0.0.1:{port}/v1/chat/completions", content);
        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) return $"[HTTP {(int)resp.StatusCode}] {Util.Truncate(raw, 300)}";

        var sb = new StringBuilder();
        foreach (var line in raw.Split('\n'))
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var payload = line[5..].Trim();
            if (payload.Length == 0 || payload == "[DONE]") continue;
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var choices = doc.RootElement.GetProperty("choices");
                if (choices.GetArrayLength() == 0) continue;
                var delta = choices[0].GetProperty("delta");
                if (delta.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                    sb.Append(c.GetString());
            }
            catch { }
        }
        return sb.ToString();
    }
}
