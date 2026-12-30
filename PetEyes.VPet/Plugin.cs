using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using VPet_Simulator.Core;
using VPet_Simulator.Windows.Interface;

namespace PetEyes.VPet;

/// <summary>
/// 单 DLL 自包含版本：不依赖任何外部程序。
/// 每 60 秒醒一次——定期截屏请模型说一句话，另外随机自己找活儿干（工作/学习/玩）。
/// </summary>
public sealed class Plugin : MainPlugin
{
    private DispatcherTimer? _timer;
    private ModConfig _cfg = new();
    private Budget? _budget;
    private readonly Random _rng = new();
    private readonly Queue<string> _recent = new();

    private DateTime _startedAt = DateTime.Now;
    private DateTime _lastProactive = DateTime.MinValue;
    private DateTime _nextActionAt = DateTime.MaxValue;
    private string _day = DateTime.Now.ToString("yyyy-MM-dd");
    private int _spokenToday;
    private bool _busy;
    private HwndSource? _hotkeySource;
    private AdjustForm? _adjust;
    private AskForm? _ask;
    private string _askHotkey = "";
    private bool _proxyStarted;
    private EmoteForm? _emote;
    private DispatcherTimer? _emoteTimer;
    private DispatcherTimer? _emoteGuard;

    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Warmup = TimeSpan.FromMinutes(2);

    public Plugin(IMainWindow mw) : base(mw) { }

    public override string PluginName => "PetEyes";

    public override void LoadPlugin()
    {
        try
        {
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DeepSeekWhale", "eyes");
            Directory.CreateDirectory(dataDir);

            PluginLog.Init(dataDir);
            PluginLog.Write($"启动：数据目录={dataDir}");

            _cfg = ModConfig.Load(dataDir);
            _budget = new Budget(dataDir);
            var key = _cfg.ResolveKey();
            PluginLog.Write(key.Length > 0
                ? $"API 就绪：{_cfg.ApiUrl} / {_cfg.Model} / Key {key[..4]}…{key[^3..]}"
                : "还没有 API Key，请到 MOD 设置里填一次");

            TryStartEmbeddedProxy();

            _startedAt = DateTime.Now;
            _nextActionAt = DateTime.Now.AddMinutes(Rand(_cfg.ActionMinMinutes, _cfg.ActionMaxMinutes));

            MW.Dispatcher.Invoke(() =>
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background, MW.Dispatcher) { Interval = TickInterval };
                _timer.Tick += async (_, _) => await TickAsync();
                _timer.Start();
                SetupHotkey();

                _emoteTimer = new DispatcherTimer(DispatcherPriority.Background, MW.Dispatcher);
                _emoteTimer.Tick += (_, _) => OnEmoteTick();
                _emoteGuard = new DispatcherTimer(DispatcherPriority.Background, MW.Dispatcher)
                {
                    Interval = TimeSpan.FromSeconds(5)
                };
                _emoteGuard.Tick += (_, _) => GuardEmoteTimer();
            });

