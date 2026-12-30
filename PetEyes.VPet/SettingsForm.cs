using System.Drawing;
using System.Windows.Forms;

namespace PetEyes.VPet;

/// <summary>MOD 设置窗口（VPet → MOD 管理器 → PetEyes → 设置）。</summary>
internal sealed class SettingsForm : Form
{
    private readonly ModConfig _cfg;
    private readonly Action<string> _saveKey;
    private readonly Action? _openEmotes;

    private readonly TextBox _apiUrl = new() { Width = 330 };
    private readonly TextBox _model = new() { Width = 200 };
    private readonly TextBox _key = new() { Width = 330, UseSystemPasswordChar = true };
    private readonly TextBox _persona = new() { Multiline = true, Height = 90, Width = 330, ScrollBars = ScrollBars.Vertical };
    private readonly CheckBox _proactive = new() { Text = "主动说话", AutoSize = true };
    private readonly NumericUpDown _gap = new() { Minimum = 1, Maximum = 240, Width = 70 };
    private readonly NumericUpDown _limit = new() { Minimum = 0, Maximum = 100, Width = 70 };
    private readonly TextBox _quietStart = new() { Width = 60, Text = "23:30" };
    private readonly TextBox _quietEnd = new() { Width = 60, Text = "08:00" };
    private readonly CheckBox _screen = new() { Text = "允许截屏", AutoSize = true };
    private readonly NumericUpDown _maxEdge = new() { Minimum = 640, Maximum = 3840, Increment = 160, Width = 80 };
    private readonly CheckBox _action = new() { Text = "自己找活干", AutoSize = true };
    private readonly NumericUpDown _actionMin = new() { Minimum = 5, Maximum = 240, Width = 70 };
    private readonly NumericUpDown _actionMax = new() { Minimum = 5, Maximum = 480, Width = 70 };
    private readonly NumericUpDown _budget = new() { Minimum = 0, Maximum = 20, DecimalPlaces = 2, Increment = 0.05m, Width = 80 };
    private readonly ComboBox _webMode = new() { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _searchUrl = new() { Width = 330 };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.DimGray };

