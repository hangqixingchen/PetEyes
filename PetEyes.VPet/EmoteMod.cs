using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Threading;

namespace PetEyes.VPet;

/// <summary>
/// 对「萝莉斯学会发送表情包」(工坊 3027023665) 的桥接：
/// mod 把图片放在根目录的四个文件夹里，定时器写死 1~2 分钟。
/// 我们不改它的 DLL，只通过反射停掉它自己的定时器、由 PetEyes 按可调间隔调用它的显示方法。
/// </summary>
internal static class EmoteMod
{
    public const string TypeName = "VPet.Plugin.Imgae.ImageMgr";
    public const string AssemblyName = "VPet.Plugin.Imgae";

    /// <summary>四个心情文件夹（与 mod 的 LoadImgae 对应）及显示名。</summary>
    public static readonly (string Folder, string Label)[] Moods =
    {
        ("HappyImage", "开心"),
        ("NomalImage", "普通"),
        ("PoorConditionImage", "低落"),
        ("IllImage", "生病"),
    };

    private static readonly string[] Supported = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff" };

    public static bool IsSupported(string path) =>
        Supported.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>从 VPet 的插件列表里找到表情包 mod 的实例（按类型全名匹配，不引用它的程序集）。</summary>
    public static object? Find(VPet_Simulator.Windows.Interface.IMainWindow mw)
    {
        try
        {
            return mw.Plugins?.FirstOrDefault(p => p.GetType().FullName == TypeName);
        }
        catch { return null; }
    }

    /// <summary>mod 根目录（plugin 的上一级）。</summary>
    public static string? Root(object mgr)
    {
        try
        {
            var loc = mgr.GetType().Assembly.Location;
            if (string.IsNullOrEmpty(loc) || !File.Exists(loc)) return null;
            var pluginDir = Path.GetDirectoryName(loc);
            if (pluginDir is null) return null;
            var root = Directory.GetParent(pluginDir)?.FullName;
            return root is not null && Directory.Exists(root) ? root : null;
        }
        catch { return null; }
    }

    private static DispatcherTimer? Timer(object mgr)
    {
        try
        {
            return mgr.GetType()
                .GetField("timer", BindingFlags.Instance | BindingFlags.NonPublic)?
                .GetValue(mgr) as DispatcherTimer;
        }
        catch { return null; }
    }

    public static bool StopTimer(object mgr)
    {
        try
        {
            var t = Timer(mgr);
            if (t is null) return false;
            t.Stop();
            return true;
        }
        catch { return false; }
    }

    public static bool StartTimer(object mgr)
    {
        try
        {
            var t = Timer(mgr);
            if (t is null) return false;
            t.Start();
            return true;
        }
        catch { return false; }
    }

    public static bool IsTimerRunning(object mgr)
    {
        try { return Timer(mgr)?.IsEnabled ?? false; }
        catch { return false; }
    }

    /// <summary>重新读取四个文件夹里的图片（mod 自带的 LoadImgae，公开方法）。</summary>
    public static bool Reload(object mgr)
    {
        try
        {
            var m = mgr.GetType().GetMethod("LoadImgae", BindingFlags.Instance | BindingFlags.Public);
            if (m is null) return false;
            m.Invoke(mgr, null);
            return true;
        }
        catch (Exception ex)
        {
            PluginLog.Write("重载表情包失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>立刻按当前心情发一张（mod 自带的 ShowRandomImageImmediately）。</summary>
    public static bool ShowNow(object mgr)
    {
        try
        {
            var m = mgr.GetType().GetMethod("ShowRandomImageImmediately", BindingFlags.Instance | BindingFlags.Public);
            if (m is null) return false;
            m.Invoke(mgr, null);
            return true;
        }
        catch (Exception ex)
        {
            PluginLog.Write("立即发表情失败：" + ex.Message);
            return false;
        }
    }

    public static void OpenFolder(string folder)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); }
        catch { }
    }
}
