using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace PetEyes;

internal sealed class CliOptions
{
    public string? DataDir;
    public int? Port;
    public bool Console;
    public bool Setup;
    public bool PatchMod;
    public bool RestoreMod;
    public bool SelfTest;
    public bool Ping;
    public bool Probe;
    public bool Help;
    public bool Version;
}

internal static class Program
{
    public static Config? CurrentConfig;
    public static bool Paused;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int ATTACH_PARENT_PROCESS = -1;

    /// <summary>WinExe 没有控制台；命令行模式下挂到父进程控制台，好让 --console / --selftest 有输出。</summary>
    private static void EnsureConsole()
    {
        if (Console.IsOutputRedirected) return;          // 已被重定向到文件，直接用继承的句柄
        if (GetConsoleWindow() != IntPtr.Zero) return;
        if (!AttachConsole(ATTACH_PARENT_PROCESS)) return;
        var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        Console.SetOut(stdout);
        var stderr = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true };
        Console.SetError(stderr);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var opts = ParseArgs(args);
        if (opts.Help || opts.Version || opts.Console || opts.Setup || opts.RestoreMod || opts.SelfTest || opts.Ping || opts.Probe)
            EnsureConsole();
        if (opts.Help) { PrintHelp(); return 0; }
        if (opts.Version) { Console.WriteLine("PetEyes Proxy 0.1.0"); return 0; }

        var cfg = Config.Load(opts.DataDir, opts.Port);
        CurrentConfig = cfg;
        Log.Path = Path.Combine(cfg.DataDir, "peteyes.log");
        Log.Echo = opts.Console || opts.SelfTest || opts.Setup || opts.RestoreMod;

        // 所有退出/异常路径都留痕，方便排查"进程怎么没了"
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error("未处理异常（致命）：" + e.ExceptionObject);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Info("进程退出（ProcessExit）");

        if (opts.Setup) return Setup(cfg, opts.PatchMod);
        if (opts.RestoreMod) return RestoreMod(cfg);
        if (opts.SelfTest) return SelfTest.Run(cfg);
        if (opts.Ping) return Ping(cfg);
        if (opts.Probe) return Probe(cfg);

        using var mutex = new Mutex(true, "Local\\PetEyesProxy.SingleInstance", out var isNew);
        if (!isNew)
        {
            Console.WriteLine("PetEyes Proxy 已经在运行了。");
            return 2;
        }

        if (!opts.Console)
        {
            var handle = GetConsoleWindow();
            if (handle != IntPtr.Zero) ShowWindow(handle, 0);
        }

        var key = cfg.ResolveApiKey();
        if (string.IsNullOrEmpty(key))
        {
            Log.Error("没有可用的 API Key。请先运行 PetEyesProxy.exe --setup，或在模组的 MOD 设置里填好 Key。");
            if (opts.Console) Console.WriteLine("没有可用的 API Key，先运行 --setup。");
            return 3;
        }

        var monitor = new ActivityMonitor(cfg.SelfProcesses, cfg.Screen.BlacklistProcesses, cfg.Screen.BlacklistTitleKeywords);
        monitor.Start();
        var ledger = new Ledger(cfg.DataDir);
        var proxy = new HttpProxy(cfg, monitor, ledger);

        using var cts = new CancellationTokenSource();
        var serverTask = proxy.RunAsync(cts.Token);

        Log.Info($"启动完成：端口 {cfg.Port}，Key {proxy.KeyMasked}，今日预算 ¥{cfg.Budget.DailyYuan:0.00}");