    public SettingsForm(ModConfig cfg, Action<string> saveKey, Action? openEmotes = null)
    {
        _cfg = cfg;
        _saveKey = saveKey;
        _openEmotes = openEmotes;

        Text = "PetEyes 设置";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9f);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            Padding = new Padding(14),
            AutoSize = true
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void Row(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 8, 6, 4) });
            grid.Controls.Add(c);
        }

        Row("API 地址", _apiUrl);
        Row("模型", _model);
        Row("API Key", _key);
        Row("性格提示词", _persona);

        var proactiveRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        proactiveRow.Controls.Add(_proactive);
        proactiveRow.Controls.Add(new Label { Text = "  间隔(分钟)", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        proactiveRow.Controls.Add(_gap);
        proactiveRow.Controls.Add(new Label { Text = "每天上限", AutoSize = true, Margin = new Padding(12, 6, 4, 0) });
        proactiveRow.Controls.Add(_limit);
        Row("主动说话", proactiveRow);

        var quietRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        quietRow.Controls.Add(_quietStart);
        quietRow.Controls.Add(new Label { Text = "   到   ", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
        quietRow.Controls.Add(_quietEnd);
        quietRow.Controls.Add(new Label { Text = "  不打扰", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
        Row("安静时段", quietRow);

        var screenRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        screenRow.Controls.Add(_screen);
        screenRow.Controls.Add(new Label { Text = "  截图长边", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        screenRow.Controls.Add(_maxEdge);
        Row("看屏幕", screenRow);

        var actionRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        actionRow.Controls.Add(_action);
        actionRow.Controls.Add(new Label { Text = "  间隔", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        actionRow.Controls.Add(_actionMin);
        actionRow.Controls.Add(new Label { Text = "～", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
        actionRow.Controls.Add(_actionMax);
        actionRow.Controls.Add(new Label { Text = "分钟", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
        Row("自主行为", actionRow);

        Row("每日预算(元)", _budget);

        _webMode.Items.AddRange(new object[] { "自动（它自己判断）", "总是联网", "不联网" });
        Row("联网方式", _webMode);
        Row("搜索接口", _searchUrl);

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        var save = new Button { Text = "保存", Width = 88 };
        var test = new Button { Text = "测试连接", Width = 88 };
        var adjust = new Button { Text = "调节面板…", Width = 100 };
        var ask = new Button { Text = "联网问答…", Width = 100 };
        var emote = new Button { Text = "表情包…", Width = 100, Enabled = _openEmotes is not null };
        var close = new Button { Text = "关闭", Width = 88 };
        save.Click += (_, _) => Save();
        test.Click += async (_, _) => await TestAsync();
        adjust.Click += (_, _) => { Save(); using var f = new AdjustForm(_cfg, 0, null); f.ShowDialog(); };
        ask.Click += (_, _) => { Save(); using var f = new AskForm(_cfg, new Budget(_cfg.DataDir), null); f.ShowDialog(); };
        emote.Click += (_, _) => { Save(); _openEmotes?.Invoke(); };
        close.Click += (_, _) => Close();
        buttons.Controls.AddRange(new Control[] { save, adjust, ask, emote, test, close });

        var bottom = new Panel { Dock = DockStyle.Fill, AutoSize = true };
        var stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        stack.Controls.Add(buttons);
        stack.Controls.Add(_status);
        bottom.Controls.Add(stack);

        grid.Controls.Add(new Label { Text = "", AutoSize = true });
        grid.Controls.Add(bottom);

        Controls.Add(grid);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        LoadFromConfig();
    }

    private void LoadFromConfig()
    {
        _apiUrl.Text = _cfg.ApiUrl;
        _model.Text = _cfg.Model;
        _persona.Text = _cfg.Persona;
        _proactive.Checked = _cfg.ProactiveEnabled;
        _gap.Value = Math.Clamp(_cfg.MinGapMinutes, 1, 240);
        _limit.Value = Math.Clamp(_cfg.DailyLimit, 0, 100);
        _quietStart.Text = _cfg.QuietStart;
        _quietEnd.Text = _cfg.QuietEnd;
        _screen.Checked = _cfg.ScreenEnabled;
        _maxEdge.Value = Math.Clamp(_cfg.MaxEdge, 640, 3840);
        _action.Checked = _cfg.AutoActionEnabled;
        _actionMin.Value = Math.Clamp(_cfg.ActionMinMinutes, 5, 240);
        _actionMax.Value = Math.Clamp(_cfg.ActionMaxMinutes, 5, 480);
        _budget.Value = (decimal)Math.Clamp(_cfg.DailyBudgetYuan, 0, 20);
        _webMode.SelectedIndex = _cfg.WebSearchMode switch { "always" => 1, "never" => 2, _ => 0 };
        _searchUrl.Text = _cfg.SearchApiUrl;
        _key.Text = string.IsNullOrWhiteSpace(_cfg.KeyProtected) ? "" : "（已保存，留空表示不修改）";
        _key.ForeColor = string.IsNullOrWhiteSpace(_cfg.KeyProtected) ? Color.Black : Color.Gray;
        _status.Text = string.IsNullOrWhiteSpace(_cfg.KeyProtected)
            ? "还没填 API Key。填一次即可。"
            : "Key 已加密保存在本机。";
    }

    private void Save()
    {
        _cfg.ApiUrl = _apiUrl.Text.Trim();
        _cfg.Model = _model.Text.Trim();
        _cfg.Persona = _persona.Text.Trim();
        _cfg.ProactiveEnabled = _proactive.Checked;
        _cfg.MinGapMinutes = (int)_gap.Value;
        _cfg.DailyLimit = (int)_limit.Value;
        _cfg.QuietStart = _quietStart.Text.Trim();
        _cfg.QuietEnd = _quietEnd.Text.Trim();
        _cfg.ScreenEnabled = _screen.Checked;
        _cfg.MaxEdge = (int)_maxEdge.Value;
        _cfg.AutoActionEnabled = _action.Checked;
        _cfg.ActionMinMinutes = (int)_actionMin.Value;
        _cfg.ActionMaxMinutes = (int)_actionMax.Value;
        _cfg.DailyBudgetYuan = (double)_budget.Value;
        _cfg.WebSearchMode = _webMode.SelectedIndex switch { 1 => "always", 2 => "never", _ => "auto" };
        _cfg.SearchApiUrl = _searchUrl.Text.Trim();

        var typed = _key.Text.Trim();
        if (typed.Length > 0 && !typed.StartsWith("（", StringComparison.Ordinal))
        {
            _saveKey(typed);
            _key.Text = "（已保存，留空表示不修改）";
            _key.ForeColor = Color.Gray;
        }

        _cfg.Save();
        _status.Text = "已保存。";
    }

    private async Task TestAsync()
    {
        _status.Text = "正在测试…";
        var key = string.IsNullOrWhiteSpace(_cfg.KeyProtected) ? _key.Text.Trim() : _cfg.ResolveKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            _status.Text = "先填 API Key。";
            return;
        }
        var reply = await Llm.AskAsync(_cfg, key, "你是一个测试助手，只回复四个字：连接成功", "测试", null);
        _status.Text = reply is null ? "连接失败，看 plugin.log" : $"连接成功：{reply.Text}";
    }
}
