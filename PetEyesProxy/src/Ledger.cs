using System.Text.Json;

namespace PetEyes;

public sealed class SpendSnapshot
{
    public double SpentToday { get; init; }
    public int Requests { get; init; }
    public int Searches { get; init; }
    public double SpentThisHour { get; init; }
    public int TokensIn { get; init; }
    public int TokensOut { get; init; }
}

/// <summary>按 usage 计费并落盘。所有金额单位：元。</summary>
public sealed class Ledger
{
    private readonly object _gate = new();
    private readonly string _path;
    private string _date = Util.TodayCn();
    private string _hour = Util.NowCn().ToString("yyyy-MM-dd HH");
    private double _spent;
    private double _spentHour;
    private int _requests;
    private int _searches;
    private int _in;
    private int _out;

    public event Action<string>? Notice;

    public Ledger(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _path = Path.Combine(dataDir, "ledger.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            var r = doc.RootElement;
            _date = r.TryGetProperty("date", out var d) ? d.GetString() ?? _date : _date;
            _hour = r.TryGetProperty("hour", out var h) ? h.GetString() ?? _hour : _hour;
            _spent = r.TryGetProperty("spent", out var s) ? s.GetDouble() : 0;
            _spentHour = r.TryGetProperty("spentHour", out var sh) ? sh.GetDouble() : 0;
            _requests = r.TryGetProperty("requests", out var q) ? q.GetInt32() : 0;
            _searches = r.TryGetProperty("searches", out var se) ? se.GetInt32() : 0;
            _in = r.TryGetProperty("tokensIn", out var ti) ? ti.GetInt32() : 0;
            _out = r.TryGetProperty("tokensOut", out var to) ? to.GetInt32() : 0;
        }
        catch (Exception ex) { Log.Warn("读取账本失败：" + ex.Message); }
        Roll();
    }

    private void Roll()
    {
        var today = Util.TodayCn();
        if (_date != today)
        {
            _date = today;
            _spent = 0;
            _requests = 0;
            _searches = 0;
            _in = 0;
            _out = 0;
        }
        var hour = Util.NowCn().ToString("yyyy-MM-dd HH");
        if (_hour != hour)
        {
            _hour = hour;
            _spentHour = 0;
        }
    }

    private void Persist()
    {
        try
        {
            var json = JsonSerializer.Serialize(new
            {
                date = _date,
                hour = _hour,
                spent = Math.Round(_spent, 6),
                spentHour = Math.Round(_spentHour, 6),
                requests = _requests,
                searches = _searches,
                tokensIn = _in,
                tokensOut = _out
            }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_path, json);
        }
        catch (Exception ex) { Log.Warn("写账本失败：" + ex.Message); }
    }

    public SpendSnapshot Snapshot()
    {
        lock (_gate)
        {
            Roll();
            return new SpendSnapshot
            {
                SpentToday = _spent,
                Requests = _requests,
                Searches = _searches,
                SpentThisHour = _spentHour,
                TokensIn = _in,
                TokensOut = _out
            };
        }
    }

    public int SearchesToday
    {
        get { lock (_gate) { Roll(); return _searches; } }
    }

    public double Ratio(double dailyBudget) =>
        dailyBudget <= 0 ? 1 : Snapshot().SpentToday / dailyBudget;

    public void Record(int tokensIn, int tokensOut, int cacheHitTokens, double cost, bool searched)
    {
        if (cost < 0) cost = 0;
        lock (_gate)
        {
            Roll();
            var before = _spent;
            _spent += cost;
            _spentHour += cost;
            _requests++;
            _in += tokensIn;
            _out += tokensOut;
            if (searched) _searches++;
            Persist();

            var daily = Program.CurrentConfig?.Budget.DailyYuan ?? 0.35;
            var hourly = Program.CurrentConfig?.Budget.HourlyYuan ?? 0.08;
            if (before < daily * 0.7 && _spent >= daily * 0.7)
                Notice?.Invoke($"今日已花 ¥{_spent:0.000}，超过预算 70%，联网搜索自动关闭");
            if (_spent >= daily)
                Notice?.Invoke($"今日已花 ¥{_spent:0.000}，达到预算上限，已降级为纯文本对话");
            if (_spentHour >= hourly)
                Notice?.Invoke($"本小时已花 ¥{_spentHour:0.000}，达到小时上限");
        }
    }
}
