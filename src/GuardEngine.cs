using System.Collections.Concurrent;
using System.Diagnostics;

namespace AppLock;

public interface IPromptHost
{
    /// <summary>在 UI 线程弹出一个小的解锁窗口；完成时回调（回调在 UI 线程）。</summary>
    void ShowLockPrompt(string displayName, AppConfig cfg, Action<bool> completed);

    /// <summary>右下角弹一条系统通知（“xxx 已锁定”）。可在任意线程调用。</summary>
    void NotifyLocked(string displayName);
}

/// <summary>
/// 拦截引擎：监听窗口创建事件 + 周期性扫描，命中受保护应用时立刻隐藏并禁用它的窗口，
/// 期间持续压制（应用自己新建/重新显示的窗口都会被再次压下去），然后弹出小密码窗。
/// 解锁成功才恢复窗口与输入；失败按配置关闭程序或保持隐藏。
/// </summary>
public sealed class GuardEngine
{
    private sealed class Grant
    {
        public uint Pid;
        public DateTime At;
    }

    private readonly IPromptHost _host;
    private readonly uint _selfPid = Native.GetCurrentProcessId();
    private readonly ConcurrentQueue<IntPtr> _queue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _sync = new();

    private AppConfig _cfg;
    private RuleSet _rules;
    private volatile bool _running;
    private Thread? _thread;
    private IntPtr _hook = IntPtr.Zero;
    private Native.WinEventProc? _hookProc;   // 必须保持引用，否则会被 GC 回收

    private readonly HashSet<uint> _prompting = new();
    private readonly HashSet<uint> _denied = new();
    private readonly Dictionary<string, Grant> _grants = new();
    /// <summary>被我们隐藏/禁用的窗口，解锁时逐个还原。</summary>
    private readonly Dictionary<uint, HashSet<IntPtr>> _blockedWindows = new();

    public bool IsRunning => _running;

    public GuardEngine(IPromptHost host, AppConfig cfg)
    {
        _host = host;
        _cfg = cfg;
        _rules = new RuleSet(cfg.Rules);
    }

    public void UpdateConfig(AppConfig cfg)
    {
        _cfg = cfg;
        _rules = new RuleSet(cfg.Rules);
        lock (_sync)
        {
            _grants.Clear();
            _denied.Clear();
        }
    }

    /// <summary>必须在 UI 线程调用（事件回调需要消息泵）。</summary>
    public void AttachHook()
    {
        if (_hook != IntPtr.Zero) return;
        _hookProc = OnWinEvent;
        _hook = Native.SetWinEventHook(Native.EVENT_OBJECT_CREATE, Native.EVENT_OBJECT_SHOW,
            IntPtr.Zero, _hookProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        if (_hook == IntPtr.Zero)
            ConfigStore.Log("SetWinEventHook failed, fallback to polling only");
    }

    public void DetachHook()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
        _hookProc = null;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "AppLock-Guard",
            Priority = ThreadPriority.BelowNormal
        };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _wake.Set();
        var t = _thread;
        if (t != null)
        {
            try { t.Join(2000); } catch { }
        }
        _thread = null;

