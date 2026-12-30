using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PetEyes;

internal sealed class CaptureResult
{
    public byte[] Jpeg = Array.Empty<byte>();
    public int Width;
    public int Height;
    public string Source = "";
    public string Note = "";
}

/// <summary>
/// 截屏策略：一律"抓屏幕区域"，再把桌宠自己的窗口涂黑。
/// 为什么不用 PrintWindow：浏览器/视频窗口是硬件合成，PrintWindow 经常抓空，
/// 抓空后回退成按坐标截屏，就会把桌宠自己的聊天窗一起截进去（实测踩过）。
/// </summary>
internal static class ScreenCapture
{
    public const int SRCCOPY = 0x00CC0020;
    public const int CAPTUREBLT = 0x40000000;
    private static readonly Color MaskColor = Color.FromArgb(28, 28, 30);

    public static CaptureResult? Capture(ActivityMonitor monitor, Config cfg, out string note, int? maxEdge = null)
    {
        note = "";
        var cur = monitor.GetSnapshot();
        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        if (vs.Width <= 0 || vs.Height <= 0) { note = "拿不到屏幕尺寸"; return null; }

        // 1) 抓一整块虚拟屏幕
        using var screen = ScreenBlt(vs.Left, vs.Top, vs.Width, vs.Height);
        if (screen is null) { note = "抓屏失败"; return null; }

        // 2) 决定要看哪一块
        WinRect target;
        var minimizedLast = false;
        if (cur.IsSelf || cur.Sensitive || cur.Rect.IsEmpty)
        {
            var last = monitor.LastForeign;
            if (last is null)
            {
                note = cur.Sensitive ? "前台是敏感窗口，且没有更早的普通窗口" : "只有桌宠自己的窗口，没有可看的画面";
                return null;
            }
            target = last.Rect;
            minimizedLast = Native.IsIconic(last.Hwnd);
            note = cur.Sensitive ? "前台是敏感窗口，改用上一个普通窗口" : "前台是桌宠窗口，改用上一个普通窗口";
        }
        else
        {
            target = cur.Rect;
        }

        // 窗口最小化/矩形异常时退回整屏
        if (minimizedLast || target.IsEmpty)
        {
            target = new WinRect(vs.Left, vs.Top, vs.Right, vs.Bottom);
            note += "（目标窗口已最小化，改抓整屏）";
        }

        var l = Math.Max(target.Left, vs.Left);
        var t = Math.Max(target.Top, vs.Top);
        var r = Math.Min(target.Right, vs.Right);
        var b = Math.Min(target.Bottom, vs.Bottom);
        if (r - l < 32 || b - t < 32) { note = "窗口太小或不可见"; return null; }

        using var crop = new Bitmap(r - l, b - t);
        using (var g = Graphics.FromImage(crop))
            g.DrawImage(screen, new Rectangle(0, 0, crop.Width, crop.Height),
                new Rectangle(l - vs.Left, t - vs.Top, crop.Width, crop.Height), GraphicsUnit.Pixel);

        // 3) 把桌宠自己的窗口涂黑（否则模型只会看到"咱俩的对话框"）
        var masked = 0;
        foreach (var rect in FindSelfWindowRects(cfg.SelfProcesses))
        {
            var il = Math.Max(rect.Left, l) - l;
            var it = Math.Max(rect.Top, t) - t;
            var ir = Math.Min(rect.Right, r) - l;
            var ib = Math.Min(rect.Bottom, b) - t;
            if (ir - il < 4 || ib - it < 4) continue;
            using var g = Graphics.FromImage(crop);
            using var brush = new SolidBrush(MaskColor);
            g.FillRectangle(brush, il, it, ir - il, ib - it);
            masked++;
        }
        if (masked > 0) note += $"（已遮挡 {masked} 个桌宠窗口）";

        if (IsMostlyUniform(crop)) { note = "截图内容几乎为空（可能是黑屏或受保护内容）"; return null; }

        // 4) 缩放 + 压缩
        using var scaled = Scale(crop, maxEdge ?? cfg.Screen.MaxEdge);
        var (w, h) = (scaled.Width, scaled.Height);
        using var ms = new MemoryStream();
        SaveJpeg(scaled, ms, cfg.Screen.JpegQuality);
        return new CaptureResult
        {
            Jpeg = ms.ToArray(),
            Width = w,
            Height = h,
            Source = masked > 0 ? "Screen+Mask" : "Screen",
            Note = note
        };
    }

    /// <summary>枚举属于"自己"的可见窗口矩形。</summary>
    private static List<WinRect> FindSelfWindowRects(string[] selfProcesses)
    {
        var result = new List<WinRect>();
        var cache = new Dictionary<uint, string>();

        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd)) return true;
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return true;
            if (!cache.TryGetValue(pid, out var name))
            {
                try { name = Process.GetProcessById((int)pid).ProcessName; }
                catch { name = ""; }
                cache[pid] = name;
            }
            if (name.Length == 0) return true;
            foreach (var s in selfProcesses)
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                if (!name.Contains(s, StringComparison.OrdinalIgnoreCase)) continue;
                var rect = Native.GetWindowRectDwm(hwnd);
                if (!rect.IsEmpty) result.Add(rect);
                break;
            }
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static Bitmap? ScreenBlt(int x, int y, int w, int h)
    {
        var screenDc = Native.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        var memDc = Native.CreateCompatibleDC(screenDc);
        var hBmp = Native.CreateCompatibleBitmap(screenDc, w, h);
        var old = Native.SelectObject(memDc, hBmp);
        try
        {
            if (!Native.BitBlt(memDc, 0, 0, w, h, screenDc, x, y, SRCCOPY | CAPTUREBLT)) return null;
            using var tmp = Image.FromHbitmap(hBmp);
            return new Bitmap(tmp);
        }
        finally
        {
            Native.SelectObject(memDc, old);
            Native.DeleteObject(hBmp);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static Bitmap Scale(Bitmap src, int maxEdge)
    {
        var edge = Math.Max(src.Width, src.Height);
        if (edge <= maxEdge) return new Bitmap(src);
        var k = (double)maxEdge / edge;
        var w = Math.Max(64, (int)(src.Width * k));
        var h = Math.Max(64, (int)(src.Height * k));
        var dst = new Bitmap(w, h);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, 0, 0, w, h);
        return dst;
    }

    private static bool IsMostlyUniform(Bitmap bmp)
    {
        long dark = 0, total = 0;
        var seen = new HashSet<int>();
        for (var y = 0; y < bmp.Height; y += Math.Max(1, bmp.Height / 40))
        {
            for (var x = 0; x < bmp.Width; x += Math.Max(1, bmp.Width / 40))
            {
                var c = bmp.GetPixel(x, y);
                total++;
                if (c.R < 14 && c.G < 14 && c.B < 14) dark++;
                if (seen.Count < 64) seen.Add(c.ToArgb());
            }
        }
        if (total == 0) return true;
        return dark > total * 0.97 || seen.Count <= 2;
    }

    private static void SaveJpeg(Bitmap bmp, Stream stream, int quality)
    {
        var encoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(Encoder.Quality, (long)Util.Clamp(quality, 40, 95));
        bmp.Save(stream, encoder, ps);
    }
}
