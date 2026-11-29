using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AppLock;

/// <summary>设置主窗口（一个小设置面板，不是全屏锁屏）。</summary>
public sealed class SettingsForm : Form
{
    private static readonly string[] QuestionPresets =
    {
        "我的第一只宠物叫什么？",
        "我最喜欢的食物是什么？",
        "我小学班主任姓什么？",
        "我的出生城市是哪里？",
        "我最喜欢的颜色是什么？",
        "我母亲的名字是什么？"
    };

    private readonly AppConfig _orig;
    private readonly Action<AppConfig> _apply;
    private readonly List<LockRule> _rules;

    private readonly ListView _lvRules = new();

    private readonly RadioButton _rbCustom = new();
    private readonly RadioButton _rbWindows = new();
    private readonly TextBox _txtPwd1 = new();
    private readonly TextBox _txtPwd2 = new();
    private readonly TextBox _txtWinTest = new();
    private readonly Button _btnTestWin = new();
    private readonly Label _lblWinInfo = new();
    private readonly Label _lblAccount = new();
    private readonly Label _lblPwdInfo = new();

    private readonly ComboBox _cmbQ1 = new();
    private readonly ComboBox _cmbQ2 = new();
    private readonly TextBox _txtA1 = new();
    private readonly TextBox _txtA2 = new();

    private readonly CheckBox _chkAuto = new();
    private readonly CheckBox _chkSentinel = new();
    private readonly ComboBox _cmbFail = new();
    private readonly NumericUpDown _numGrace = new();
    private readonly Label _lblStatus = new();
    private readonly Label _lblBottomTip = new();

    private bool _winTestPassed;

    public SettingsForm(AppConfig orig, Action<AppConfig> apply)
    {
        _orig = orig;
        _apply = apply;
        _rules = orig.Rules.Select(r => r).ToList();
        _winTestPassed = orig.AuthMode == "windows";

        SuspendLayout();
        Text = "AppLock 应用锁 · 设置";
        ClientSize = new Size(700, 592);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcon.Value;
        BackColor = Color.White;

        var tabs = new TabControl
        {
            Left = 10,
            Top = 10,
            Width = 680,
            Height = 508
        };

        tabs.TabPages.Add(BuildRulesPage());
        tabs.TabPages.Add(BuildAuthPage());
        tabs.TabPages.Add(BuildGeneralPage());

        _lblBottomTip.Left = 14;
        _lblBottomTip.Top = 530;
        _lblBottomTip.Width = 430;
        _lblBottomTip.Height = 20;
        _lblBottomTip.ForeColor = Color.FromArgb(130, 130, 130);
        _lblBottomTip.Text = "保存后立即生效，锁定的程序下次打开就会要求密码。";

        var btnSave = new Button { Text = "保存", Left = 476, Top = 524, Width = 96, Height = 32 };
        var btnCancel = new Button { Text = "取消", Left = 584, Top = 524, Width = 96, Height = 32, DialogResult = DialogResult.Cancel };

        btnSave.Click += (_, _) => SaveAll();
        AcceptButton = btnSave;
        CancelButton = btnCancel;

        Controls.AddRange(new Control[] { tabs, _lblBottomTip, btnSave, btnCancel });
        ResumeLayout();

        LoadValues();
        RefreshRuleList();
        RefreshStatus();
        UpdateAuthUi();
    }

    // ---------------- 页面构建 ----------------

    private TabPage BuildRulesPage()
    {
        var page = new TabPage("受保护应用")
        {
            Padding = new Padding(10),
            UseVisualStyleBackColor = true
        };

        _lvRules.Left = 6;
        _lvRules.Top = 8;
        _lvRules.Width = 646;
        _lvRules.Height = 330;
        _lvRules.View = View.Details;
        _lvRules.FullRowSelect = true;
        _lvRules.MultiSelect = false;
        _lvRules.GridLines = true;
        _lvRules.HideSelection = false;
        _lvRules.Columns.Add("应用", 210);
        _lvRules.Columns.Add("类型", 62);
        _lvRules.Columns.Add("目标", 360);

        var btnPick = new Button { Text = "添加应用…", Left = 6, Top = 348, Width = 150, Height = 30 };
        var btnBrowse = new Button { Text = "选择 exe 文件…", Left = 164, Top = 348, Width = 140, Height = 30 };
        var btnRemove = new Button { Text = "移除选中", Left = 312, Top = 348, Width = 100, Height = 30 };

        btnPick.Click += (_, _) => AddFromPicker();
        btnBrowse.Click += (_, _) => AddFromFile();
        btnRemove.Click += (_, _) => RemoveSelected();

        var hint = new Label
        {
            Left = 6,
            Top = 386,
            Width = 646,
            Height = 74,
            ForeColor = Color.FromArgb(120, 120, 120),
            Text = "· UWP / 商店应用（计算器、照片、Xbox 等）也能锁定，会显示在“添加应用”窗口的第一个列表里。\r\n" +
                   "· 锁定的程序被打开时会立刻隐藏，并弹出一个小密码窗口；密码正确才显示出来。\r\n" +
                   "· explorer、winlogon 等系统进程禁止锁定，避免把桌面或锁屏本身锁死。"
        };

        page.Controls.AddRange(new Control[] { _lvRules, btnPick, btnBrowse, btnRemove, hint });
        return page;
    }

