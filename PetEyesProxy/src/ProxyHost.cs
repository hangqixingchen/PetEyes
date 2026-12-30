using System.IO;
using System.Net.Http;

namespace PetEyes;

/// <summary>
/// 把代理嵌进别的进程（例如 VPet 插件）时用的入口。
/// 用法：ProxyHost.Start(port, dataDir, out msg) / ProxyHost.Stop()。
/// 独立托盘程序仍然可用，二者不会抢同一个端口。
/// </summary>
public static class ProxyHost
{
    private static CancellationTokenSource? _cts;
    private static HttpProxy? _proxy;
    private static Task? _task;

    public static bool Running => _proxy is not null;
    public static int Port { get; private set; }

    public static bool Start(int port, string dataDir, out string message)
    {
        if (_proxy is not null)
        {
            message = $"已在运行（端口 {Port}）";
            return true;
        }

        try
        {
            // 内嵌模式没有 Program.Main，日志路径要在这里补上
            Directory.CreateDirectory(dataDir);
            Log.Path = Path.Combine(dataDir, "peteyes.log");

            var cfg = Config.Load(dataDir, port);
            var key = cfg.ResolveApiKey();
            if (string.IsNullOrEmpty(key))
            {
                message = "没有可用的 API Key";
                return false;
            }

            var monitor = new ActivityMonitor(cfg.SelfProcesses, cfg.Screen.BlacklistProcesses, cfg.Screen.BlacklistTitleKeywords);
            monitor.Start();
            var ledger = new Ledger(cfg.DataDir);
            var proxy = new HttpProxy(cfg, monitor, ledger);

            _cts = new CancellationTokenSource();
            _task = proxy.RunAsync(_cts.Token);
            _proxy = proxy;
            Port = port;
            message = $"内置代理已监听 127.0.0.1:{port}";
            Log.Info("内置代理启动：" + message);
            return true;
        }
        catch (Exception ex)
        {
            message = "启动失败：" + ex.GetBaseException().Message;
            Log.Error(message);
            return false;
        }
    }

    public static void Stop()
    {
        try
        {
            _cts?.Cancel();
            _proxy?.Stop();
        }
        catch { }
        _proxy = null;
        _cts = null;
        _task = null;
        Log.Info("内置代理已停止");
    }

    /// <summary>测试端口上是否已经有一个在跑的代理（内置或外部托盘程序）。</summary>
    public static bool IsAlive(int port)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
            using var resp = http.GetAsync($"http://127.0.0.1:{port}/health").GetAwaiter().GetResult();
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }
}
