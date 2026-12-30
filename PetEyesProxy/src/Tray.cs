using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PetEyes;

internal sealed class TrayController : ApplicationContext
{
    private readonly Config _cfg;
    private readonly HttpProxy _proxy;
    private readonly Ledger _ledger;
    private readonly ActivityMonitor _monitor;
    private readonly CancellationTokenSource _cts;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly HotkeyForm _hotkey;
    private readonly DateTime _startedAt = DateTime.Now;
    private int _heartbeat;
    private DateTime _lastProactiveTry = DateTime.MinValue;
    private DateTime _lastMaintenance = DateTime.MinValue;
    private readonly Icon _iconNormal = MakeEyeIcon(false);
    private readonly Icon _iconPaused = MakeEyeIcon(true);

    public TrayController(Config cfg, HttpProxy proxy, Ledger ledger, ActivityMonitor monitor, CancellationTokenSource cts)
    {
        _cfg = cfg;
        _proxy = proxy;
        _ledger = ledger;
        _monitor = monitor;
        _cts = cts;

        _statusItem = new ToolStripMenuItem("状态") { Enabled = false };
        _pauseItem = new ToolStripMenuItem("暂停感知（Ctrl+Alt+Shift+P）", null, (_, _) => TogglePause());
        var lookItem = new ToolStripMenuItem("现在看一眼（诊断）", null, (_, _) => LookOnce());
        var healthItem = new ToolStripMenuItem("打开健康检查页", null, (_, _) => OpenUrl($"http://127.0.0.1:{_cfg.Port}/health"));
        var dirItem = new ToolStripMenuItem("打开数据目录", null, (_, _) => OpenPath(_cfg.DataDir));
        var cfgItem = new ToolStripMenuItem("打开配置文件", null, (_, _) => OpenPath(Path.Combine(_cfg.DataDir, "config.json")));
        var logItem = new ToolStripMenuItem("查看日志", null, (_, _) => OpenPath(Path.Combine(_cfg.DataDir, "peteyes.log")));
        var quitItem = new ToolStripMenuItem("退出", null, (_, _) => Quit());

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[]
        {
            _statusItem, new ToolStripSeparator(), _pauseItem, lookItem, healthItem,
            new ToolStripSeparator(), dirItem, cfgItem, logItem, new ToolStripSeparator(), quitItem
        });

        _icon = new NotifyIcon
        {
            Icon = _iconNormal,
            Text = "PetEyes Proxy",
            Visible = true,
            ContextMenuStrip = menu
        };
        _icon.DoubleClick += (_, _) => OpenUrl($"http://127.0.0.1:{_cfg.Port}/health");

        _hotkey = new HotkeyForm(() => TogglePause());