            PluginLog.Write($"热键：Ctrl+Alt+E 调节面板 / {(_askHotkey.Length > 0 ? _askHotkey : "（无）")} 联网问答 / Ctrl+Alt+M 表情包");
        }
        catch (Exception ex)
        {
            PluginLog.Write("启动失败：" + ex);
        }
    }

    public override void EndGame()
    {
        try { _timer?.Stop(); _emoteTimer?.Stop(); _emoteGuard?.Stop(); } catch { }
        if (_proxyStarted) { try { PetEyes.ProxyHost.Stop(); } catch { } }
        try
        {
            if (_hotkeySource is not null)
            {
                UnregisterHotKey(_hotkeySource.Handle, 1);
                UnregisterHotKey(_hotkeySource.Handle, 2);
                UnregisterHotKey(_hotkeySource.Handle, 3);
                _hotkeySource.Dispose();
                _hotkeySource = null;
            }
        }
        catch { }
        PluginLog.Write("退出");
    }

    /// <summary>MOD 设置入口（VPet 的 MOD 管理器 → 设置）。</summary>
    private SettingsForm? _settings;

    public override void Setting()
    {
        try
        {
            MW.Dispatcher.Invoke(() =>
            {
                if (_settings is { IsDisposed: false })
                {
                    _settings.Activate();
                    return;
                }
                _settings = new SettingsForm(_cfg, key => { _cfg.SetKey(key); _cfg.Save(); }, ShowEmote);
                _settings.FormClosed += (_, _) =>
                {
                    _settings = null;
                    try
                    {
                        _cfg = ModConfig.Load(_cfg.DataDir);
                        _budget = new Budget(_cfg.DataDir);
                        PluginLog.Write("设置已保存并重新加载");
                    }
                    catch (Exception ex) { PluginLog.Write("重载设置失败：" + ex.Message); }
                };
                _settings.Show();
            });
        }
        catch (Exception ex)
        {
            PluginLog.Write("打开设置窗口失败：" + ex);
        }
    }

    // —— 全局热键：Ctrl+Alt+E 打开调节面板 ——
    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int WmHotkey = 0x0312;

    private void SetupHotkey()
    {
        try
        {
            var p = new HwndSourceParameters("PetEyesHotkey")
            {
                WindowStyle = 0,
                ParentWindow = (IntPtr)(-3)   // HWND_MESSAGE：只收消息，不显示
            };
            _hotkeySource = new HwndSource(p);
            _hotkeySource.AddHook(HotkeyHook);
            // MOD_CONTROL | MOD_ALT | 'E'
            if (!RegisterHotKey(_hotkeySource.Handle, 1, 0x0002 | 0x0001, (uint)Keys.E))
                PluginLog.Write("热键 Ctrl+Alt+E 注册失败（可能被占用），可从 MOD 设置打开面板");
            // 联网问答热键：从候选里挑一个能注册的（有些组合会被输入法/聊天软件占用）
            var candidates = new (uint Mod, uint Vk, string Name)[]
            {
                (0x0002 | 0x0001, (uint)Keys.Q, "Ctrl+Alt+Q"),
                (0x0002 | 0x0001, (uint)Keys.W, "Ctrl+Alt+W"),
                (0x0002 | 0x0001, (uint)Keys.A, "Ctrl+Alt+A"),
                (0x0002 | 0x0004, (uint)Keys.Q, "Ctrl+Shift+Q")
            };
            foreach (var (mod, vk, name) in candidates)
            {
                if (!RegisterHotKey(_hotkeySource.Handle, 2, mod, vk)) continue;
                _askHotkey = name;
                break;
            }
            if (_askHotkey.Length == 0)
                PluginLog.Write("联网问答热键都注册失败，请从 MOD 设置里打开");
            // 表情包管理：Ctrl+Alt+M
            if (!RegisterHotKey(_hotkeySource.Handle, 3, 0x0002 | 0x0001, (uint)Keys.M))
                PluginLog.Write("热键 Ctrl+Alt+M 注册失败（不影响右键菜单入口）");
        }
        catch (Exception ex)
        {
            PluginLog.Write("热键注册异常：" + ex.Message);
        }
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (id == 1) { PluginLog.Write("收到热键 Ctrl+Alt+E"); ShowAdjust(); handled = true; }
            else if (id == 2) { PluginLog.Write($"收到热键 {_askHotkey}"); ShowAsk(); handled = true; }
            else if (id == 3) { PluginLog.Write("收到热键 Ctrl+Alt+M"); ShowEmote(); handled = true; }
        }
        return IntPtr.Zero;
    }

    /// <summary>打开调节面板（主动说话间隔 / 干活间隔），改完即时生效。</summary>
    public void ShowAdjust()
    {
        try
        {
            PluginLog.Write("打开调节面板");
            if (_adjust is { IsDisposed: false })
            {
                _adjust.Activate();
                return;
            }

            var strength = MW.Core?.Save?.Strength ?? 0;
            _adjust = new AdjustForm(_cfg, strength, () =>
            {
                PluginLog.Write($"调节已更新：说话间隔 {_cfg.MinGapMinutes} 分钟（{(_cfg.ProactiveEnabled ? "开" : "关")}），" +
                                $"干活间隔 {_cfg.ActionMinMinutes}–{_cfg.ActionMaxMinutes} 分钟（{(_cfg.AutoActionEnabled ? "开" : "关")}）");
            });
            _adjust.FormClosed += (_, _) => _adjust = null;
            _adjust.Show();
        }
        catch (Exception ex) { PluginLog.Write("打开调节面板失败：" + ex.Message); }
    }
    // —— 表情包管理（桥接「萝莉斯学会发送表情包」）——

    /// <summary>在桌宠右键菜单加一个入口。</summary>
    public override void LoadDIY()
    {
        try
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = "表情包管理…",
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center
            };
            item.Click += (_, _) => ShowEmote();
            MW.Main.ToolBar.MenuDIY.Items.Add(item);
            PluginLog.Write("已添加表情包管理入口");
        }
        catch (Exception ex) { PluginLog.Write("添加表情包入口失败：" + ex.Message); }
        ApplyEmoteTakeover();
    }

    public void ShowEmote()
    {
        try
        {
            if (_emote is { IsDisposed: false }) { _emote.Activate(); return; }
            _emote = new EmoteForm(MW, _cfg, ApplyEmoteTakeover);
            _emote.FormClosed += (_, _) => _emote = null;
            _emote.Show();
        }
        catch (Exception ex) { PluginLog.Write("打开表情包面板失败：" + ex.Message); }
    }

    /// <summary>接管或归还表情包 mod 自己的定时器。</summary>
    private void ApplyEmoteTakeover()
    {
        try
        {
            var mgr = EmoteMod.Find(MW);
            if (mgr is null) return;

            if (!_cfg.EmoteTakeover)
            {
                _emoteTimer?.Stop();
                _emoteGuard?.Stop();
                EmoteMod.StartTimer(mgr);
                PluginLog.Write("表情包：已恢复 mod 原生节奏");
                return;
            }

            EmoteMod.StopTimer(mgr);
            if (_emoteGuard is not null && !_emoteGuard.IsEnabled) _emoteGuard.Start();
            ScheduleEmote();
            PluginLog.Write($"表情包：接管，间隔 {_cfg.EmoteMinMinutes:0.0}~{_cfg.EmoteMaxMinutes:0.0} 分钟");
        }
        catch (Exception ex) { PluginLog.Write("表情包接管失败：" + ex.Message); }
    }

    private void ScheduleEmote()
    {
        if (!_cfg.EmoteTakeover || _emoteTimer is null) return;
        var lo = Math.Max(0.2, Math.Min(_cfg.EmoteMinMinutes, _cfg.EmoteMaxMinutes));
        var hi = Math.Max(lo, Math.Max(_cfg.EmoteMinMinutes, _cfg.EmoteMaxMinutes));
        var loSec = Math.Max(10, (int)Math.Round(lo * 60));
        var hiSec = Math.Max(loSec, (int)Math.Round(hi * 60));
        var sec = hiSec <= loSec ? loSec : _rng.Next(loSec, hiSec + 1);
        _emoteTimer.Stop();
        _emoteTimer.Interval = TimeSpan.FromSeconds(sec);
        _emoteTimer.Start();
    }

    private void OnEmoteTick()
    {
        try
        {
            if (!_cfg.EmoteTakeover) { _emoteTimer?.Stop(); return; }
            var mgr = EmoteMod.Find(MW);
            if (mgr is null) return;
            EmoteMod.StopTimer(mgr);
            if (EmoteMod.ShowNow(mgr)) PluginLog.Write("表情包：发了一张");
            ScheduleEmote();
        }
        catch (Exception ex) { PluginLog.Write("表情包定时失败：" + ex.Message); }
    }

    /// <summary>每 5 秒压一次 mod 自己的定时器，防止它抢着发（比如点了它菜单里的「开启」）。</summary>
    private void GuardEmoteTimer()
    {
        try
        {
            if (!_cfg.EmoteTakeover) return;
            var mgr = EmoteMod.Find(MW);
            if (mgr is not null) EmoteMod.StopTimer(mgr);
        }
        catch { }
    }

    private void EnsureEmote()
    {
        if (!_cfg.EmoteTakeover) return;
        if (_emoteTimer is { IsEnabled: true }) return;
        if (EmoteMod.Find(MW) is null) return;
        ApplyEmoteTakeover();
    }
    /// <summary>联网问答面板。</summary>
    public void ShowAsk()
    {
        try
        {
            if (_ask is { IsDisposed: false })
            {
                _ask.Activate();
                return;
            }
            if (_budget is null) _budget = new Budget(_cfg.DataDir);
            _ask = new AskForm(_cfg, _budget, text =>
            {
                try { MW.Main.Say(text, "", false, ""); } catch { }
            });
            _ask.FormClosed += (_, _) => _ask = null;
            _ask.Show();
        }
        catch (Exception ex) { PluginLog.Write("打开问答面板失败：" + ex.Message); }
    }
    /// <summary>
    /// 把代理跑在游戏进程里：不再需要单独开"启动桌宠眼睛"。
    /// 如果端口上已经有代理（外部的托盘程序），就直接复用，不重复启动。
    /// </summary>
    private void TryStartEmbeddedProxy()
    {
        try
        {
            var port = _cfg.ProxyPort <= 0 ? 19001 : _cfg.ProxyPort;

            if (PetEyes.ProxyHost.IsAlive(port))
            {
                PluginLog.Write($"端口 {port} 上已有代理在运行（外部程序），内置代理不再启动");
                return;
            }

            EnsureProxyConfig(port);

            var ok = PetEyes.ProxyHost.Start(port, _cfg.DataDir, out var message);
            _proxyStarted = ok;
            PluginLog.Write(ok ? "内置代理：" + message : "内置代理启动失败：" + message);
        }
        catch (Exception ex)
        {
            PluginLog.Write("内置代理异常：" + ex.Message);
        }
    }

    /// <summary>让代理和自己的 Key/上游保持一致（只在代理还没有配置文件时生成）。</summary>
    private void EnsureProxyConfig(int port)
    {
        try
        {
            var path = Path.Combine(_cfg.DataDir, "config.json");
            if (File.Exists(path)) return;
            var json = new System.Text.Json.Nodes.JsonObject
            {
                ["Port"] = port,
                ["UpstreamBaseUrl"] = _cfg.ApiUrl,
                ["ApiKeyProtected"] = _cfg.KeyProtected
            };
            File.WriteAllText(path, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
            PluginLog.Write("已为内置代理生成 config.json");
        }
        catch (Exception ex) { PluginLog.Write("生成代理配置失败：" + ex.Message); }
    }
    /// <summary>清理数据目录里过期的截图/临时文件（每次心跳都做，避免垃圾堆积）。</summary>
    private void CleanupImages()
    {
        try
        {
            var dir = _cfg.DataDir;
            if (!Directory.Exists(dir)) return;
            var cutoff = DateTime.Now.AddMinutes(-1);
            foreach (var pattern in new[] { "*.jpg", "*.jpeg", "*.png", "*.tmp" })
            {
                foreach (var f in Directory.GetFiles(dir, pattern, SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if (fi.LastWriteTime < cutoff) fi.Delete();
                    }
                    catch { }
                }
            }
        }
        catch { }
    }
    private async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            RollDay();
            CleanupImages();
            EnsureEmote();
            if (DateTime.Now - _startedAt < Warmup) return;

            if (_cfg.ProactiveEnabled && DateTime.Now - _lastProactive >= TimeSpan.FromMinutes(Math.Max(1, _cfg.MinGapMinutes)))
            {
                if (await TryProactiveAsync()) _lastProactive = DateTime.Now;
            }

            if (_cfg.AutoActionEnabled && DateTime.Now >= _nextActionAt)
                await TryActionAsync();
        }
        catch (Exception ex)
        {
            PluginLog.Write("Tick 异常：" + ex.Message);
        }
        finally { _busy = false; }
    }

    private async Task<bool> TryProactiveAsync()
    {
        if (IsQuietNow()) { PluginLog.Write("安静时段，跳过"); return false; }
        if (_spokenToday >= _cfg.DailyLimit) { PluginLog.Write("今日主动发言已达上限"); return false; }
        if (_budget is { } b && !b.Allow(_cfg.DailyBudgetYuan)) { PluginLog.Write("今日预算已用完"); return false; }

        var key = _cfg.ResolveKey();
        if (string.IsNullOrWhiteSpace(key)) { PluginLog.Write("没有 Key，跳过"); return false; }

        var shot = _cfg.ScreenEnabled ? ScreenGrab.Capture(_cfg.MaxEdge, _cfg.JpegQuality) : null;
        var env = BuildEnv(shot);
        var persona = string.IsNullOrWhiteSpace(_cfg.Persona)
            ? "你是主人桌面上的桌宠，性格三分傲七分娇，说话很短。"
            : _cfg.Persona;

        var system = persona + "\n\n[主动问候任务] 你刚瞄了一眼主人的屏幕。根据下面的信息，主动说一句 1~12 个字的话" +
                     "（问候、吐槽、关心、提醒都行）。只在真的值得开口时说；没什么可说就只回复 SKIP。" +
                     "不要解释、不要复述屏幕内容、不要问“需要帮忙吗”，不要每次都打招呼，也不要说“我一直在看着你”。";

        var reply = await Llm.AskAsync(_cfg, key, system, env, shot?.Jpeg);
        if (reply is null) return true;

        _budget?.Add(reply.Cost);
        PluginLog.Write($"调用完成 in={reply.PromptTokens} out={reply.CompletionTokens} ¥{reply.Cost:0.00000}" +
                        (shot is null ? "" : $" 图 {shot.Width}x{shot.Height}"));

        var text = Clean(reply.Text);
        if (text.Length == 0 || text.Contains("SKIP", StringComparison.OrdinalIgnoreCase))
        {
            PluginLog.Write("模型觉得没什么可说");
            return true;
        }
        if (_recent.Contains(text)) { PluginLog.Write("和之前重复，跳过"); return true; }

        _recent.Enqueue(text);
        while (_recent.Count > 6) _recent.Dequeue();
        _spokenToday++;
        await SayAsync(text);
        return true;
    }

    private async Task TryActionAsync()
    {
        _nextActionAt = DateTime.Now.AddMinutes(Rand(_cfg.ActionMinMinutes, _cfg.ActionMaxMinutes));

        var main = MW.Main;
        if (main is null || MW.Core?.Save is not { } save) { PluginLog.Write("拿不到游戏状态，跳过动作"); return; }
        if (!MW.Set.EnableFunction) { PluginLog.Write("跳过动作：游戏未启用数据功能"); return; }
        if (main.State != Main.WorkingState.Nomal) { PluginLog.Write($"跳过动作：当前 {main.State}（{main.NowWork?.NameTrans}）"); return; }

        if (save.Strength < 25)
        {
            await SayAsync("没力气了。");
            PluginLog.Write($"体力低（{save.Strength:0}），不干活");
            return;
        }

        main.WorkList(out var work, out var study, out var play);
        var level = save.Level;
        var pool = new List<GraphHelper.Work>();
        foreach (var list in new[] { work, study, play })
            if (list is not null)
                foreach (var w in list)
                    if (w is not null && w.LevelLimit <= level + 3) pool.Add(w);
        if (pool.Count == 0) { PluginLog.Write("没有可选的活"); return; }

        var pick = pool[_rng.Next(pool.Count)];
        var started = false;
        await MW.Dispatcher.InvokeAsync(() => started = main.StartWork(pick));
        PluginLog.Write(started ? $"开始干活：{pick.NameTrans}（体力 {save.Strength:0}）" : $"没开起来：{pick.NameTrans}");
        if (started)
        {
            var lines = new[] { "开工。", "我干会儿活。", "别打扰我。", "我去忙了。" };
            await SayAsync(lines[_rng.Next(lines.Length)]);
        }
    }

    private Task SayAsync(string text) =>
        MW.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                MW.Main.Say(text, "", false, "");
                PluginLog.Write($"说：{text}");
            }
            catch (Exception ex) { PluginLog.Write("说话失败：" + ex.Message); }
        }).Task;

    private string BuildEnv(ScreenGrab.Shot? shot)
    {
        var sb = new StringBuilder();
        var now = DateTime.Now;
        sb.Append($"[环境] {now:yyyy-MM-dd} {Weekday(now.DayOfWeek)} {now:HH:mm}（本地时间）。");
        var fg = ScreenGrab.DescribeForeground();
        if (fg.Length > 0) sb.Append("[屏幕] ").Append(fg).Append('。');
        if (shot is null) sb.Append("[屏幕] 这次没截到图，只能凭上面的信息说。");
        else sb.Append($"（附了一张 {shot.Width}x{shot.Height} 的截图，{shot.Note}）");
        if (MW.Core?.Save is not { } save) return sb.ToString();
        sb.Append($"[状态] 体力 {save.Strength:0}、心情 {save.Feeling:0}、等级 {save.Level}、金钱 {save.Money:0}。");
        return sb.ToString();
    }

    private static string Clean(string s)
    {
        var t = s.Replace("<ds_system>", "").Replace("</ds_system>", "").Trim();
        if (t.Length > 40) t = t[..30];
        return t;
    }

    private void RollDay()
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (today == _day) return;
        _day = today;
        _spokenToday = 0;
    }

    private bool IsQuietNow()
    {
        if (!TimeSpan.TryParse(_cfg.QuietStart, out var start)) return false;
        if (!TimeSpan.TryParse(_cfg.QuietEnd, out var end)) return false;
        var now = DateTime.Now.TimeOfDay;
        return start <= end ? now >= start && now < end : now >= start || now < end;
    }

    private int Rand(int min, int max) => max <= min ? Math.Max(1, min) : _rng.Next(min, max + 1);

    private static string Weekday(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日"
    };
}