        UnblockAll();
        lock (_sync)
        {
            _grants.Clear();
            _denied.Clear();
            _prompting.Clear();
            _blockedWindows.Clear();
        }
    }

    private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Native.OBJID_WINDOW || idChild != 0) return;
        if (hwnd == IntPtr.Zero) return;
        _queue.Enqueue(hwnd);
        _wake.Set();
    }

    private void Loop()
    {
        var lastScan = DateTime.MinValue;
        while (_running)
        {
            var handled = false;
            IntPtr hwnd;
            while (_queue.TryDequeue(out hwnd))
            {
                handled = true;
                SafeProcess(hwnd);
            }

            if (!handled || (DateTime.UtcNow - lastScan).TotalMilliseconds > 500)
            {
                lastScan = DateTime.UtcNow;
                SafeScanAll();
            }

            _wake.WaitOne(handled ? 120 : 400);
        }
    }

    private void SafeScanAll()
    {
        PruneState();

        // 正在询问密码 / 已拒绝的应用，持续压制它所有窗口（防止它自己又显示出来）
        List<uint> hold;
        lock (_sync) hold = _prompting.Concat(_denied).Distinct().ToList();
        foreach (var pid in hold)
        {
            try { HideAndDisable(pid); } catch { }
        }

        Native.EnumWindows((h, _) =>
        {
            SafeProcess(h);
            return true;
        }, IntPtr.Zero);
    }

    private void SafeProcess(IntPtr hwnd)
    {
        try
        {
            ProcessWindow(hwnd);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("window check error: " + ex.Message);
        }
    }

    private void PruneState()
    {
        List<string> expired;
        List<uint> dead;
        List<uint> deadBlocked;
        lock (_sync)
        {
            expired = _grants
                .Where(kv => !Native.IsProcessAlive(kv.Value.Pid)
                             || (_cfg.GraceMinutes > 0
                                 && (DateTime.UtcNow - kv.Value.At).TotalMinutes >= _cfg.GraceMinutes))
                .Select(kv => kv.Key).ToList();
            dead = _denied.Where(pid => !Native.IsProcessAlive(pid)).ToList();
            deadBlocked = _blockedWindows.Keys.Where(pid => !Native.IsProcessAlive(pid)).ToList();
            foreach (var k in expired) _grants.Remove(k);
            foreach (var p in dead) _denied.Remove(p);
            foreach (var p in deadBlocked) _blockedWindows.Remove(p);
        }
    }

    private void ProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (!Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd)) return;

        var info = Inspector.Inspect(hwnd);
        if (!info.Ok) return;
        if (info.Pid == _selfPid) return;
        if (Exclusions.IsExcluded(info.ExeName)) return;

        var rule = _rules.Match(info);
        if (rule == null) return;

        if (HasGrant(rule.Key, info.Pid)) return;

        bool holding;
        lock (_sync) holding = _prompting.Contains(info.Pid) || _denied.Contains(info.Pid);

        if (holding)
        {
            // 正在输入密码或已被拒绝：这个应用新冒出来的窗口也要立刻压下去
            HideAndDisable(info.Pid);
            return;
        }

        BeginBlock(rule, info);
    }

    private bool HasGrant(string key, uint pid)
    {
        lock (_sync)
        {
            var g = _grants.GetValueOrDefault(key);
            if (g == null) return false;
            if (g.Pid != pid) return false;   // 重新启动的程序（新进程）必须重新验证
            if (!Native.IsProcessAlive(g.Pid))
            {
                _grants.Remove(key);
                return false;
            }
            if (_cfg.GraceMinutes > 0 && (DateTime.UtcNow - g.At).TotalMinutes >= _cfg.GraceMinutes)
            {
                _grants.Remove(key);
                return false;
            }
            return true;
        }
    }

    private void BeginBlock(LockRule rule, WindowInfo info)
    {
        lock (_sync)
        {
            if (_prompting.Contains(info.Pid)) return;
            _prompting.Add(info.Pid);
        }

        var windows = Inspector.VisibleWindowsOfPid(info.Pid);
        if (windows.Count == 0 && Native.IsWindowVisible(info.Hwnd)) windows.Add(info.Hwnd);
        if (windows.Count == 0)
        {
            lock (_sync) _prompting.Remove(info.Pid);
            return;
        }

        // 连续压制几次，防止应用自己又把窗口弹回来
        for (var i = 0; i < 3; i++)
        {
            HideAndDisable(info.Pid);
            Thread.Sleep(40);
        }

        ConfigStore.Log($"hit: {rule.Display} ({rule.Key}) pid={info.Pid} windows={windows.Count}");
        try { _host.NotifyLocked(rule.Display); } catch { }
        _host.ShowLockPrompt(rule.Display, _cfg, ok => FinishBlock(rule, info, windows, ok));
    }

    private void FinishBlock(LockRule rule, WindowInfo info, List<IntPtr> windows, bool ok)
    {
        lock (_sync)
        {
            _prompting.Remove(info.Pid);
            if (ok) _grants[rule.Key] = new Grant { Pid = info.Pid, At = DateTime.UtcNow };
            else if (_cfg.FailAction == "hide") _denied.Add(info.Pid);
        }

        if (ok)
        {
            Unblock(info.Pid);
            ConfigStore.Log($"unlocked: {rule.Display}");
        }
        else if (_cfg.FailAction == "hide")
        {
            HideAndDisable(info.Pid);
            ConfigStore.Log($"denied(hide): {rule.Display}");
        }
        else
        {
            CloseApp(info.Pid, info.ExeName, windows);
            ConfigStore.Log($"denied(close): {rule.Display}");
        }

        _wake.Set();
    }

    /// <summary>隐藏并禁用该应用所有可见窗口；禁用后即使程序又把窗口显示出来也无法操作。</summary>
    private List<IntPtr> HideAndDisable(uint pid)
    {
        var touched = new List<IntPtr>();
        foreach (var h in Inspector.VisibleWindowsOfPid(pid))
        {
            Native.EnableWindow(h, false);
            Native.ShowWindow(h, Native.SW_HIDE);
            touched.Add(h);
        }

        if (touched.Count > 0)
        {
            lock (_sync)
            {
                var set = _blockedWindows.TryGetValue(pid, out var s)
                    ? s
                    : (_blockedWindows[pid] = new HashSet<IntPtr>());
                foreach (var h in touched) set.Add(h);
            }
        }
        return touched;
    }

    /// <summary>解锁：恢复被我们压制过的窗口并重新启用输入。</summary>
    private void Unblock(uint pid)
    {
        HashSet<IntPtr>? set;
        lock (_sync)
        {
            set = _blockedWindows.GetValueOrDefault(pid);
            _blockedWindows.Remove(pid);
        }
        if (set == null) return;

        IntPtr first = IntPtr.Zero;
        foreach (var h in set)
        {
            if (!Native.IsWindow(h)) continue;
            Native.EnableWindow(h, true);
            Native.ShowWindow(h, Native.SW_SHOW);
            Native.ShowWindow(h, Native.SW_RESTORE);
            if (first == IntPtr.Zero) first = h;
        }
        if (first != IntPtr.Zero) Native.ForceForeground(first);
    }

    private void UnblockAll()
    {
        List<uint> pids;
        lock (_sync) pids = _blockedWindows.Keys.ToList();
        foreach (var p in pids) Unblock(p);
    }

    private void CloseApp(uint pid, string exeName, List<IntPtr> windows)
    {
        var targets = windows.Count > 0 ? windows : Inspector.VisibleWindowsOfPid(pid);
        foreach (var h in targets)
        {
            if (Native.IsWindow(h)) Native.PostMessageW(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000 && Native.IsProcessAlive(pid)) Thread.Sleep(60);

        if (Native.IsProcessAlive(pid))
        {
            // 关不掉就继续压着，绝不还原
            HideAndDisable(pid);
            if (!Exclusions.IsHostProcess(exeName)) Native.KillProcess(pid);
        }
    }
}
