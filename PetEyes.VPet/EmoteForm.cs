using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace PetEyes.VPet;

/// <summary>
/// 表情包管理：四类图片导入 / 打开文件夹 / 调节发送间隔。
/// 入口：桌宠右键菜单 → 表情包管理…，或 PetEyes 设置里的「表情包…」按钮。
/// </summary>
internal sealed class EmoteForm : Form
{
    private readonly VPet_Simulator.Windows.Interface.IMainWindow _mw;
    private readonly ModConfig _cfg;
    private readonly Action _onChanged;

    private readonly Label _info = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly Dictionary<string, Label> _counts = new();
    private readonly Dictionary<string, Button> _imports = new();
    private readonly Dictionary<string, Button> _opens = new();
    private readonly CheckBox _takeover = new() { Text = "由 PetEyes 接管发送节奏", AutoSize = true };
    private readonly NumericUpDown _min = new()
    {
        Minimum = 0.2m, Maximum = 120m, DecimalPlaces = 1, Increment = 0.5m, Width = 70
    };
    private readonly NumericUpDown _max = new()
    {
        Minimum = 0.2m, Maximum = 120m, DecimalPlaces = 1, Increment = 0.5m, Width = 70
    };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(520, 0) };
    private readonly Button _showNow = new() { Text = "立即发一张", Width = 110 };

    public EmoteForm(VPet_Simulator.Windows.Interface.IMainWindow mw, ModConfig cfg, Action onChanged)
    {
        _mw = mw;
        _cfg = cfg;
        _onChanged = onChanged;

        Text = "表情包管理";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        Padding = new Padding(14);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill
        };

        root.Controls.Add(_info);

        foreach (var (folder, label) in EmoteMod.Moods)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            row.Controls.Add(new Label
            {
                Text = label, AutoSize = true, Width = 54, Margin = new Padding(0, 6, 0, 0)
            });
            var count = new Label { Text = "0 张", AutoSize = true, Width = 64, Margin = new Padding(0, 6, 10, 0), ForeColor = Color.DimGray };
            _counts[folder] = count;

            var import = new Button { Text = "导入图片…", Width = 100 };
            import.Click += (_, _) => Import(folder);
            _imports[folder] = import;

            var open = new Button { Text = "打开文件夹", Width = 100 };
            open.Click += (_, _) =>
            {
                var dir = GetFolder(folder);
                if (dir is not null) { Directory.CreateDirectory(dir); EmoteMod.OpenFolder(dir); }
            };
            _opens[folder] = open;

            row.Controls.Add(count);
            row.Controls.Add(import);
            row.Controls.Add(open);
            root.Controls.Add(row);
        }

        var rateRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        rateRow.Controls.Add(_takeover);
        rateRow.Controls.Add(new Label { Text = "  最短", AutoSize = true, Margin = new Padding(10, 6, 4, 0) });
        rateRow.Controls.Add(_min);
        rateRow.Controls.Add(new Label { Text = "～", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
        rateRow.Controls.Add(_max);
        rateRow.Controls.Add(new Label { Text = "分钟随机", AutoSize = true, Margin = new Padding(6, 6, 0, 0), ForeColor = Color.DimGray });
        root.Controls.Add(rateRow);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        var save = new Button { Text = "保存", Width = 88 };
        var refresh = new Button { Text = "刷新", Width = 88 };
        var close = new Button { Text = "关闭", Width = 88 };
        save.Click += (_, _) => Save();
        refresh.Click += (_, _) => RefreshAll();
        close.Click += (_, _) => Close();
        _showNow.Click += (_, _) =>
        {
            var mgr = EmoteMod.Find(_mw);
            if (mgr is null) { _status.Text = "没找到表情包 mod。"; return; }
            EmoteMod.StopTimer(mgr);
            EmoteMod.ShowNow(mgr);
            _status.Text = "已发一张（6 秒后消失）。";
        };
        buttons.Controls.AddRange(new Control[] { save, refresh, _showNow, close });
        root.Controls.Add(buttons);
        root.Controls.Add(_status);

        root.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(540, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(0, 6, 0, 0),
            Text = "提示：导入后立即重新读取，不用重启；每张固定显示 6 秒。" +
                   "接管后 mod 原来的「开启」会被压回；取消勾选保存即可恢复它原生的 1~2 分钟节奏。"
        });

        Controls.Add(root);

        _takeover.Checked = _cfg.EmoteTakeover;
        _min.Value = (decimal)Math.Clamp(_cfg.EmoteMinMinutes, 0.2, 120);
        _max.Value = (decimal)Math.Clamp(_cfg.EmoteMaxMinutes, 0.2, 120);

        RefreshAll();
    }

    private string? Root()
    {
        var mgr = EmoteMod.Find(_mw);
        return mgr is null ? null : EmoteMod.Root(mgr);
    }

    private string? GetFolder(string folder)
    {
        var root = Root();
        return root is null ? null : Path.Combine(root, folder);
    }

    private void RefreshAll()
    {
        var mgr = EmoteMod.Find(_mw);
        var root = mgr is null ? null : EmoteMod.Root(mgr);

        _info.Text = mgr is null
            ? "未找到「萝莉斯学会发送表情包」mod（请先在 MOD 管理启用它）"
            : $"表情包 mod：{root}";

        foreach (var (folder, _) in EmoteMod.Moods)
        {
            var dir = root is null ? null : Path.Combine(root, folder);
            var n = dir is not null && Directory.Exists(dir)
                ? Directory.GetFiles(dir).Count(EmoteMod.IsSupported)
                : 0;
            _counts[folder].Text = $"{n} 张";
            _imports[folder].Enabled = root is not null;
            _opens[folder].Enabled = root is not null;
        }
    }

    private void Import(string folder)
    {
        var mgr = EmoteMod.Find(_mw);
        var root = mgr is null ? null : EmoteMod.Root(mgr);
        if (mgr is null || root is null) { _status.Text = "没找到表情包 mod。"; return; }

        using var dlg = new OpenFileDialog
        {
            Title = "选择要导入的表情包图片",
            Multiselect = true,
            Filter = "图片|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var dir = Path.Combine(root, folder);
        Directory.CreateDirectory(dir);

        int copied = 0, skipped = 0;
        foreach (var src in dlg.FileNames)
        {
            if (!EmoteMod.IsSupported(src)) { skipped++; continue; }
            try
            {
                var target = UniquePath(dir, Path.GetFileName(src));
                File.Copy(src, target);
                copied++;
            }
            catch { skipped++; }
        }

        EmoteMod.Reload(mgr);
        RefreshAll();
        _status.Text = $"已导入 {copied} 张" + (skipped > 0 ? $"，跳过 {skipped} 张" : "") + "，已立即生效。";
        PluginLog.Write($"表情包导入：{folder} +{copied}（跳过 {skipped}）");
    }

    private static string UniquePath(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        if (!File.Exists(path)) return path;

        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; ; i++)
        {
            var cand = Path.Combine(dir, $"{stem}_{i}{ext}");
            if (!File.Exists(cand)) return cand;
        }
    }

    private void Save()
    {
        _cfg.EmoteTakeover = _takeover.Checked;
        var lo = (double)_min.Value;
        var hi = (double)_max.Value;
        if (hi < lo) (lo, hi) = (hi, lo);
        _cfg.EmoteMinMinutes = lo;
        _cfg.EmoteMaxMinutes = hi;
        _cfg.Save();
        _onChanged();
        _status.Text = _cfg.EmoteTakeover
            ? $"已保存：每 {lo:0.0}～{hi:0.0} 分钟随机发一张（由 PetEyes 接管）。"
            : "已保存：关闭接管，恢复 mod 自带的 1~2 分钟。";
        PluginLog.Write($"表情包设置：接管={_cfg.EmoteTakeover} 间隔 {lo:0.0}~{hi:0.0} 分钟");
    }
}