    private TabPage BuildAuthPage()
    {
        var page = new TabPage("解锁密码与密保")
        {
            Padding = new Padding(10),
            UseVisualStyleBackColor = true
        };

        var gbPwd = new GroupBox { Text = "解锁密码", Left = 6, Top = 6, Width = 646, Height = 196 };
        _rbCustom.Left = 16;
        _rbCustom.Top = 26;
        _rbCustom.Width = 600;
        _rbCustom.Height = 22;
        _rbCustom.Text = "自定义密码（推荐，不依赖系统账户）";
        _rbCustom.CheckedChanged += (_, _) => UpdateAuthUi();

        _rbWindows.Left = 16;
        _rbWindows.Top = 96;
        _rbWindows.Width = 600;
        _rbWindows.Height = 22;
        _rbWindows.Text = "使用本机 Windows 登录密码（锁屏密码）";
        _rbWindows.CheckedChanged += (_, _) => UpdateAuthUi();

        var lbl1 = new Label { Text = "密码", Left = 34, Top = 58, AutoSize = true };
        _txtPwd1.Left = 76;
        _txtPwd1.Top = 52;
        _txtPwd1.Width = 190;
        _txtPwd1.UseSystemPasswordChar = true;
        _txtPwd1.BorderStyle = BorderStyle.FixedSingle;

        var lbl2 = new Label { Text = "确认", Left = 286, Top = 58, AutoSize = true };
        _txtPwd2.Left = 330;
        _txtPwd2.Top = 52;
        _txtPwd2.Width = 190;
        _txtPwd2.UseSystemPasswordChar = true;
        _txtPwd2.BorderStyle = BorderStyle.FixedSingle;

        _txtWinTest.Left = 76;
        _txtWinTest.Top = 124;
        _txtWinTest.Width = 190;
        _txtWinTest.UseSystemPasswordChar = true;
        _txtWinTest.BorderStyle = BorderStyle.FixedSingle;
        _txtWinTest.TextChanged += (_, _) =>
        {
            _winTestPassed = false;
            _lblWinInfo.ForeColor = Color.FromArgb(130, 130, 130);
            _lblWinInfo.Text = "输入一次当前 Windows 登录密码，点“验证一次”确认该方式可用。";
        };

        _btnTestWin.Left = 274;
        _btnTestWin.Top = 122;
        _btnTestWin.Width = 96;
        _btnTestWin.Height = 28;
        _btnTestWin.Text = "验证一次";
        _btnTestWin.Click += (_, _) => TestWindowsPassword();

        _lblAccount.Left = 16;
        _lblAccount.Top = 140;
        _lblAccount.Width = 614;
        _lblAccount.Height = 20;
        _lblAccount.ForeColor = Color.FromArgb(130, 130, 130);
        _lblAccount.Text = $"当前账户：{Native.WindowsAccountText}";

        _lblWinInfo.Left = 16;
        _lblWinInfo.Top = 162;
        _lblWinInfo.Width = 614;
        _lblWinInfo.Height = 32;
        _lblWinInfo.ForeColor = Color.FromArgb(130, 130, 130);
        _lblWinInfo.Text = "输入一次当前 Windows 登录密码，点“验证一次”确认该方式可用。";

        _lblPwdInfo.Left = 16;
        _lblPwdInfo.Top = 126;
        _lblPwdInfo.Width = 614;
        _lblPwdInfo.Height = 60;
        _lblPwdInfo.ForeColor = Color.FromArgb(130, 130, 130);
        _lblPwdInfo.Text = "留空表示不修改现有密码；修改密码需要先输入当前密码。";

        gbPwd.Controls.AddRange(new Control[]
        {
            _rbCustom, _rbWindows, lbl1, _txtPwd1, lbl2, _txtPwd2, _txtWinTest, _btnTestWin, _lblAccount, _lblWinInfo, _lblPwdInfo
        });

        var gbQ = new GroupBox { Text = "密保问题（忘记密码时用于重置）", Left = 6, Top = 210, Width = 646, Height = 232 };

        var lblQ1 = new Label { Text = "问题一", Left = 16, Top = 32, AutoSize = true };
        _cmbQ1.Left = 76;
        _cmbQ1.Top = 26;
        _cmbQ1.Width = 500;
        _cmbQ1.DropDownStyle = ComboBoxStyle.DropDown;
        _cmbQ1.Items.AddRange(QuestionPresets);
        _cmbQ1.Text = _orig.Q1;

        var lblA1 = new Label { Text = "答案", Left = 16, Top = 66, AutoSize = true };
        _txtA1.Left = 76;
        _txtA1.Top = 60;
        _txtA1.Width = 500;
        _txtA1.BorderStyle = BorderStyle.FixedSingle;

        var lblQ2 = new Label { Text = "问题二", Left = 16, Top = 104, AutoSize = true };
        _cmbQ2.Left = 76;
        _cmbQ2.Top = 98;
        _cmbQ2.Width = 500;
        _cmbQ2.DropDownStyle = ComboBoxStyle.DropDown;
        _cmbQ2.Items.AddRange(QuestionPresets);
        _cmbQ2.Text = _orig.Q2;

        var lblA2 = new Label { Text = "答案", Left = 16, Top = 138, AutoSize = true };
        _txtA2.Left = 76;
        _txtA2.Top = 132;
        _txtA2.Width = 500;
        _txtA2.BorderStyle = BorderStyle.FixedSingle;

        var lblQInfo = new Label
        {
            Left = 16,
            Top = 172,
            Width = 614,
            Height = 40,
            ForeColor = Color.FromArgb(130, 130, 130),
            Text = "不想修改密保问题就留空答案；要修改就重新填写两个问题和答案（答案不区分大小写）。"
        };

        gbQ.Controls.AddRange(new Control[] { lblQ1, _cmbQ1, lblA1, _txtA1, lblQ2, _cmbQ2, lblA2, _txtA2, lblQInfo });

        page.Controls.AddRange(new Control[] { gbPwd, gbQ });
        return page;
    }

