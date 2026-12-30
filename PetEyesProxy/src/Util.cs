using System.Globalization;
using System.Text;

namespace PetEyes;

internal static class Log
{
    private static readonly object Gate = new();
    private static string? _path;

    public static string? Path { get => _path; set => _path = value; }
    public static bool Echo { get; set; }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERR ", msg);

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {msg}";
        if (Echo) Console.WriteLine(line);
        if (_path is null) return;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
                File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                {
                    var old = _path + ".1";
                    File.Copy(_path, old, true);
                    File.WriteAllText(_path, "");
                }
            }
        }
        catch { /* 日志失败不影响主流程 */ }
    }
}

internal static class Util
{
    private const string PeakTz = "Asia/Shanghai";

    /// <summary>北京时间周一至周五 9:00-12:00、14:00-18:00 为高峰（法定节假日未处理，按工作日近似）。</summary>
    public static bool IsPeakNow()
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
        var t = now.TimeOfDay;
        return (t >= new TimeSpan(9, 0, 0) && t < new TimeSpan(12, 0, 0))
            || (t >= new TimeSpan(14, 0, 0) && t < new TimeSpan(18, 0, 0));
    }

    public static DateTimeOffset NowCn()
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
        return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
    }

    public static string TodayCn() => NowCn().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string WeekdayCn(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日"
    };

    /// <summary>粗估 token：中文按 1 字≈1 token，其余按 4 字符≈1 token。</summary>
    public static int EstimateTokens(string text)
    {
        int cjk = 0, other = 0;
        foreach (var ch in text)
        {
            if (ch >= 0x2E80 && ch <= 0x9FFF) cjk++;
            else other++;
        }
        return cjk + other / 4;
    }

    public static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public static string MdEscape(string s) => s.Replace("[", "［").Replace("]", "］").Replace("(", "（").Replace(")", "）");

    public static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));
}
