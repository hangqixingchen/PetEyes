using System.Text.Json;
using System.Text.Json.Serialization;

namespace PetEyes;

public sealed class PricesCfg
{
    public double InHitIdle { get; set; } = 0.02;
    public double InHitPeak { get; set; } = 0.04;
    public double InMissIdle { get; set; } = 1.00;
    public double InMissPeak { get; set; } = 2.00;
    public double OutIdle { get; set; } = 4.00;
    public double OutPeak { get; set; } = 8.00;
}

public sealed class BudgetCfg
{
    /// <summary>月预算 10 元 → 日上限 0.35 元。</summary>
    public double DailyYuan { get; set; } = 0.35;
    public double HourlyYuan { get; set; } = 0.08;
    /// <summary>0.70 之后关搜索；0.85 之后关截图；1.00 之后只留纯文本。</summary>
    public double SearchCutAt { get; set; } = 0.70;
    public double ImageCutAt { get; set; } = 0.85;
    public double PlainCutAt { get; set; } = 1.00;
}

public sealed class ScreenCfg
{
    public bool Enabled { get; set; } = true;
    /// <summary>auto = 按意图判定；always = 每条消息都带（贵）；never = 从不带。</summary>
    public string Mode { get; set; } = "auto";
    /// <summary>主动问候时的截图长边（省 token）。</summary>
    public int MaxEdge { get; set; } = 1280;
    /// <summary>主人主动提问时的截图长边（要看清字）。</summary>
    public int UserMaxEdge { get; set; } = 1920;
    public int JpegQuality { get; set; } = 78;
    public string[] BlacklistProcesses { get; set; } =
    {
        "1Password", "Bitwarden", "KeePass", "LastPass", "Keeper", "Dashlane",
        "KeePassXC", "mstsc", "CredentialUIBroker", "LogonUI"
    };
    public string[] BlacklistTitleKeywords { get; set; } =
    {
        "InPrivate", "Incognito", "隐身", "无痕", "密码", "Password", "银行", "Bank"
    };
}

public sealed class ProactiveCfg
{
    public bool Enabled { get; set; } = true;
    /// <summary>插件加载不了时，用托盘气泡把这句话播报出来。</summary>
    public bool SpeakViaTray { get; set; } = true;
    /// <summary>最短两条主动发言的间隔（分钟）。</summary>
    public int MinGapMinutes { get; set; } = 20;
    /// <summary>每天最多主动说几句。</summary>
    public int DailyLimit { get; set; } = 12;
    /// <summary>安静时段（含），跨零点写成 23:30 / 08:00。</summary>
    public string QuietStart { get; set; } = "23:30";
    public string QuietEnd { get; set; } = "08:00";
    /// <summary>主动截图的长边（越小越省）。</summary>
    public int MaxEdge { get; set; } = 1280;
    public int MaxTokens { get; set; } = 80;
}

public sealed class MemoryCfg
{
    public bool Enabled { get; set; } = true;
    /// <summary>超过这么多条消息就压缩。</summary>
    public int MaxMessages { get; set; } = 40;
    /// <summary>压缩后保留最近多少条原文。</summary>
    public int KeepMessages { get; set; } = 16;
    /// <summary>对话文件超过这么多字节也触发压缩。</summary>
    public int MaxBytes { get; set; } = 60_000;
}

public sealed class CleanupCfg
{
    /// <summary>数据目录里的截图多久后删除（分钟）。0 = 启动/维护时立刻清。</summary>
    public int ImageMaxAgeMinutes { get; set; } = 1;
}

public sealed class SearchCfg
{
    public bool Enabled { get; set; } = true;
    public int DailyLimit { get; set; } = 5;
    public int ResultCount { get; set; } = 5;
    /// <summary>Search API 单价：5 元 / 1000 次成功请求。</summary>
    public double UnitCost { get; set; } = 0.005;
    /// <summary>true 时改用服务端 web_search 工具（会与客户端动作工具冲突，默认关）。</summary>
    public bool UseServerTool { get; set; } = false;
    /// <summary>搜索后把来源链接追加到回答末尾。</summary>
    public bool AppendCitations { get; set; } = true;
}

