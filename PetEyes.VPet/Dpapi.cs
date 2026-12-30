using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PetEyes.VPet;

/// <summary>DPAPI（CurrentUser），只用于保存 API Key。</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string? descr, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, ref Blob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr descr, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, ref Blob output);

    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);

    private const int UiForbidden = 0x1;

    public static byte[] Protect(byte[] plain)
    {
        var input = new Blob { cbData = plain.Length, pbData = Marshal.AllocHGlobal(plain.Length) };
        try
        {
            Marshal.Copy(plain, 0, input.pbData, plain.Length);
            var output = default(Blob);
            if (!CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref output))
                throw new InvalidOperationException("CryptProtectData 失败");
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally { LocalFree(output.pbData); }
        }
        finally { Marshal.FreeHGlobal(input.pbData); }
    }

    public static string Unprotect(byte[] encrypted)
    {
        var input = new Blob { cbData = encrypted.Length, pbData = Marshal.AllocHGlobal(encrypted.Length) };
        try
        {
            Marshal.Copy(encrypted, 0, input.pbData, encrypted.Length);
            var output = default(Blob);
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref output))
                throw new InvalidOperationException("CryptUnprotectData 失败");
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return Encoding.UTF8.GetString(result);
            }
            finally { LocalFree(output.pbData); }
        }
        finally { Marshal.FreeHGlobal(input.pbData); }
    }
}

internal static class PluginLog
{
    private static string _path = "";

    public static void Init(string dataDir)
    {
        _path = Path.Combine(dataDir, "plugin.log");
    }

    public static void Write(string message)
    {
        try
        {
            if (_path.Length == 0) return;
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [plugin] {message}{Environment.NewLine}";
            File.AppendAllText(_path, line, Encoding.UTF8);
        }
        catch { }
    }
}