    private TabPage BuildGeneralPage()
    {
        var page = new TabPage("常规")
        {
            Padding = new Padding(10),
            UseVisualStyleBackColor = true
        };

        _chkAuto.Left = 16;
        _chkAuto.Top = 16;
        _chkAuto.Width = 600;
        _chkAuto.Height = 24;
        _chkAuto.Text = "开机自动启动（登录后在后台静默守护）";

        var lblFail = new Label { Text = "密码验证失败时", Left = 16, Top = 58, AutoSize = true };
        _cmbFail.Left = 144;
        _cmbFail.Top = 52;
        _cmbFail.Width = 180;
        _cmbFail.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbFail.Items.AddRange(new object[] { "关闭该程序", "仅隐藏窗口" });

        var lblGrace = new Label
        {
            Text = "解锁后保持（分钟，0 = 直到程序退出）",
            Left = 16,
            Top = 96,
            AutoSize = true
        };
        _numGrace.Left = 332;
        _numGrace.Top = 90;
        _numGrace.Width = 70;
        _numGrace.Maximum = 600;
        _numGrace.Minimum = 0;

        _chkSentinel.Left = 16;
        _chkSentinel.Top = 128;
        _chkSentinel.Width = 600;
        _chkSentinel.Height = 24;
        _chkSentinel.Text = "启用后台守护进程（主程序被意外结束时自动拉起）";

        _lblStatus.Left = 16;
        _lblStatus.Top = 176;
        _lblStatus.Width = 620;
        _lblStatus.Height = 140;
        _lblStatus.ForeColor = Color.FromArgb(90, 90, 90);

        var btnLog = new Button { Text = "查看拦截日志", Left = 16, Top = 322, Width = 120, Height = 30 };
        btnLog.Click += (_, _) => OpenLog();

        var hint = new Label
        {
            Left = 16,
            Top = 364,
            Width = 620,
            Height = 104,
            ForeColor = Color.FromArgb(130, 130, 130),
            Text = "提示：需要锁定“以管理员身份运行”的程序时，请以管理员身份运行 AppLock。\r\n" +
                   "本工具走的是窗口级拦截（隐藏窗口 + 小密码窗），不会做全屏锁屏，也不会修改系统策略。"
        };

        page.Controls.AddRange(new Control[] { _chkAuto, lblFail, _cmbFail, lblGrace, _numGrace, _chkSentinel, _lblStatus, btnLog, hint });
        return page;
    }

