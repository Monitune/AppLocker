using System.Drawing;
using System.Windows.Forms;

namespace AppLock;

/// <summary>
/// 选择要锁定的应用：读取本机已安装应用 / 正在运行 / 手动输入。
/// 支持多选，一次加多个。
/// </summary>
public sealed class AppPickerForm : Form
{
    private readonly TabControl _tabs = new();
    private readonly ListBox _lbInstalled = new();
    private readonly ListBox _lbRunning = new();
    private readonly TextBox _txtFilterInstalled = new();
    private readonly TextBox _txtFilterRunning = new();
    private readonly TextBox _txtManual = new();
    private readonly Label _lblStatus = new();
    private readonly Button _btnReload = new();

    private List<StartAppInfo> _installed = new();
    private List<StartAppInfo> _running = new();
    private bool _loading;

    public List<LockRule> SelectedRules { get; } = new();

    public AppPickerForm()
    {
        Text = "选择要锁定的应用";
        ClientSize = new Size(620, 520);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Icon = AppIcon.Value;

        SuspendLayout();

        // ---- Tab 1：本机已安装应用 ----
        var page1 = new TabPage("本机已安装应用");
        page1.Padding = new Padding(6);

        _txtFilterInstalled.Left = 4;
        _txtFilterInstalled.Top = 6;
        _txtFilterInstalled.Width = 570;
        _txtFilterInstalled.BorderStyle = BorderStyle.FixedSingle;
        _txtFilterInstalled.PlaceholderText = "输入名称筛选，例如：微信 / WeChat / 计算器";
        _txtFilterInstalled.TextChanged += (_, _) => FillList(_lbInstalled, _installed, _txtFilterInstalled.Text);

        _lbInstalled.Left = 4;
        _lbInstalled.Top = 34;
        _lbInstalled.Width = 570;
        _lbInstalled.Height = 306;
        _lbInstalled.BorderStyle = BorderStyle.FixedSingle;
        _lbInstalled.SelectionMode = SelectionMode.MultiExtended;
        _lbInstalled.DoubleClick += (_, _) => AcceptSelected(_lbInstalled, _installed, _txtFilterInstalled.Text);

        var hint1 = new Label
        {
            Left = 4,
            Top = 346,
            Width = 570,
            Height = 44,
            ForeColor = Color.FromArgb(120, 120, 120),
            Text = "UWP / 商店应用（计算器、照片、Microsoft Store 等）和桌面程序都在这里，来自开始菜单、AppsFolder 与已安装程序清单。可按住 Ctrl / Shift 多选。"
        };

        page1.Controls.AddRange(new Control[] { _txtFilterInstalled, _lbInstalled, hint1 });

        // ---- Tab 2：正在运行 ----
        var page2 = new TabPage("正在运行的程序");
        page2.Padding = new Padding(6);

        _txtFilterRunning.Left = 4;
        _txtFilterRunning.Top = 6;
        _txtFilterRunning.Width = 570;
        _txtFilterRunning.BorderStyle = BorderStyle.FixedSingle;
        _txtFilterRunning.PlaceholderText = "输入名称筛选";
        _txtFilterRunning.TextChanged += (_, _) => FillList(_lbRunning, _running, _txtFilterRunning.Text);

        _lbRunning.Left = 4;
        _lbRunning.Top = 34;
        _lbRunning.Width = 570;
        _lbRunning.Height = 306;
        _lbRunning.BorderStyle = BorderStyle.FixedSingle;
        _lbRunning.SelectionMode = SelectionMode.MultiExtended;
        _lbRunning.DoubleClick += (_, _) => AcceptSelected(_lbRunning, _running, _txtFilterRunning.Text);

        var hint2 = new Label
        {
            Left = 4,
            Top = 346,
            Width = 570,
            Height = 44,
            ForeColor = Color.FromArgb(120, 120, 120),
            Text = "建议先把目标程序打开（UWP 应用打开后才会出现在这里），再从这里选，能锁定到具体进程。"
        };

        page2.Controls.AddRange(new Control[] { _txtFilterRunning, _lbRunning, hint2 });

        // ---- Tab 3：手动输入 ----
        var page3 = new TabPage("手动输入");
        page3.Padding = new Padding(6);
        var lblManual = new Label
        {
            Left = 4,
            Top = 12,
            Width = 570,
            Height = 44,
            Text = "输入程序文件名或完整路径，多个用逗号 / 空格 / 换行分隔，例如：\r\nnotepad.exe, chrome.exe, D:\\Games\\game.exe"
        };
        _txtManual.Left = 4;
        _txtManual.Top = 62;
        _txtManual.Width = 570;
        _txtManual.Height = 120;
        _txtManual.Multiline = true;
        _txtManual.ScrollBars = ScrollBars.Vertical;
        _txtManual.BorderStyle = BorderStyle.FixedSingle;

        page3.Controls.AddRange(new Control[] { lblManual, _txtManual });

        _tabs.Left = 8;
        _tabs.Top = 8;
        _tabs.Width = 604;
        _tabs.Height = 432;
        _tabs.Controls.AddRange(new Control[] { page1, page2, page3 });

        _lblStatus.Left = 12;
        _lblStatus.Top = 450;
        _lblStatus.Width = 372;
        _lblStatus.Height = 36;
        _lblStatus.ForeColor = Color.FromArgb(120, 120, 120);
        _lblStatus.Text = "正在读取应用清单…";

        _btnReload.Text = "重新读取";
        _btnReload.Left = 396;
        _btnReload.Top = 448;
        _btnReload.Width = 90;
        _btnReload.Height = 30;
        _btnReload.Click += async (_, _) => await LoadAll();

        var btnOk = new Button { Text = "添加", Left = 492, Top = 448, Width = 62, Height = 30 };
        var btnCancel = new Button
        {
            Text = "取消",
            Left = 558,
            Top = 448,
            Width = 54,
            Height = 30,
            DialogResult = DialogResult.Cancel
        };
        btnOk.Click += (_, _) => AcceptCurrent();

        Controls.AddRange(new Control[] { _tabs, _lblStatus, _btnReload, btnOk, btnCancel });
        CancelButton = btnCancel;
        AcceptButton = btnOk;

        ResumeLayout();

        Shown += async (_, _) => await LoadAll();
    }

