using System.Drawing;
using System.Windows.Forms;

namespace PetEyes.VPet;

/// <summary>
/// 调节面板：热键 Ctrl+Alt+E 或 MOD 设置里的按钮打开。
/// 改完立刻生效（不需要重启游戏），并写回 plugin.json。
/// </summary>
internal sealed class AdjustForm : Form
{
    private readonly ModConfig _cfg;
    private readonly Action? _onSaved;

    private readonly CheckBox _speakOn = new() { Text = "主动说话", AutoSize = true };
    private readonly NumericUpDown _speakGap = new() { Minimum = 1, Maximum = 240, Width = 80 };
    private readonly Label _speakHint = new() { AutoSize = true, ForeColor = Color.DimGray };

    private readonly CheckBox _workOn = new() { Text = "自己找活干", AutoSize = true };
    private readonly NumericUpDown _workMin = new() { Minimum = 5, Maximum = 240, Width = 70 };
    private readonly NumericUpDown _workMax = new() { Minimum = 5, Maximum = 480, Width = 70 };
    private readonly Label _workHint = new() { AutoSize = true, ForeColor = Color.DimGray };

    private readonly double _strength;

    public AdjustForm(ModConfig cfg, double strength, Action? onSaved)
    {
        _cfg = cfg;
        _strength = strength;
        _onSaved = onSaved;

        Text = "PetEyes 调节";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        Padding = new Padding(16);

        var root = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 1,
            Dock = DockStyle.Fill
        };

        // —— 主动说话 ——
        var speakGroup = new GroupBox { Text = "主动说话", AutoSize = true, Padding = new Padding(10) };
        var sg = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        sg.Controls.Add(_speakOn);
        sg.SetColumnSpan(_speakOn, 2);
        sg.Controls.Add(new Label { Text = "最短间隔（分钟）", AutoSize = true, Margin = new Padding(0, 8, 8, 0) });
        sg.Controls.Add(_speakGap);
        sg.Controls.Add(_speakHint);
        sg.SetColumnSpan(_speakHint, 2);
        speakGroup.Controls.Add(sg);

        // —— 自主行为 ——
        var workGroup = new GroupBox { Text = "自己找活干", AutoSize = true, Padding = new Padding(10) };
        var wg = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        wg.Controls.Add(_workOn);
        wg.SetColumnSpan(_workOn, 2);
        var intervalRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        intervalRow.Controls.Add(_workMin);
        intervalRow.Controls.Add(new Label { Text = "～", AutoSize = true, Margin = new Padding(2, 6, 2, 0) });
        intervalRow.Controls.Add(_workMax);
        intervalRow.Controls.Add(new Label { Text = "分钟一次", AutoSize = true, Margin = new Padding(2, 6, 0, 0) });
        wg.Controls.Add(new Label { Text = "间隔", AutoSize = true, Margin = new Padding(0, 8, 8, 0) });
        wg.Controls.Add(intervalRow);
        wg.Controls.Add(_workHint);
        wg.SetColumnSpan(_workHint, 2);
        workGroup.Controls.Add(wg);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var save = new Button { Text = "保存并生效", Width = 110 };
        var close = new Button { Text = "关闭", Width = 80 };
        save.Click += (_, _) => Save();
        close.Click += (_, _) => Close();
        buttons.Controls.AddRange(new Control[] { save, close });

        root.Controls.Add(speakGroup);
        root.Controls.Add(workGroup);
        root.Controls.Add(buttons);
        Controls.Add(root);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        LoadFromConfig();
    }

    private void LoadFromConfig()
    {
        _speakOn.Checked = _cfg.ProactiveEnabled;
        _speakGap.Value = Math.Clamp(_cfg.MinGapMinutes, 1, 240);
        _workOn.Checked = _cfg.AutoActionEnabled;
        _workMin.Value = Math.Clamp(_cfg.ActionMinMinutes, 5, 240);
        _workMax.Value = Math.Clamp(_cfg.ActionMaxMinutes, 5, 480);
        if (_workMax.Value < _workMin.Value) _workMax.Value = _workMin.Value;

        _speakHint.Text = $"每日上限 {_cfg.DailyLimit} 句，安静时段 {_cfg.QuietStart}–{_cfg.QuietEnd}";
        _workHint.Text = $"体力低于 25 时不动手；当前体力 {_strength:0}";
    }

    private void Save()
    {
        if (_workMax.Value < _workMin.Value) _workMax.Value = _workMin.Value;

        _cfg.ProactiveEnabled = _speakOn.Checked;
        _cfg.MinGapMinutes = (int)_speakGap.Value;
        _cfg.AutoActionEnabled = _workOn.Checked;
        _cfg.ActionMinMinutes = (int)_workMin.Value;
        _cfg.ActionMaxMinutes = (int)_workMax.Value;
        _cfg.Save();

        _onSaved?.Invoke();
        _speakHint.Text = $"已保存。每日上限 {_cfg.DailyLimit} 句，安静时段 {_cfg.QuietStart}–{_cfg.QuietEnd}";
    }
}
