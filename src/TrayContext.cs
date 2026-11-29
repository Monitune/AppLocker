using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AppLock;

public sealed class TrayContext : ApplicationContext, IPromptHost
{
    private readonly NotifyIcon _tray;
    private readonly GuardEngine _engine;
    private readonly SynchronizationContext _ui;
    private readonly bool _startHidden;
    private readonly ToolStripMenuItem _miPause;

    private AppConfig _cfg;
    private SettingsForm? _settings;
    private Process? _sentinel;
    private bool _paused;
    private bool _exiting;
    private bool _promptOpen;

    private static string QuitFlagPath => Path.Combine(ConfigStore.ConfigDir, "quit.flag");

    public TrayContext(bool startHidden)
    {
        _startHidden = startHidden;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _cfg = ConfigStore.Load();
        try
        {
            if (File.Exists(QuitFlagPath)) File.Delete(QuitFlagPath);
        }
        catch
        {
            // ignore
        }

        _engine = new GuardEngine(this, _cfg);

        _miPause = new ToolStripMenuItem("暂停保护（临时关闭拦截）") { CheckOnClick = true };
        _miPause.CheckedChanged += (_, _) => TogglePause();

        var menu = new ContextMenuStrip();
        var miSettings = new ToolStripMenuItem("打开设置…");
        miSettings.Click += (_, _) => ShowSettings();
        var miExit = new ToolStripMenuItem("退出（需要密码）");
        miExit.Click += (_, _) => ExitApp();

        menu.Items.Add(miSettings);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_miPause);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miExit);

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Value,
            Text = "AppLock 应用锁",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => ShowSettings();

        StartShowSettingsListener();
        AutoStart.Set(_cfg.AutoStart);

        if (_cfg.HasCredential)
        {
            StartGuard();
            StartSentinelIfNeeded();
        }
        else
        {
            _miPause.Enabled = false;
            _tray.Text = "AppLock 应用锁（尚未设置密码）";
        }

        UpdateTrayText();

        if (!_cfg.HasCredential)
        {
            _tray.ShowBalloonTip(4000, "AppLock", "还没有设置解锁密码，先设置一个再添加要锁定的应用。",
                ToolTipIcon.Info);
            ShowSettings();
        }
        else if (!_startHidden)
        {
            ShowSettings();
        }
        else
        {
            _tray.ShowBalloonTip(2000, "AppLock", $"已在后台守护，{_cfg.Rules.Count} 个应用已锁定。", ToolTipIcon.Info);
        }
    }

    private void StartShowSettingsListener()
    {
        try
        {
            var ev = new EventWaitHandle(false, EventResetMode.AutoReset, "AppLock_ShowSettings");
            var t = new Thread(() =>
            {
                while (true)
                {
                    ev.WaitOne();
                    _ui.Post(_ => ShowSettings(), null);
                }
            })
            {
                IsBackground = true,
                Name = "AppLock-ShowSettings"
            };
            t.Start();
        }
        catch
        {
            // ignore
        }
    }

    private void TogglePause()
    {
        _paused = _miPause.Checked;
        if (_paused)
        {
            _engine.Stop();
            _engine.DetachHook();
            _tray.ShowBalloonTip(2000, "AppLock", "保护已暂停，任何程序都不会被拦截。", ToolTipIcon.Warning);
        }
        else
        {
            if (_cfg.HasCredential) StartGuard();
        }
        UpdateTrayText();
    }

    private void StartGuard()
    {
        if (_paused || !_cfg.HasCredential) return;
        _engine.AttachHook();
        _engine.Start();
        _engine.UpdateConfig(_cfg);
    }

    private void StopGuard()
    {
        _engine.Stop();
        _engine.DetachHook();
    }

    private void UpdateTrayText()
    {
        var state = !_cfg.HasCredential ? "尚未设置密码"
            : _paused ? "已暂停"
            : $"守护中 · {_cfg.Rules.Count} 个应用";
        _tray.Text = $"AppLock 应用锁（{state}）";
    }

    private void ShowSettings()
    {
        if (_exiting) return;
        try
        {
            // 设置窗口已经开着：直接提到前面，不用反复输密码
            if (_settings != null && !_settings.IsDisposed)
            {
                if (!_settings.Visible) _settings.Show();
                _settings.WindowState = FormWindowState.Normal;
                _settings.Activate();
                return;
            }

            // 正在解锁某个应用时，先别抢焦点
            if (_promptOpen) return;

            // 打开设置需要密码
            if (_cfg.HasCredential)
            {
                _promptOpen = true;
                try
                {
                    using var verify = new PasswordPromptForm(PasswordPromptForm.Kind.Verify, _cfg, () => { });
                    if (verify.ShowDialog() != DialogResult.OK) return;
                }
                finally
                {
                    _promptOpen = false;
                }
            }

            _settings = new SettingsForm(_cfg, ApplyConfig);
            _settings.FormClosed += (_, _) => _settings = null;
            _settings.Show();
            _settings.Activate();
        }
        catch (Exception ex)
        {
            ConfigStore.Log("show settings failed: " + ex);
        }
    }

    private void ApplyConfig(AppConfig cfg)
    {
        _cfg = cfg;
        ConfigStore.Save(cfg);
        AutoStart.Set(cfg.AutoStart);

        StopGuard();
        _engine.UpdateConfig(cfg);
        if (cfg.HasCredential && !_paused) StartGuard();

        if (cfg.Sentinel) StartSentinelIfNeeded();
        else StopSentinel();

        _miPause.Enabled = cfg.HasCredential;
        UpdateTrayText();
    }

    private void ExitApp()
    {
        if (_exiting) return;
        if (_cfg.HasCredential)
        {
            using var f = new PasswordPromptForm(PasswordPromptForm.Kind.Verify, _cfg, () => { });
            if (f.ShowDialog() != DialogResult.OK)
            {
                return;
            }
        }

        _exiting = true;
        try
        {
            File.WriteAllText(QuitFlagPath, DateTime.Now.ToString("O"));
        }
        catch
        {
            // ignore
        }

        StopGuard();
        StopSentinel();
        _tray.Visible = false;
        _tray.Dispose();
        ExitThread();
    }

    // ---------- 守护进程 ----------

    private void StartSentinelIfNeeded()
    {
        if (!_cfg.Sentinel) return;
        if (_sentinel != null)
        {
            try
            {
                if (!_sentinel.HasExited) return;
            }
            catch
            {
                // ignore
            }
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = AutoStart.ExePath,
                Arguments = "--sentinel",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            _sentinel = Process.Start(psi);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("start sentinel failed: " + ex.Message);
        }
    }

    private void StopSentinel()
    {
        try
        {
            if (_sentinel != null && !_sentinel.HasExited) _sentinel.Kill();
        }
        catch
        {
            // ignore
        }
        _sentinel = null;
    }

    // ---------- IPromptHost ----------

    public void ShowLockPrompt(string displayName, AppConfig cfg, Action<bool> completed)
    {
        _ui.Post(_ =>
        {
            var ok = false;
            var reset = false;
            _promptOpen = true;
            try
            {
                using var f = new PasswordPromptForm(PasswordPromptForm.Kind.Unlock, cfg,
                    () => ConfigStore.Save(_cfg), displayName);
                var result = f.ShowDialog();
                ok = result == DialogResult.OK && f.Success;
                reset = f.PasswordWasReset;
            }
            catch (Exception ex)
            {
                ConfigStore.Log("lock prompt failed: " + ex);
                ok = false;
            }

            try
            {
                if (reset)
                {
                    _engine.UpdateConfig(_cfg);
                    _tray.ShowBalloonTip(3000, "AppLock", "密码已通过密保问题重置为新的自定义密码。",
                        ToolTipIcon.Info);
                }
                completed(ok);
            }
            catch (Exception ex)
            {
                ConfigStore.Log("prompt completion failed: " + ex);
            }
            finally
            {
                _promptOpen = false;
            }
        }, null);
    }

    // ---------- 通知 ----------

    public void NotifyLocked(string displayName)
    {
        _ui.Post(_ =>
        {
            try
            {
                _tray.ShowBalloonTip(3000, "AppLock 应用锁", $"{displayName}已锁定", ToolTipIcon.Warning);
            }
            catch (Exception ex)
            {
                ConfigStore.Log("notify failed: " + ex.Message);
            }
        }, null);
    }
}
