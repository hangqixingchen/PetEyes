using System.Drawing;
using System.Windows.Forms;

namespace PetEyes.VPet;

/// <summary>
/// 联网问答。默认「自动」：把搜索工具交给模型，它自己决定要不要查。
/// 快捷键 Ctrl+Alt+W（被占用会自动换 Q / A / Ctrl+Shift+Q）。
/// </summary>
internal sealed class AskForm : Form
{
    private readonly ModConfig _cfg;
    private readonly Budget _budget;
    private readonly Action<string>? _say;

    private readonly TextBox _question = new() { Width = 380, Font = new Font("Microsoft YaHei UI", 10f) };
    private readonly ComboBox _mode = new()
    {
        Width = 150,
        DropDownStyle = ComboBoxStyle.DropDownList
    };
    private readonly Button _send = new() { Text = "发送", Width = 80 };
    private readonly TextBox _answer = new()
    {
        Multiline = true,
        ReadOnly = true,
        Width = 380,
        Height = 170,
        ScrollBars = ScrollBars.Vertical,
        BackColor = Color.White
    };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(380, 0) };

    public AskForm(ModConfig cfg, Budget budget, Action<string>? say)
    {
        _cfg = cfg;
        _budget = budget;
        _say = say;

        Text = "问问它";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        Padding = new Padding(14);
        AcceptButton = _send;

        _mode.Items.AddRange(new object[] { "自动（它自己判断）", "总是联网", "不联网" });
        _mode.SelectedIndex = _cfg.WebSearchMode switch { "always" => 1, "never" => 2, _ => 0 };

        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };

        var top = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        top.Controls.Add(_question);
        top.Controls.Add(_send);

        var opts = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        opts.Controls.Add(_mode);
        opts.Controls.Add(new Label { Text = "  回车发送", AutoSize = true, Margin = new Padding(4, 6, 0, 0), ForeColor = Color.Gray });

        _send.Click += async (_, _) => await AskAsync();
        _question.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await AskAsync();
        };

        root.Controls.Add(top);
        root.Controls.Add(opts);
        root.Controls.Add(_answer);
        root.Controls.Add(_status);
        Controls.Add(root);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _status.Text = $"今日已花 ¥{_budget.Spent:0.0000} / 预算 ¥{_cfg.DailyBudgetYuan:0.00}";
    }

    private string Mode => _mode.SelectedIndex switch { 1 => "always", 2 => "never", _ => "auto" };

    private async Task AskAsync()
    {
        var q = _question.Text.Trim();
        if (q.Length == 0) return;

        var key = _cfg.ResolveKey();
        if (string.IsNullOrWhiteSpace(key)) { _status.Text = "还没填 API Key，请到 MOD 设置里填一次。"; return; }

        _send.Enabled = false;
        _status.Text = "思考中…";
        _answer.Text = "";

        var mode = Mode;
        var hits = new List<SearchHit>();
        var baseSystem = Persona() + $"\n今天是 {DateTime.Now:yyyy-MM-dd}。" +
                       "\n你有联网搜索能力：被问到能不能联网时就说能；需要时效信息时会自动去查。";
        string system, user;
        var allowServerSearch = false;

        // 自动模式：先问模型要不要联网（一次极便宜的小调用），再走确定性路径
        var needSearch = mode == "always";
        if (mode == "auto")
        {
            _status.Text = "判断要不要联网…";
            needSearch = await Llm.NeedsSearchAsync(_cfg, key, q);
            _budget.Add(0.00005);
        }

        if (needSearch)
        {
            _status.Text = "正在联网查…";
            hits = await WebSearch.SearchAsync(_cfg.SearchApiUrl, key, q, 5);
            if (hits.Count > 0) _budget.Add(0.005);
            system = baseSystem + "\n\n[任务] 只依据 [检索结果] 回答，简短（1~3 句）；结果不相关就说没查到，不要编。";
            user = (hits.Count > 0 ? WebSearch.Render(q, hits) : "[检索结果] 没查到相关内容。") + "\n\n主人问：" + q;
        }
        else
        {
            system = baseSystem + "\n\n[任务] 回答主人的问题，简短（1~3 句），不确定就说不确定，不要编。";
            user = q;
        }

        PluginLog.Write($"提问：{q}｜模式 {mode}｜{(needSearch ? "联网" : "不联网")}");
        var reply = await Llm.AskAsync(_cfg, key, system, user, null, allowServerSearch);
        _send.Enabled = true;

        if (reply is null) { _status.Text = "调用失败，看 plugin.log。"; return; }
        _budget.Add(reply.Cost);

        var text = reply.Text.Trim();
        var sources = reply.Sources.Count > 0
            ? WebSearch.Sources(reply.Sources.Select(s => new SearchHit { Title = s.Title, Url = s.Url }).ToList())
            : (hits.Count > 0 ? WebSearch.Sources(hits) : "");

        _answer.Text = sources.Length > 0
            ? text + Environment.NewLine + Environment.NewLine + sources
            : text;

        var searched = reply.UsedSearch || hits.Count > 0;
        _status.Text = $"本次 ¥{reply.Cost + (hits.Count > 0 ? 0.005 : 0):0.0000}｜今日 ¥{_budget.Spent:0.0000} / ¥{_cfg.DailyBudgetYuan:0.00}" +
                       $"｜{(searched ? "已联网" : "未联网")}";
        PluginLog.Write($"回答 {text.Length} 字｜联网={searched}｜来源 {reply.Sources.Count + hits.Count} 条｜¥{reply.Cost:0.00000}");

        if (text.Length is > 0 and <= 24) _say?.Invoke(text);
    }

    private string Persona() =>
        string.IsNullOrWhiteSpace(_cfg.Persona) ? "你是主人桌面上的桌宠，说话简短。" : _cfg.Persona;
}