public sealed class Config
{
    public string UpstreamBaseUrl { get; set; } = "https://api.deepseek.com";
    public string UpstreamChatPath { get; set; } = "/chat/completions";
    public string UpstreamModelsPath { get; set; } = "/models";
    public string SearchApiPath { get; set; } = "/v1/tools/search";
    public int Port { get; set; } = 19001;
    public string DataDir { get; set; } = "";
    public string ModChatJson { get; set; } = "";
    /// <summary>DPAPI(CurrentUser) 保护的 API Key（base64）。</summary>
    public string ApiKeyProtected { get; set; } = "";
    public bool ThinkingEnabled { get; set; } = false;
    public int MaxTokens { get; set; } = 400;
    public int HistoryTurns { get; set; } = 10;
    public bool InjectEnvironment { get; set; } = true;
    /// <summary>算作"自己"的进程：这些窗口永远不会被截图，前台是它们时退回上一个普通窗口。</summary>
    public string[] SelfProcesses { get; set; } =
    {
        "VPet-Simulator.Windows", "VPet-Simulator", "VPet.Solution", "PetEyesProxy"
    };
    public bool SkipSelfWindows { get; set; } = true;
    public ScreenCfg Screen { get; set; } = new();
    public SearchCfg Search { get; set; } = new();
    public ProactiveCfg Proactive { get; set; } = new();
    public MemoryCfg Memory { get; set; } = new();
    public CleanupCfg Cleanup { get; set; } = new();
    public BudgetCfg Budget { get; set; } = new();
    public PricesCfg Prices { get; set; } = new();

    [JsonIgnore]
    public string PortSuffix => Port == 19001 ? "" : "";

    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeepSeekWhale", "eyes");

    public static string DefaultModChatJson =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeepSeekWhale", "chat.json");

    public static string ConfigPath(string? dataDir = null) =>
        Path.Combine(dataDir ?? DefaultDataDir, "config.json");

    public static Config Load(string? dataDir, int? portOverride)
    {
        var dir = dataDir ?? DefaultDataDir;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        Config cfg;
        if (File.Exists(path))
        {
            var json = File.ReadAllText(path);
            cfg = JsonSerializer.Deserialize<Config>(json) ?? new Config();
        }
        else
        {
            cfg = new Config();
        }
        if (string.IsNullOrWhiteSpace(cfg.DataDir)) cfg.DataDir = dir;
        if (string.IsNullOrWhiteSpace(cfg.ModChatJson)) cfg.ModChatJson = DefaultModChatJson;
        if (portOverride is int p && p > 0) cfg.Port = p;
        return cfg;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(DataDir, "config.json"), json);
    }

    /// <summary>优先用配置里的 Key；没有就从模组 chat.json 里解一份出来并持久化。</summary>
    public string ResolveApiKey()
    {
        if (!string.IsNullOrWhiteSpace(ApiKeyProtected))
        {
            try { return Dpapi.UnprotectBase64(ApiKeyProtected).Trim(); }
            catch (Exception ex) { Log.Warn("配置里的 Key 解不开：" + ex.Message); }
        }
        if (File.Exists(ModChatJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ModChatJson));
                if (doc.RootElement.TryGetProperty("EncryptedKey", out var ek))
                {
                    var key = Dpapi.UnprotectBase64(ek.GetString() ?? "").Trim();
                    if (key.Length > 8)
                    {
                        ApiKeyProtected = Dpapi.ProtectBase64(key);
                        Save();
                        Log.Info("已从模组配置复制 API Key 到代理配置（DPAPI 加密）。");
                        return key;
                    }
                }
            }
            catch (Exception ex) { Log.Warn("读取模组 Key 失败：" + ex.Message); }
        }
        return "";
    }
}