        if (opts.Console)
        {
            Console.WriteLine($"PetEyes Proxy 已监听 http://127.0.0.1:{cfg.Port}/v1  (Ctrl+C 退出)");
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
                proxy.Stop();
            };
            try { serverTask.GetAwaiter().GetResult(); } catch { }
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("UI 线程异常：" + e.Exception);
        using var tray = new TrayController(cfg, proxy, ledger, monitor, cts);
        ledger.Notice += msg => tray.Notify("PetEyes", msg);
        Application.Run(tray);
        proxy.Stop();
        return 0;
    }

    private static CliOptions ParseArgs(string[] args)
    {
        var o = new CliOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--data": if (i + 1 < args.Length) o.DataDir = args[++i]; break;
                case "--port": if (i + 1 < args.Length && int.TryParse(args[i + 1], out var p)) { o.Port = p; i++; } break;
                case "--console": o.Console = true; break;
                case "--setup": o.Setup = true; break;
                case "--patch-mod": o.PatchMod = true; break;
                case "--restore-mod": o.RestoreMod = true; break;
                case "--selftest": o.SelfTest = true; break;
                case "--ping": o.Ping = true; break;
                case "--probe": o.Probe = true; break;
                case "--help": case "-h": o.Help = true; break;
                case "--version": o.Version = true; break;
            }
        }
        return o;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            PetEyes Proxy —— 给 VPet 的 DeepSeekChatCustom 模组加上「看屏幕」和「联网」

            用法:
              PetEyesProxy.exe                 托盘常驻（默认）
              PetEyesProxy.exe --console       前台运行，日志直接打印
              PetEyesProxy.exe --setup         从模组 chat.json 读取 Key 写入代理配置
              PetEyesProxy.exe --setup --patch-mod
                                               同时把模组的 API 地址切到本代理（会备份 chat.json）
              PetEyesProxy.exe --restore-mod   从最近的备份恢复模组 chat.json
              PetEyesProxy.exe --selftest      跑三条真实请求自检（会花几分钱）
              PetEyesProxy.exe --probe         看一眼：打印前台/自身判定并截图存盘

            选项:
              --data <dir>   数据目录（默认 %LOCALAPPDATA%\DeepSeekWhale\eyes）
              --port <n>     监听端口（默认 19001）
            """);
    }

    private static int Setup(Config cfg, bool patchMod)
    {
        var key = cfg.ResolveApiKey();
        if (string.IsNullOrEmpty(key))
        {
            Console.WriteLine("✗ 没有找到 API Key：请先在 VPet 的 MOD 设置里填好 DeepSeek Key，再运行 --setup。");
            return 3;
        }
        Console.WriteLine($"✓ 已保存 API Key（{key[..4]}…{key[^3..]}，DPAPI 加密）到 {Path.Combine(cfg.DataDir, "config.json")}");

        if (patchMod)
        {
            try
            {
                var path = cfg.ModChatJson;
                if (!File.Exists(path))
                {
                    Console.WriteLine($"✗ 找不到模组配置：{path}");
                    return 4;
                }
                var backup = path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(path, backup, overwrite: true);
                var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                node["ApiUrl"] = $"http://127.0.0.1:{cfg.Port}/v1";
                File.WriteAllText(path, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"✓ 已把模组 API 地址改成 http://127.0.0.1:{cfg.Port}/v1");
                Console.WriteLine($"  备份：{backup}");
                Console.WriteLine("  注意：模组在启动时读取该配置，改完请重启 VPet。");
            }
            catch (Exception ex)
            {
                Console.WriteLine("✗ 修改模组配置失败：" + ex.Message);
                return 5;
            }
        }
        else
        {
            var target = $"http://127.0.0.1:{cfg.Port}/v1";
            var current = "";
            try
            {
                if (File.Exists(cfg.ModChatJson))
                    current = JsonNode.Parse(File.ReadAllText(cfg.ModChatJson))?["ApiUrl"]?.GetValue<string>() ?? "";
            }
            catch { }

            if (string.Equals(current.TrimEnd('/'), target, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"✓ 模组已经指向本代理（{target}），无需修改。");
            }
            else
            {
                Console.WriteLine("下一步：打开 VPet → 设置 → MOD 管理 → DeepSeekChatCustom → MOD 设置，把「API 地址」填成：");
                Console.WriteLine($"    {target}");
                Console.WriteLine($"  （当前是：{(current.Length > 0 ? current : "空")}；也可以加 --patch-mod 自动改）");
            }
        }
        return 0;
    }

    /// <summary>分段诊断：DNS → TCP 443 → HTTPS /models，定位"连不上"到底卡在哪一步。</summary>
    private static int Ping(Config cfg)
    {
        var host = new Uri(cfg.UpstreamBaseUrl).Host;
        Console.WriteLine($"上游：{cfg.UpstreamBaseUrl}（{host}）");
        var key = cfg.ResolveApiKey();
        Console.WriteLine(key.Length > 0 ? $"Key：{key[..4]}…{key[^3..]}" : "Key：未配置");

        try
        {
            var sw = Stopwatch.StartNew();
            var addrs = System.Net.Dns.GetHostAddresses(host);
            Console.WriteLine($"✓ DNS {sw.ElapsedMilliseconds}ms → {string.Join(", ", addrs.Select(a => a.ToString()))}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"✗ DNS 失败：{ex.Message}");
            return 10;
        }

        try
        {
            var sw = Stopwatch.StartNew();
            using var tcp = new System.Net.Sockets.TcpClient();
            var task = tcp.ConnectAsync(host, 443);
            if (!task.Wait(TimeSpan.FromSeconds(15))) { Console.WriteLine("✗ TCP 443 超时"); return 11; }
            Console.WriteLine($"✓ TCP 443 连接 {sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"✗ TCP 443 失败：{ex.GetBaseException().Message}");
            return 11;
        }

        try
        {
            var sw = Stopwatch.StartNew();
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) };
            using var req = new HttpRequestMessage(HttpMethod.Get, cfg.UpstreamBaseUrl.TrimEnd('/') + cfg.UpstreamModelsPath);
            if (key.Length > 0) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            using var resp = http.Send(req);
            Console.WriteLine($"✓ HTTPS /models → {(int)resp.StatusCode} {sw.ElapsedMilliseconds}ms");
            var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Console.WriteLine("  " + Util.Truncate(body.Replace("\n", " "), 200));
            return resp.IsSuccessStatusCode ? 0 : 12;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"✗ HTTPS 失败：{ex.GetBaseException().Message}");
            return 12;
        }
    }

    /// <summary>看一眼：打印当前前台/自身判定/上一个普通窗口，并真的截一张图存盘。</summary>
    private static int Probe(Config cfg)
    {
        var m = new ActivityMonitor(cfg.SelfProcesses, cfg.Screen.BlacklistProcesses, cfg.Screen.BlacklistTitleKeywords);
        m.Start();
        Thread.Sleep(1500);

        var cur = m.GetSnapshot();
        Console.WriteLine($"前台：{cur.Process} | {Util.Truncate(cur.Title, 60)}");
        Console.WriteLine($"  self={cur.IsSelf}  sensitive={cur.Sensitive}  停留={cur.DwellText}  空闲={cur.IdleSeconds:0}s");
        var last = m.LastForeign;
        Console.WriteLine(last is null
            ? "上一个普通窗口：（无）"
            : $"上一个普通窗口：{last.Process} | {Util.Truncate(last.Title, 60)}");

        var shot = ScreenCapture.Capture(m, cfg, out var note);
        if (shot is null)
        {
            Console.WriteLine("截图：失败 —— " + note);
            return 1;
        }
        var path = Path.Combine(cfg.DataDir, "probe.jpg");
        File.WriteAllBytes(path, shot.Jpeg);
        Console.WriteLine($"截图：{shot.Width}x{shot.Height} {shot.Jpeg.Length / 1024}KB via {shot.Source} {note}");
        Console.WriteLine($"已保存：{path}");
        return 0;
    }

    private static int RestoreMod(Config cfg)
    {
        var path = cfg.ModChatJson;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        var backup = Directory.GetFiles(dir, name + ".bak-*")
            .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (backup is null)
        {
            Console.WriteLine("没有找到备份文件（" + Path.Combine(dir, name + ".bak-*") + "）。");
            return 6;
        }
        File.Copy(backup, path, overwrite: true);
        Console.WriteLine($"✓ 已恢复 {path} ← {backup}");
        return 0;
    }
}
