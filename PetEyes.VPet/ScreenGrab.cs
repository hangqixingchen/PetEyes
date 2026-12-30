using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace PetEyes.VPet;

/// <summary>屏幕信息与抓图。抓整屏后把桌宠自己的窗口涂黑，避免它只看到自己的对话框。</summary>
internal static class ScreenGrab
{
    private const int SrcCopy = 0x00CC0020, CaptureBlt = 0x40000000;
    private static readonly Color MaskColor = Color.FromArgb(28, 28, 30);

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);

    public sealed class Shot
    {
        public byte[] Jpeg = Array.Empty<byte>();
        public int Width, Height;
        public string Note = "";
    }

    public static string DescribeForeground()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return "";
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            string proc;
            try { proc = Process.GetProcessById((int)pid).ProcessName; }
            catch { proc = "?"; }
            var title = sb.ToString();
            return string.Equals(proc, "VPet-Simulator.Windows", StringComparison.OrdinalIgnoreCase)
                ? "主人正在和你聊天（前台是桌宠自己的窗口）"
                : $"前台：{proc} —— {Trim(title, 60)}";
        }
        catch { return ""; }
    }

    public static Shot? Capture(int maxEdge, int quality)
    {
        try
        {
            var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (screen.Width <= 0) return null;

            using var full = BitBltBitmap(screen.Left, screen.Top, screen.Width, screen.Height);
            if (full is null) return null;

            // 桌宠在前台时抓整屏；否则只截前台窗口那块
            var fg = GetForegroundWindow();
            GetWindowThreadProcessId(fg, out var fgPid);
            var selfPid = (uint)Environment.ProcessId;
            var rect = new Rect { Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom };
            var note = "";
            if (fgPid != 0 && fgPid != selfPid && GetWindowRect(fg, out var fr) && fr.Right - fr.Left > 64 && fr.Bottom - fr.Top > 64)
            {
                var chk = full;
                var l = Math.Max(fr.Left, screen.Left) - screen.Left;
                var t = Math.Max(fr.Top, screen.Top) - screen.Top;
                var r = Math.Min(fr.Right, screen.Right) - screen.Left;
                var b = Math.Min(fr.Bottom, screen.Bottom) - screen.Top;
                if (r - l > 64 && b - t > 64) rect = new Rect { Left = l, Top = t, Right = r, Bottom = b };
                note = "前台窗口";
            }
            else note = "整屏（前台是桌宠自己）";

            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;
            using var crop = new Bitmap(w, h);
            using (var g = Graphics.FromImage(crop))
                g.DrawImage(full, new Rectangle(0, 0, w, h), new Rectangle(rect.Left, rect.Top, w, h), GraphicsUnit.Pixel);

            // 把桌宠自己的窗口涂黑
            var masked = 0;
            foreach (var r in SelfWindowRects())
            {
                var l = Math.Max(r.Left, rect.Left + screen.Left) - rect.Left - screen.Left;
                var t = Math.Max(r.Top, rect.Top + screen.Top) - rect.Top - screen.Top;
                var rr = Math.Min(r.Right, rect.Right + screen.Left) - rect.Left - screen.Left;
                var bb = Math.Min(r.Bottom, rect.Bottom + screen.Top) - rect.Top - screen.Top;
                if (rr - l < 4 || bb - t < 4) continue;
                using var g = Graphics.FromImage(crop);
                using var brush = new SolidBrush(MaskColor);
                g.FillRectangle(brush, l, t, rr - l, bb - t);
                masked++;
            }
            if (masked > 0) note += $"，已遮挡 {masked} 个桌宠窗口";

            using var scaled = Scale(crop, maxEdge);
            using var ms = new MemoryStream();
            SaveJpeg(scaled, ms, quality);
            return new Shot { Jpeg = ms.ToArray(), Width = scaled.Width, Height = scaled.Height, Note = note };
        }
        catch (Exception ex)
        {
            PluginLog.Write("截图失败：" + ex.Message);
            return null;
        }
    }

    private static List<Rect> SelfWindowRects()
    {
        var list = new List<Rect>();
        var selfPid = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == selfPid && GetWindowRect(h, out var r) && r.Right - r.Left > 8 && r.Bottom - r.Top > 8)
                list.Add(r);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static Bitmap? BitBltBitmap(int x, int y, int w, int h)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        var memDc = CreateCompatibleDC(screenDc);
        var bmp = CreateCompatibleBitmap(screenDc, w, h);
        var old = SelectObject(memDc, bmp);
        try
        {
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, x, y, SrcCopy | CaptureBlt)) return null;
            using var tmp = Image.FromHbitmap(bmp);
            return new Bitmap(tmp);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(bmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static Bitmap Scale(Bitmap src, int maxEdge)
    {
        var edge = Math.Max(src.Width, src.Height);
        if (edge <= maxEdge) return new Bitmap(src);
        var k = (double)maxEdge / edge;
        var dst = new Bitmap(Math.Max(64, (int)(src.Width * k)), Math.Max(64, (int)(src.Height * k)));
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.DrawImage(src, 0, 0, dst.Width, dst.Height);
        return dst;
    }

    private static void SaveJpeg(Bitmap bmp, Stream stream, int quality)
    {
        var encoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(quality, 40, 95));
        bmp.Save(stream, encoder, ps);
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
