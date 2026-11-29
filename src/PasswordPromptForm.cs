using System.Drawing;
using System.Windows.Forms;

namespace AppLock;

/// <summary>小尺寸解锁/验证窗口（不是全屏锁屏）。</summary>
public sealed class PasswordPromptForm : Form
{
    public enum Kind
    {
        Unlock,
        Verify
    }

    private readonly AppConfig _cfg;
    private readonly Action _persist;
    private readonly Kind _kind;
    private readonly string? _target;

    private readonly Panel _pnlMain = new();
    private readonly Panel _pnlRecovery = new();
    private readonly Panel _pnlReset = new();

    private readonly Label _lblTitle = new();
    private readonly Label _lblSub = new();
    private readonly TextBox _txtPwd = new();
    private readonly Label _lblErr = new();
    private readonly Button _btnOk = new();
    private readonly Button _btnCancel = new();
    private readonly LinkLabel _lnkForgot = new();
    private readonly Label _lblTip = new();

    private readonly Label _lblRTitle = new();
    private readonly Label _lblRSub = new();
    private readonly Label _lblQ1 = new();
    private readonly TextBox _txtA1 = new();
    private readonly Label _lblQ2 = new();
    private readonly TextBox _txtA2 = new();
    private readonly Label _lblRErr = new();
    private readonly Button _btnRSubmit = new();
    private readonly LinkLabel _lnkBack = new();

    private readonly Label _lblNewTitle = new();
    private readonly Label _lblNew1 = new();
    private readonly TextBox _txtNew1 = new();
    private readonly Label _lblNew2 = new();
    private readonly TextBox _txtNew2 = new();
    private readonly Label _lblNewErr = new();
    private readonly Button _btnNewOk = new();

    private int _attempts;

    public bool Success { get; private set; }
    public bool PasswordWasReset { get; private set; }

    public PasswordPromptForm(Kind kind, AppConfig cfg, Action persist, string? target = null)
    {
        _kind = kind;
        _cfg = cfg;
        _persist = persist;
        _target = target;

        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = kind == Kind.Unlock ? "应用已锁定" : "验证密码";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(440, 348);
        Icon = AppIcon.Value;
        BackColor = Color.White;

        BuildMain();
        BuildRecovery();
        BuildReset();

        Controls.Add(_pnlRecovery);
        Controls.Add(_pnlReset);
        Controls.Add(_pnlMain);

        _pnlMain.Dock = DockStyle.Fill;
        _pnlRecovery.Dock = DockStyle.Fill;
        _pnlReset.Dock = DockStyle.Fill;
        _pnlRecovery.Visible = false;
        _pnlReset.Visible = false;

        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        Shown += (_, _) =>
        {
            Native.ForceForeground(Handle);
            _txtPwd.Focus();
        };

        FormClosing += (_, _) =>
        {
            if (!Success) DialogResult = DialogResult.Cancel;
        };

        ResumeLayout();
    }

    // ---------- UI ----------

    private static Label MakeLabel(string text, int x, int y, int w, int h, Font? font = null, Color? color = null)
    {
        var l = new Label
        {
            Text = text,
            Left = x,
            Top = y,
            Width = w,
            Height = h,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = font ?? Control.DefaultFont,
            ForeColor = color ?? Color.FromArgb(40, 40, 40)
        };
        return l;
    }