    // ---------------- 数据 ----------------

    private void LoadValues()
    {
        _rbCustom.Checked = _orig.AuthMode != "windows";
        _rbWindows.Checked = _orig.AuthMode == "windows";
        _chkAuto.Checked = _orig.AutoStart || AutoStart.IsEnabled();
        _cmbFail.SelectedIndex = _orig.FailAction == "hide" ? 1 : 0;
        _numGrace.Value = Math.Min(600, Math.Max(0, _orig.GraceMinutes));
        _chkSentinel.Checked = _orig.Sentinel;
        _txtWinTest.Text = "";
    }

    private void UpdateAuthUi()
    {
        var custom = _rbCustom.Checked;
        _txtPwd1.Enabled = custom;
        _txtPwd2.Enabled = custom;
        _lblPwdInfo.Visible = custom;
        _txtWinTest.Enabled = !custom;
        _btnTestWin.Enabled = !custom;
        _lblWinInfo.Visible = !custom;
        _lblAccount.Visible = !custom;
        if (custom)
        {
            _txtPwd1.Text = "";
            _txtPwd2.Text = "";
        }
        else
        {
            _txtWinTest.Text = "";
            _winTestPassed = _orig.AuthMode == "windows";
            _lblWinInfo.ForeColor = Color.FromArgb(130, 130, 130);
            _lblWinInfo.Text = _winTestPassed
                ? "当前就在使用 Windows 登录密码校验，可直接保存。"
                : "填写一次密码并点“验证一次”，确认这台电脑支持该方式。";
        }
    }

