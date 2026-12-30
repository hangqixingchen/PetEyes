using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PetEyes;

public readonly record struct WinRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 1 || Height <= 1;
}

public sealed class ActivityState
{
    public IntPtr Hwnd { get; set; }
    public string Process { get; set; } = "";
    public string Title { get; set; } = "";
    public WinRect Rect { get; set; }
    public DateTime SinceLocal { get; set; } = DateTime.Now;
    public double IdleSeconds { get; set; }
    public bool IsSelf { get; set; }
    public bool Sensitive { get; set; }

    public TimeSpan Dwell => DateTime.Now - SinceLocal;
    public string DwellText => Dwell.TotalSeconds < 60
        ? $"{(int)Dwell.TotalSeconds} 秒"
        : $"{(int)Dwell.TotalMinutes} 分钟";
}

/// <summary>每 2 秒采样一次前台窗口，纯本地、零成本。记住"最后一个不是 VPet 的窗口"。</summary>
public sealed class ActivityMonitor
{
    public ActivityState Current { get; } = new();
    public ActivityState? LastForeign { get; private set; }

    private readonly string[] _selfProcesses;
    private readonly string[] _blackProcesses;
    private readonly string[] _blackTitles;
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _stop;

    public ActivityMonitor(string[] selfProcesses, string[] blackProcesses, string[] blackTitles)
    {
        _selfProcesses = selfProcesses;
        _blackProcesses = blackProcesses;
        _blackTitles = blackTitles;
    }

    public void Start()
    {
        // 先用当前前台窗口初始化，避免第一条消息显示"未知"
        Sample();
        _thread = new Thread(Loop) { IsBackground = true, Name = "PetEyes.Activity" };
        _thread.Start();
    }

    public void Stop() => _stop = true;

    private void Loop()
    {
        while (!_stop)
        {
            try { Sample(); } catch (Exception ex) { Log.Warn("采样失败：" + ex.Message); }
            Thread.Sleep(2000);
        }
    }

    private void Sample()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;

        var sb = new StringBuilder(512);
        Native.GetWindowText(hwnd, sb, sb.Capacity);
        var title = sb.ToString();

        Native.GetWindowThreadProcessId(hwnd, out var pid);
        string proc;
        try { proc = Process.GetProcessById((int)pid).ProcessName; }
        catch { proc = "?"; }

        var rect = Native.GetWindowRectDwm(hwnd);
        var idle = Native.GetIdleSeconds();

        var isSelf = IsSelfProcess(proc);
        var sensitive = IsSensitive(proc, title);

        lock (_gate)
        {
            var changed = Current.Hwnd != hwnd
                          || !string.Equals(Current.Title, title, StringComparison.Ordinal)
                          || !string.Equals(Current.Process, proc, StringComparison.OrdinalIgnoreCase);

            if (changed)
            {
                Current.Hwnd = hwnd;
                Current.Process = proc;
                Current.Title = title;
                Current.Rect = rect;
                Current.SinceLocal = DateTime.Now;
            }
            Current.IdleSeconds = idle;
            Current.IsSelf = isSelf;
            Current.Sensitive = sensitive;

            if (!isSelf && !rect.IsEmpty && !sensitive && !Native.IsIconic(hwnd))
                LastForeign = Snapshot(Current);
        }
    }

    private static ActivityState Snapshot(ActivityState s) => new()
    {
        Hwnd = s.Hwnd,
        Process = s.Process,
        Title = s.Title,
        Rect = s.Rect,
        SinceLocal = s.SinceLocal,
        IdleSeconds = s.IdleSeconds,
        IsSelf = s.IsSelf,
        Sensitive = s.Sensitive
    };

    public ActivityState GetSnapshot()
    {
        lock (_gate) return Snapshot(Current);
    }

    private bool IsSelfProcess(string proc)
    {
        foreach (var p in _selfProcesses)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            if (proc.Contains(p, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return string.Equals(proc, Environment.ProcessPath is null ? "" : Path.GetFileNameWithoutExtension(Environment.ProcessPath),
            StringComparison.OrdinalIgnoreCase);
    }

    private bool IsSensitive(string proc, string title)
    {
        foreach (var p in _blackProcesses)
            if (!string.IsNullOrWhiteSpace(p) && proc.Contains(p, StringComparison.OrdinalIgnoreCase))
                return true;
        foreach (var k in _blackTitles)
            if (!string.IsNullOrWhiteSpace(k) && title.Contains(k, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}

internal static class Native
{
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    public static WinRect GetWindowRectDwm(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, Marshal.SizeOf<RECT>()) == 0
            && r.Right > r.Left && r.Bottom > r.Top)
            return new WinRect(r.Left, r.Top, r.Right, r.Bottom);
        if (GetWindowRect(hwnd, out var r2))
            return new WinRect(r2.Left, r2.Top, r2.Right, r2.Bottom);
        return default;
    }

    public static double GetIdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 0;
        var elapsed = (uint)Environment.TickCount - info.dwTime;
        return elapsed / 1000.0;
    }
}