    private void BuildMain()
    {
        var titleFont = new Font(Control.DefaultFont.FontFamily, 11.5f, FontStyle.Bold);

        _lblTitle.Left = 18;
        _lblTitle.Top = 16;
        _lblTitle.Width = 404;
        _lblTitle.Height = 28;
        _lblTitle.Font = titleFont;
        _lblTitle.AutoSize = false;
        _lblTitle.AutoEllipsis = true;
        _lblTitle.Text = _kind == Kind.Unlock
            ? $"“{(_target ?? "该应用")}”已锁定"
            : "请输入当前解锁密码";

        _lblSub.Left = 18;
        _lblSub.Top = 48;
        _lblSub.Width = 404;
        _lblSub.Height = 22;
        _lblSub.Font = Control.DefaultFont;
        _lblSub.ForeColor = Color.FromArgb(110, 110, 110);
        _lblSub.Text = _cfg.AuthMode == "windows"
            ? "请输入本机 Windows 登录密码（锁屏密码）"
            : "请输入解锁密码后继续使用";

        _txtPwd.Left = 18;
        _txtPwd.Top = 76;
        _txtPwd.Width = 404;
        _txtPwd.Font = new Font(Control.DefaultFont.FontFamily, 13f, FontStyle.Regular);
        _txtPwd.UseSystemPasswordChar = true;
        _txtPwd.BorderStyle = BorderStyle.FixedSingle;
        _txtPwd.MaxLength = 128;
        _txtPwd.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) SubmitPassword();
        };

        _lblErr.Left = 18;
        _lblErr.Top = 112;
        _lblErr.Width = 404;
        _lblErr.Height = 20;
        _lblErr.ForeColor = Color.FromArgb(200, 40, 40);
        _lblErr.Font = Control.DefaultFont;

        _btnOk.Left = 252;
        _btnOk.Top = 148;
        _btnOk.Width = 84;
        _btnOk.Height = 32;
        _btnOk.Text = _kind == Kind.Unlock ? "解锁" : "确定";
        _btnOk.Click += (_, _) => SubmitPassword();

        _btnCancel.Left = 344;
        _btnCancel.Top = 148;
        _btnCancel.Width = 78;
        _btnCancel.Height = 32;
        _btnCancel.Text = "取消";
        _btnCancel.Click += (_, _) =>
        {
            Success = false;
            DialogResult = DialogResult.Cancel;
            Close();
        };

        _lnkForgot.Left = 18;
        _lnkForgot.Top = 156;
        _lnkForgot.AutoSize = true;
        _lnkForgot.Text = "忘记密码？";
        _lnkForgot.Font = Control.DefaultFont;
        _lnkForgot.LinkColor = Color.FromArgb(0, 102, 204);
        _lnkForgot.Visible = _kind == Kind.Unlock && _cfg.HasRecovery;
        _lnkForgot.LinkClicked += (_, _) => ShowPanel(_pnlRecovery, _btnRSubmit);

        _lblTip.Left = 18;
        _lblTip.Top = 200;
        _lblTip.Width = 404;
        _lblTip.Height = 130;
        _lblTip.Font = new Font(Control.DefaultFont.FontFamily, 8.5f);
        _lblTip.ForeColor = Color.FromArgb(140, 140, 140);
        _lblTip.Text = _cfg.AuthMode == "windows"
            ? $"当前校验方式：本机 Windows 账户（{Native.WindowsAccountText}）。\r\n若一直是密码错误，说明这台电脑的账户无法做本地校验，请到设置里改用自定义密码。"
            : "解锁后本次运行期间不会再次询问，程序退出后重新打开需要重新输入。";

        _pnlMain.Controls.AddRange(new Control[]
        {
            _lblTitle, _lblSub, _txtPwd, _lblErr, _btnOk, _btnCancel, _lnkForgot, _lblTip
        });
    }

    private void BuildRecovery()
    {
        _lblRTitle.Left = 18;
        _lblRTitle.Top = 16;
        _lblRTitle.Width = 404;
        _lblRTitle.Height = 26;
        _lblRTitle.Font = new Font(Control.DefaultFont.FontFamily, 11f, FontStyle.Bold);
        _lblRTitle.Text = "重置解锁密码";

        _lblRSub.Left = 18;
        _lblRSub.Top = 44;
        _lblRSub.Width = 404;
        _lblRSub.Height = 20;
        _lblRSub.ForeColor = Color.FromArgb(110, 110, 110);
        _lblRSub.Text = "请回答下面两个密保问题（不区分大小写）";

        _lblQ1.Left = 18;
        _lblQ1.Top = 70;
        _lblQ1.Width = 404;
        _lblQ1.Height = 22;
        _lblQ1.Text = "1. " + (_cfg.Q1.Length > 0 ? _cfg.Q1 : "（未设置密保问题）");

        _txtA1.Left = 18;
        _txtA1.Top = 94;
        _txtA1.Width = 404;
        _txtA1.BorderStyle = BorderStyle.FixedSingle;
        _txtA1.MaxLength = 128;

        _lblQ2.Left = 18;
        _lblQ2.Top = 130;
        _lblQ2.Width = 404;
        _lblQ2.Height = 22;
        _lblQ2.Text = "2. " + (_cfg.Q2.Length > 0 ? _cfg.Q2 : "（未设置密保问题）");

        _txtA2.Left = 18;
        _txtA2.Top = 154;
        _txtA2.Width = 404;
        _txtA2.BorderStyle = BorderStyle.FixedSingle;
        _txtA2.MaxLength = 128;

        _lblRErr.Left = 18;
        _lblRErr.Top = 188;
        _lblRErr.Width = 404;
        _lblRErr.Height = 40;
        _lblRErr.ForeColor = Color.FromArgb(200, 40, 40);
        _lblRErr.Text = "";

        _btnRSubmit.Left = 252;
        _btnRSubmit.Top = 232;
        _btnRSubmit.Width = 84;
        _btnRSubmit.Height = 32;
        _btnRSubmit.Text = "验证";
        _btnRSubmit.Click += (_, _) => SubmitRecovery();

        _lnkBack.Left = 18;
        _lnkBack.Top = 240;
        _lnkBack.AutoSize = true;
        _lnkBack.Text = "返回";
        _lnkBack.LinkColor = Color.FromArgb(0, 102, 204);
        _lnkBack.LinkClicked += (_, _) => ShowPanel(_pnlMain, _btnOk);

        _pnlRecovery.Controls.AddRange(new Control[]
        {
            _lblRTitle, _lblRSub, _lblQ1, _txtA1, _lblQ2, _txtA2, _lblRErr, _btnRSubmit, _lnkBack
        });
    }

    private void BuildReset()
    {
        _lblNewTitle.Left = 18;
        _lblNewTitle.Top = 16;
        _lblNewTitle.Width = 404;
        _lblNewTitle.Height = 26;
        _lblNewTitle.Font = new Font(Control.DefaultFont.FontFamily, 11f, FontStyle.Bold);
        _lblNewTitle.Text = "验证通过，请设置新的解锁密码";

        _lblNew1.Left = 18;
        _lblNew1.Top = 52;
        _lblNew1.Width = 404;
        _lblNew1.Height = 20;
        _lblNew1.Text = "新密码（至少 4 位）";

        _txtNew1.Left = 18;
        _txtNew1.Top = 74;
        _txtNew1.Width = 404;
        _txtNew1.UseSystemPasswordChar = true;
        _txtNew1.BorderStyle = BorderStyle.FixedSingle;
        _txtNew1.MaxLength = 128;

        _lblNew2.Left = 18;
        _lblNew2.Top = 108;
        _lblNew2.Width = 404;
        _lblNew2.Height = 20;
        _lblNew2.Text = "确认新密码";

        _txtNew2.Left = 18;
        _txtNew2.Top = 130;
        _txtNew2.Width = 404;
        _txtNew2.UseSystemPasswordChar = true;
        _txtNew2.BorderStyle = BorderStyle.FixedSingle;
        _txtNew2.MaxLength = 128;

        _lblNewErr.Left = 18;
        _lblNewErr.Top = 164;
        _lblNewErr.Width = 404;
        _lblNewErr.Height = 24;
        _lblNewErr.ForeColor = Color.FromArgb(200, 40, 40);

        _btnNewOk.Left = 252;
        _btnNewOk.Top = 196;
        _btnNewOk.Width = 84;
        _btnNewOk.Height = 32;
        _btnNewOk.Text = "确定";
        _btnNewOk.Click += (_, _) => SubmitNewPassword();

        _pnlReset.Controls.AddRange(new Control[]
        {
            _lblNewTitle, _lblNew1, _txtNew1, _lblNew2, _txtNew2, _lblNewErr, _btnNewOk
        });
    }

    private void ShowPanel(Panel panel, Button accept)
    {
        _pnlMain.Visible = panel == _pnlMain;
        _pnlRecovery.Visible = panel == _pnlRecovery;
        _pnlReset.Visible = panel == _pnlReset;
        AcceptButton = accept;
        if (panel == _pnlRecovery) _txtA1.Focus();
        else if (panel == _pnlReset) _txtNew1.Focus();
        else _txtPwd.Focus();
    }

    // ---------- 逻辑 ----------

    private void SubmitPassword()
    {
        _lblErr.Text = "";
        if (_attempts >= 5)
        {
            _lblErr.Text = "尝试次数过多，已取消。";
            Success = false;
            DialogResult = DialogResult.Cancel;
            Close();
            return;
        }

        var pwd = _txtPwd.Text;
        if (_cfg.Check(pwd))
        {
            Success = true;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }

        _attempts++;
        _lblErr.Text = _attempts >= 5
            ? "密码错误，尝试次数过多。"
            : $"密码错误，还可尝试 {5 - _attempts} 次。";
        _txtPwd.SelectAll();
        _txtPwd.Focus();
    }

    private void SubmitRecovery()
    {
        _lblRErr.Text = "";
        if (!_cfg.HasRecovery)
        {
            _lblRErr.Text = "还没有设置密保问题，无法自助重置。";
            return;
        }
        if (_cfg.CheckAnswers(_txtA1.Text, _txtA2.Text))
        {
            ShowPanel(_pnlReset, _btnNewOk);
            return;
        }
        _attempts++;
        _lblRErr.Text = _attempts >= 5
            ? "密保答案错误次数过多。"
            : $"答案不正确，还可尝试 {5 - _attempts} 次。";
        if (_attempts >= 5)
        {
            Success = false;
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }

    private void SubmitNewPassword()
    {
        _lblNewErr.Text = "";
        var p1 = _txtNew1.Text;
        var p2 = _txtNew2.Text;

        if (p1.Length < 4)
        {
            _lblNewErr.Text = "密码至少 4 位。";
            return;
        }
        if (p1 != p2)
        {
            _lblNewErr.Text = "两次输入不一致。";
            return;
        }

        _cfg.SetPassword(p1);
        _persist();
        PasswordWasReset = true;
        Success = true;
        DialogResult = DialogResult.OK;
        Close();
    }
}