    private void TestWindowsPassword()
    {
        var pwd = _txtWinTest.Text;
        if (pwd.Length == 0)
        {
            MessageBox.Show(this, "请先输入当前 Windows 登录密码。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _btnTestWin.Enabled = false;
        try
        {
            _winTestPassed = Native.VerifyWindowsPassword(pwd);
        }
        finally
        {
            _btnTestWin.Enabled = true;
        }

        if (_winTestPassed)
        {
            _lblWinInfo.ForeColor = Color.FromArgb(20, 130, 60);
            _lblWinInfo.Text = "验证通过，可以使用 Windows 登录密码解锁。";
        }
        else
        {
            _lblWinInfo.ForeColor = Color.FromArgb(200, 40, 40);
            _lblWinInfo.Text = "验证失败：密码不对，或这是微软账户（无法本地校验）。建议改用自定义密码。";
        }
    }

    private void RefreshRuleList()
    {
        _lvRules.BeginUpdate();
        try
        {
            _lvRules.Items.Clear();
            foreach (var r in _rules)
            {
                var item = new ListViewItem(new[] { r.Display, r.TypeText, r.Target });
                item.Tag = r;
                _lvRules.Items.Add(item);
            }
        }
        finally
        {
            _lvRules.EndUpdate();
        }
    }

    private void RefreshStatus()
    {
        var mode = _orig.AuthMode switch
        {
            "windows" => "Windows 登录密码",
            "custom" => "自定义密码",
            _ => "未设置"
        };
        _lblStatus.Text =
            $"当前解锁方式：{mode}\r\n" +
            $"已锁定应用：{_rules.Count} 个\r\n" +
            $"密保问题：{(_orig.HasRecovery ? "已设置" : "未设置（忘记密码将无法自助重置）")}\r\n\r\n" +
            $"配置：{ConfigStore.ConfigPath}\r\n" +
            $"日志：{ConfigStore.LogPath}";
    }

    // ---------------- 规则编辑 ----------------

    private void AddRules(IEnumerable<LockRule> rules)
    {
        var added = 0;
        var duplicated = 0;
        foreach (var rule in rules)
        {
            if (_rules.Any(r => r.Key == rule.Key))
            {
                duplicated++;
                continue;
            }
            _rules.Add(rule);
            added++;
        }
        RefreshRuleList();

        if (added == 0 && duplicated > 0)
            MessageBox.Show(this, "这些应用都已经在列表里了。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else if (duplicated > 0)
            MessageBox.Show(this, $"已添加 {added} 个，另有 {duplicated} 个已在列表里。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void AddFromPicker()
    {
        using var picker = new AppPickerForm();
        if (picker.ShowDialog(this) == DialogResult.OK) AddRules(picker.SelectedRules);
    }

    private void OpenLog()
    {
        try
        {
            if (!File.Exists(ConfigStore.LogPath))
            {
                MessageBox.Show(this, "还没有产生日志。触发一次拦截后再看即可。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{ConfigStore.LogPath}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "打不开日志", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void AddFromFile()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择要锁定的程序",
            Filter = "程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        var exe = Path.GetFileName(ofd.FileName).ToLowerInvariant();
        var reject = Exclusions.RejectReason(exe);
        if (reject != null)
        {
            MessageBox.Show(this, reject, "不能锁定该程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        AddRules(new[] { LockRule.FromExe(ofd.FileName) });
    }

    private void RemoveSelected()
    {
        if (_lvRules.SelectedItems.Count == 0) return;
        var rule = _lvRules.SelectedItems[0].Tag as LockRule;
        if (rule == null) return;
        _rules.Remove(rule);
        RefreshRuleList();
    }

    // ---------------- 保存 ----------------

    private void SaveAll()
    {
        var draft = _orig.Clone();
        draft.Rules = _rules.Select(r => r).ToList();

        // 1) 认证方式
        if (_rbWindows.Checked)
        {
            if (_txtWinTest.Text.Length > 0)
            {
                if (!Native.VerifyWindowsPassword(_txtWinTest.Text))
                {
                    MessageBox.Show(this, "Windows 密码验证未通过，无法启用该方式。可改用自定义密码。", "无法保存",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _winTestPassed = true;
            }
            if (!_winTestPassed)
            {
                MessageBox.Show(this, "请先点“验证一次”，确认 Windows 登录密码可用。", "无法保存",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            draft.AuthMode = "windows";
            draft.PwdSalt = "";
            draft.PwdHash = "";
        }
        else
        {
            var p1 = _txtPwd1.Text;
            var p2 = _txtPwd2.Text;
            if (p1.Length > 0 || p2.Length > 0)
            {
                if (p1.Length < 4)
                {
                    MessageBox.Show(this, "密码至少 4 位。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (p1 != p2)
                {
                    MessageBox.Show(this, "两次输入的密码不一致。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                var sameAsOld = _orig.AuthMode == "custom" && Secrets.Verify(p1, _orig.PwdSalt, _orig.PwdHash, _orig.Iterations);
                if (sameAsOld)
                {
                    draft.AuthMode = "custom";
                    draft.PwdSalt = _orig.PwdSalt;
                    draft.PwdHash = _orig.PwdHash;
                }
                else
                {
                    draft.SetPassword(p1);
                }
            }
            else
            {
                if (_orig.AuthMode == "windows")
                {
                    MessageBox.Show(this, "切换到自定义密码需要输入新密码。", "无法保存",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (_orig.AuthMode == "custom")
                {
                    draft.AuthMode = "custom";
                    draft.PwdSalt = _orig.PwdSalt;
                    draft.PwdHash = _orig.PwdHash;
                }
            }
        }

        // 2) 密保问题
        var q1 = _cmbQ1.Text.Trim();
        var q2 = _cmbQ2.Text.Trim();
        var a1 = _txtA1.Text.Trim();
        var a2 = _txtA2.Text.Trim();
        if (a1.Length > 0 || a2.Length > 0)
        {
            if (q1.Length == 0 || q2.Length == 0)
            {
                MessageBox.Show(this, "两个密保问题都要填写。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (a1.Length == 0 || a2.Length == 0)
            {
                MessageBox.Show(this, "两个密保答案都要填写。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            draft.SetAnswers(q1, a1, q2, a2);
        }
        else if ((q1.Length > 0 && q1 != _orig.Q1) || (q2.Length > 0 && q2 != _orig.Q2))
        {
            MessageBox.Show(this, "修改了密保问题，需要重新填写答案。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 3) 常规
        draft.AutoStart = _chkAuto.Checked;
        draft.FailAction = _cmbFail.SelectedIndex == 1 ? "hide" : "close";
        draft.GraceMinutes = (int)_numGrace.Value;
        draft.Sentinel = _chkSentinel.Checked;

        if (!draft.HasCredential)
        {
            MessageBox.Show(this, "请先设置解锁密码。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 4) 改密码/认证方式/密保，需要验证当前密码
        var authChanged = draft.AuthMode != _orig.AuthMode
                          || draft.PwdHash != _orig.PwdHash
                          || draft.Q1Hash != _orig.Q1Hash
                          || draft.Q2Hash != _orig.Q2Hash;
        if (_orig.HasCredential && authChanged)
        {
            using var verify = new PasswordPromptForm(PasswordPromptForm.Kind.Verify, _orig, () => { });
            if (verify.ShowDialog(this) != DialogResult.OK)
            {
                MessageBox.Show(this, "未通过当前密码验证，设置未保存。", "已取消", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }

        _apply(draft);
        DialogResult = DialogResult.OK;
        Close();
    }
}