    private async Task LoadAll()
    {
        if (_loading) return;
        _loading = true;
        _btnReload.Enabled = false;
        _lblStatus.Text = "正在读取应用清单…";
        try
        {
            var installed = await Task.Run(AppCatalog.GetInstalledApps);
            var running = await Task.Run(AppCatalog.GetRunningApps);
            _installed = installed;
            _running = running;
            FillList(_lbInstalled, _installed, _txtFilterInstalled.Text);
            FillList(_lbRunning, _running, _txtFilterRunning.Text);
            _lblStatus.Text = _installed.Count == 0
                ? "没读到应用清单。可以切到「手动输入」或直接输入 exe 名；也可能是系统限制了 COM 枚举。"
                : $"本机已安装 {_installed.Count} 项，正在运行 {_running.Count} 项";
        }
        finally
        {
            _btnReload.Enabled = true;
            _loading = false;
        }
    }

    private static string Describe(StartAppInfo a)
    {
        var kind = a.IsUwp ? "UWP 应用" : LockRule.FileNameOf(a.Target);
        return $"{a.Name}    〔{kind}〕";
    }

    private static List<StartAppInfo> Filtered(List<StartAppInfo> source, string filter)
    {
        var f = (filter ?? "").Trim();
        if (f.Length == 0) return source;
        var result = new List<StartAppInfo>();
        foreach (var a in source)
        {
            if (a.Name.Contains(f, StringComparison.CurrentCultureIgnoreCase)
                || a.Target.Contains(f, StringComparison.CurrentCultureIgnoreCase)
                || LockRule.FileNameOf(a.Target).Contains(f, StringComparison.CurrentCultureIgnoreCase))
                result.Add(a);
        }
        return result;
    }

    private void FillList(ListBox lb, List<StartAppInfo> source, string filter)
    {
        lb.BeginUpdate();
        try
        {
            lb.Items.Clear();
            foreach (var a in Filtered(source, filter)) lb.Items.Add(Describe(a));
        }
        finally
        {
            lb.EndUpdate();
        }
    }

    private List<StartAppInfo> SelectedItems(ListBox lb, List<StartAppInfo> source, string filter)
    {
        var shown = Filtered(source, filter);
        var result = new List<StartAppInfo>();
        var indices = lb.SelectedIndices;
        for (var i = 0; i < indices.Count; i++)
        {
            var index = indices[i];
            if (index >= 0 && index < shown.Count) result.Add(shown[index]);
        }
        return result;
    }

    private void AcceptSelected(ListBox lb, List<StartAppInfo> source, string filter)
    {
        var items = SelectedItems(lb, source, filter);
        if (items.Count == 0) return;
        Commit(items);
    }

    private void AcceptCurrent()
    {
        List<StartAppInfo> items;
        if (_tabs.SelectedIndex == 0) items = SelectedItems(_lbInstalled, _installed, _txtFilterInstalled.Text);
        else if (_tabs.SelectedIndex == 1) items = SelectedItems(_lbRunning, _running, _txtFilterRunning.Text);
        else
        {
            items = new List<StartAppInfo>();
            foreach (var raw in _txtManual.Text.Split(new[] { ',', '，', ';', '；', '\r', '\n', '\t', ' ' },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var name = raw.Trim();
                if (name.Length == 0) continue;
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !name.Contains('\\') && !name.Contains('/'))
                    name += ".exe";
                items.Add(new StartAppInfo { Name = LockRule.FileNameOf(name), Target = name, Source = "手动" });
            }
        }

        if (items.Count == 0)
        {
            MessageBox.Show(this, "还没有选中任何应用。选中一项或多项后再点「添加」。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Commit(items);
    }

    private void Commit(List<StartAppInfo> items)
    {
        var rejected = new List<string>();
        var rules = new List<LockRule>();

        foreach (var app in items)
        {
            var exeName = app.IsUwp ? "" : LockRule.FileNameOf(app.Target).ToLowerInvariant();
            if (exeName.Length > 0)
            {
                var reject = Exclusions.RejectReason(exeName);
                if (reject != null)
                {
                    rejected.Add(exeName);
                    continue;
                }
                if (exeName.StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
            }

            rules.Add(app.IsUwp
                ? LockRule.FromAumid(app.Target, app.Name)
                : LockRule.FromExe(app.Target));
        }

        if (rules.Count == 0)
        {
            MessageBox.Show(this,
                rejected.Count > 0 ? $"这些是系统进程，不能锁定：{string.Join("、", rejected)}" : "没有可添加的应用。",
                "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (rejected.Count > 0)
        {
            MessageBox.Show(this, $"已跳过系统进程：{string.Join("、", rejected)}", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        SelectedRules.Clear();
        SelectedRules.AddRange(rules);
        DialogResult = DialogResult.OK;
        Close();
    }
}