        _timer = new System.Windows.Forms.Timer { Interval = 5000 };
        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();
        RefreshStatus();
    }

    private async Task TickAsync()
    {
        try
        {
            RefreshStatus();

            // 主动问候：插件能说话时以插件为主；插件没加载就用托盘气泡代播
            if (_cfg.Proactive.Enabled && _cfg.Proactive.SpeakViaTray && !_proxy.Paused
                && DateTime.Now - _lastProactiveTry >= TimeSpan.FromMinutes(Math.Max(1, _cfg.Proactive.MinGapMinutes))
                && !PluginAlive())
            {
                _lastProactiveTry = DateTime.Now;
                var r = await _proxy.RunProactiveAsync(false);
                if (r.Speak && r.Text.Length > 0)
                {
                    ToastForm.ShowToast(r.Text);
                    Log.Info($"主动播报：{r.Text}");
                }
                else if (r.Reason.Length > 0)
                {
                    Log.Info($"本轮不说：{r.Reason}");
                }
            }

            // 每 30 分钟做一次维护：清截图 + （游戏关着时）压缩记忆
            if (DateTime.Now - _lastMaintenance >= TimeSpan.FromMinutes(30))
            {
                _lastMaintenance = DateTime.Now;
                var m = await _proxy.RunMaintenanceAsync(false);
                Log.Info($"维护：{m.ToJsonString()}");
            }
        }
        catch (Exception ex) { Log.Warn("托盘定时任务异常：" + ex.Message); }
    }

    /// <summary>插件在 15 分钟内写过日志，说明它在说话，就不重复播报。</summary>
    private static bool PluginAlive()
    {
        try
        {
            var path = Path.Combine(Program.CurrentConfig?.DataDir ?? Config.DefaultDataDir, "plugin.log");
            return File.Exists(path) && DateTime.Now - File.GetLastWriteTime(path) < TimeSpan.FromMinutes(15);
        }
        catch { return false; }
    }
    private void TogglePause()
    {
        _proxy.Paused = !_proxy.Paused;
        Program.Paused = _proxy.Paused;
        _pauseItem.Text = _proxy.Paused ? "恢复感知（Ctrl+Alt+Shift+P）" : "暂停感知（Ctrl+Alt+Shift+P）";
        _icon.Icon = _proxy.Paused ? _iconPaused : _iconNormal;
        Notify("PetEyes", _proxy.Paused ? "已闭眼：不截图、不联网" : "已睁眼");
        RefreshStatus();
    }

    public void Notify(string title, string message)
    {
        try
        {
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = message;
            _icon.ShowBalloonTip(4000);
        }
        catch { }
    }

    private void RefreshStatus()
    {
        var s = _ledger.Snapshot();
        var pct = _cfg.Budget.DailyYuan > 0 ? s.SpentToday / _cfg.Budget.DailyYuan : 0;
        var act = _monitor.GetSnapshot();
        var head = _proxy.Paused ? "已暂停" : "运行中";
        _statusItem.Text = $"{head} · 今日 ¥{s.SpentToday:0.000}/{_cfg.Budget.DailyYuan:0.00}（{pct:P0}）· {s.Requests} 次 · 搜 {s.Searches}";
        var proc = string.IsNullOrEmpty(act.Process) ? "—" : act.Process;
        _icon.Text = $"PetEyes {head} ¥{s.SpentToday:0.000} | {proc}";
        _icon.Icon = _proxy.Paused ? _iconPaused : _iconNormal;

        // 每 10 分钟一条心跳：进程如果悄无声息消失，日志里能看出最后活到几点
        _heartbeat++;
        if (_heartbeat % 120 == 0)
            Log.Info($"心跳 运行 {(DateTime.Now - _startedAt).TotalMinutes:0} 分钟，累计请求 {s.Requests}");
    }

    private void LookOnce()
    {
        var shot = ScreenCapture.Capture(_monitor, _cfg, out var note);
        var act = _monitor.GetSnapshot();
        if (shot is null)
        {
            Notify("看不到", note);
            return;
        }
        var path = Path.Combine(_cfg.DataDir, "last-shot.jpg");
        File.WriteAllBytes(path, shot.Jpeg);
        Notify("截了一张", $"{shot.Width}x{shot.Height} {shot.Jpeg.Length / 1024}KB ({shot.Source}) {note}");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static void OpenPath(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private static Icon MakeEyeIcon(bool closed = false)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        var bg = closed ? Color.FromArgb(160, 160, 160) : Color.FromArgb(70, 140, 255);
        using var brush = new SolidBrush(bg);
        g.FillEllipse(brush, 2, 2, 28, 28);
        using var white = new SolidBrush(Color.White);
        if (closed)
        {
            using var pen = new Pen(Color.White, 3);
            g.DrawLine(pen, 8, 16, 24, 16);
        }
        else
        {
            g.FillEllipse(white, 8, 10, 16, 12);
            using var pupil = new SolidBrush(Color.FromArgb(30, 40, 60));
            g.FillEllipse(pupil, 13, 12, 6, 8);
        }
        var h = bmp.GetHicon();
        return Icon.FromHandle(h);
    }

    private void Quit()
    {
        Log.Info("用户从托盘退出");
        _timer.Stop();
        _icon.Visible = false;
        _cts.Cancel();
        _proxy.Stop();
        _hotkey.Close();
        ExitThread();
    }
}

/// <summary>只为了注册全局热键而存在的隐藏窗体。</summary>
internal sealed class HotkeyForm : Form
{
    private const int WM_HOTKEY = 0x0312;
    private const int MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Action _onHotkey;

    public HotkeyForm(Action onHotkey)
    {
        _onHotkey = onHotkey;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        Opacity = 0;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-2000, -2000);
        Size = new Size(1, 1);
        _ = Handle;   // 强制建句柄 → 触发 OnHandleCreated 注册热键（本窗体永不显示，Load 不会触发）
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!RegisterHotKey(Handle, 1, MOD_CONTROL | MOD_ALT | MOD_SHIFT, (int)Keys.P))
            Log.Warn($"全局热键 Ctrl+Alt+Shift+P 注册失败（错误码 {Marshal.GetLastWin32Error()}），可能被其他程序占用。");
        else
            Log.Info("全局热键已注册：Ctrl+Alt+Shift+P");
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, 1);
        base.OnHandleDestroyed(e);
    }

    protected override void SetVisibleCore(bool value)
    {
        base.SetVisibleCore(false);   // 永不显示
        if (!IsHandleCreated) CreateHandle();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == 1)
        {
            _onHotkey();
            return;
        }
        base.WndProc(ref m);
    }
}

/// <summary>自己画的置顶小窗，避免托盘气泡被系统通知设置吞掉。</summary>
internal sealed class ToastForm : Form
{
    private static ToastForm? _current;
    private readonly System.Windows.Forms.Timer _life;

    private ToastForm(string text)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(32, 36, 46);
        Opacity = 0.97;
        Padding = new Padding(16, 12, 16, 12);

        var label = new Label
        {
            Text = "🐟  " + text,
            ForeColor = Color.FromArgb(235, 240, 250),
            Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular),
            AutoSize = true,
            MaximumSize = new Size(420, 0)
        };
        Controls.Add(label);

        var size = label.PreferredSize;
        ClientSize = new Size(size.Width + 32, size.Height + 24);

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(wa.Right - Width - 24, wa.Bottom - Height - 24);

        Click += (_, _) => Close();
        label.Click += (_, _) => Close();

        _life = new System.Windows.Forms.Timer { Interval = 7000 };
        _life.Tick += (_, _) => { _life.Stop(); Close(); };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _life.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _life.Dispose();
        if (ReferenceEquals(_current, this)) _current = null;
    }

    public static void ShowToast(string text)
    {
        try
        {
            _current?.Close();
            var f = new ToastForm(text);
            _current = f;
            f.Show();
        }
        catch (Exception ex) { Log.Warn("弹提示失败：" + ex.Message); }
    }
}