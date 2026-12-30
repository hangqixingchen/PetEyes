using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PetEyes.VPet;

/// <summary>MOD 设置（存 %LOCALAPPDATA%\DeepSeekWhale\eyes\plugin.json）。</summary>
internal sealed class ModConfig
{
    public string ApiUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-flash";
    /// <summary>DPAPI 加密后的 Key（base64）。</summary>
    public string KeyProtected { get; set; } = "";
    public string Persona { get; set; } = "";

    public bool ProactiveEnabled { get; set; } = true;
    public int MinGapMinutes { get; set; } = 10;
    public int DailyLimit { get; set; } = 12;
    public string QuietStart { get; set; } = "23:30";
    public string QuietEnd { get; set; } = "08:00";

    public bool ScreenEnabled { get; set; } = true;
    public int MaxEdge { get; set; } = 1600;
    public int JpegQuality { get; set; } = 78;

    public bool AutoActionEnabled { get; set; } = true;
    public int ActionMinMinutes { get; set; } = 18;
    public int ActionMaxMinutes { get; set; } = 45;

    public double DailyBudgetYuan { get; set; } = 0.35;
    /// <summary>把代理跑在游戏进程里（不再需要单独的托盘程序）。</summary>
    public bool ProxyEnabled { get; set; } = true;
    public int ProxyPort { get; set; } = 19001;
    /// <summary>auto = 让模型自己决定；always = 每次都用 Search API；never = 不联网。</summary>
    public string WebSearchMode { get; set; } = "auto";
    public string SearchApiUrl { get; set; } = "https://api.deepseek.com/v1/tools/search";
    public int MaxTokens { get; set; } = 120;

    /// <summary>表情包：由 PetEyes 接管发送节奏，间隔（分钟，可小数）。</summary>
    public bool EmoteTakeover { get; set; } = true;
    public double EmoteMinMinutes { get; set; } = 1;
    public double EmoteMaxMinutes { get; set; } = 2;

    [JsonIgnore]
    public string DataDir { get; set; } = "";

    [JsonIgnore]
    public string ConfigPath => Path.Combine(DataDir, "plugin.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static ModConfig Load(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        var path = Path.Combine(dataDir, "plugin.json");
        ModConfig cfg;
        try
        {
            cfg = File.Exists(path)
                ? JsonSerializer.Deserialize<ModConfig>(File.ReadAllText(path, Encoding.UTF8)) ?? new ModConfig()
                : new ModConfig();
        }
        catch { cfg = new ModConfig(); }

        cfg.DataDir = dataDir;
        cfg.InheritFromChatMod();
        cfg.PreferDirectUpstream();
        return cfg;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
        }
        catch (Exception ex) { PluginLog.Write("保存设置失败：" + ex.Message); }
    }

    /// <summary>没填 Key 时，从已装的 DeepSeek 模组配置里继承地址/模型/Key/人设，做到零配置。</summary>
    private void InheritFromChatMod()
    {
        if (!string.IsNullOrWhiteSpace(KeyProtected)) return;
        try
        {
            var chat = Path.Combine(Path.GetDirectoryName(DataDir)!, "chat.json");
            if (!File.Exists(chat)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(chat, Encoding.UTF8));
            var root = doc.RootElement;

            if (root.TryGetProperty("EncryptedKey", out var ek) && ek.GetString() is { Length: > 8 } enc)
            {
                // chat.json 里就是 DPAPI(CurrentUser) 的 base64，可以直接复用
                KeyProtected = enc;
            }
            if (root.TryGetProperty("Model", out var m) && m.GetString() is { Length: > 0 } model)
                Model = model;
            if (root.TryGetProperty("ApiUrl", out var u) && u.GetString() is { Length: > 0 } url)
                ApiUrl = url.TrimEnd('/');
            if (root.TryGetProperty("Persona", out var p) && p.GetString() is { Length: > 0 } persona)
                Persona = persona;
            PluginLog.Write("已从 DeepSeek 模组配置继承 API 设置（无需重复填写）");
        }
        catch (Exception ex) { PluginLog.Write("继承模组配置失败：" + ex.Message); }
    }

    private static bool IsLoopback(string url) =>
        url.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// API 地址若指向本机代理（从聊天模组继承来的 127.0.0.1:19001），
    /// 插件自己带一张截图、代理又加一张，等于同一张图算两次钱。
    /// 改为直连代理配置里的上游地址。
    /// </summary>
    private void PreferDirectUpstream()
    {
        if (!IsLoopback(ApiUrl)) return;
        try
        {
            var proxyCfg = Path.Combine(DataDir, "config.json");
            if (!File.Exists(proxyCfg)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(proxyCfg, Encoding.UTF8));
            if (doc.RootElement.TryGetProperty("UpstreamBaseUrl", out var u)
                && u.GetString() is { Length: > 0 } up && !IsLoopback(up))
            {
                ApiUrl = up.TrimEnd('/');
                PluginLog.Write("API 地址指向本地代理，已改为直连上游：" + ApiUrl);
            }
        }
        catch { }
    }

    public string ResolveKey()
    {
        if (string.IsNullOrWhiteSpace(KeyProtected)) return "";
        try { return Dpapi.Unprotect(Convert.FromBase64String(KeyProtected)); }
        catch (Exception ex) { PluginLog.Write("Key 解密失败：" + ex.Message); return ""; }
    }

    public void SetKey(string plain)
    {
        KeyProtected = string.IsNullOrWhiteSpace(plain)
            ? ""
            : Convert.ToBase64String(Dpapi.Protect(Encoding.UTF8.GetBytes(plain.Trim())));
    }
}
