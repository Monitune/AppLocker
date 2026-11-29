using System.Text;

namespace AppLock;

public sealed class WindowInfo
{
    public IntPtr Hwnd { get; set; }
    public uint Pid { get; set; }            // 真正的应用进程（UWP 已解析到内部 CoreWindow）
    public uint FramePid { get; set; }       // 顶层窗口所属进程
    public string ClassName { get; set; } = "";
    public string Title { get; set; } = "";
    public string ExeName { get; set; } = "";   // 小写
    public string ExePath { get; set; } = "";
    public string Aumid { get; set; } = "";
    public string Family { get; set; } = "";
    public bool Ok { get; set; }
}

public static class Inspector
{
    /// <summary>解析一个顶层窗口：得到它真正属于哪个应用（处理 UWP 的 ApplicationFrameHost 宿主）。</summary>
    public static WindowInfo Inspect(IntPtr hwnd)
    {
        var info = new WindowInfo { Hwnd = hwnd };

        uint pid = 0;
        Native.GetWindowThreadProcessId(hwnd, out pid);
        info.Pid = pid;
        info.FramePid = pid;

        var cls = new StringBuilder(256);
        Native.GetClassName(hwnd, cls, 256);
        info.ClassName = cls.ToString();

        if (Native.GetWindowTextLengthW(hwnd) > 0)
        {
            var t = new StringBuilder(512);
            Native.GetWindowTextW(hwnd, t, 512);
            info.Title = t.ToString();
        }

        // UWP：顶层 "ApplicationFrameWindow" 由 ApplicationFrameHost 托管，
        // 真正的应用进程是它内部 "Windows.UI.Core.CoreWindow" 的宿主进程。
        if (info.ClassName == "ApplicationFrameWindow")
        {
            var core = Native.FindWindowExW(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core != IntPtr.Zero)
            {
                uint corePid = 0;
                Native.GetWindowThreadProcessId(core, out corePid);
                if (corePid != 0) info.Pid = corePid;
            }
        }

        var path = Native.GetProcessImagePath(info.Pid);
        if (!string.IsNullOrEmpty(path))
        {
            info.ExePath = path!;
            info.ExeName = Path.GetFileName(path!).ToLowerInvariant();
        }

        var aumid = Native.GetProcessAumid(info.Pid);
        if (!string.IsNullOrEmpty(aumid))
        {
            info.Aumid = aumid!;
            var idx = aumid!.IndexOf('!');
            info.Family = idx > 0 ? aumid![..idx] : aumid!;
        }

        info.Ok = info.Pid != 0 && (info.ExeName.Length > 0 || info.Aumid.Length > 0);
        return info;
    }

    /// <summary>枚举某个应用进程所有可见顶层窗口（UWP 会映射到它的 Frame 窗口）。</summary>
    public static List<IntPtr> VisibleWindowsOfPid(uint pid)
    {
        var list = new List<IntPtr>();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            uint p = 0;
            Native.GetWindowThreadProcessId(h, out p);
            if (p == pid)
            {
                list.Add(h);
                return true;
            }
            var cls = new StringBuilder(64);
            Native.GetClassName(h, cls, 64);
            if (cls.ToString() == "ApplicationFrameWindow")
            {
                var core = Native.FindWindowExW(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (core != IntPtr.Zero)
                {
                    uint cp = 0;
                    Native.GetWindowThreadProcessId(core, out cp);
                    if (cp == pid) list.Add(h);
                }
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}

/// <summary>永远不允许锁定的系统进程（否则会破坏桌面/开始菜单/锁屏本身）。</summary>
public static class Exclusions
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "csrss.exe", "winlogon.exe", "wininit.exe", "dwm.exe", "smss.exe",
        "services.exe", "lsass.exe", "svchost.exe", "sihost.exe", "taskhostw.exe", "ctfmon.exe",
        "conhost.exe", "applicationframehost.exe", "runtimebroker.exe", "textinputhost.exe",
        "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchhost.exe", "searchapp.exe",
        "lockapp.exe", "logonui.exe", "userinit.exe", "fontdrvhost.exe", "msmpeng.exe",
        "securityhealthservice.exe", "securityhealthsystray.exe", "applock.exe",
        "widgets.exe", "widgetservice.exe", "systemsettings.exe", "backgroundtaskhost.exe"
    };

    private static readonly HashSet<string> HostProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "applicationframehost.exe", "runtimebroker.exe", "dllhost.exe", "svchost.exe",
        "sihost.exe", "explorer.exe", "wudfhost.exe", "searchhost.exe"
    };

    public static bool IsExcluded(string exeName) => exeName.Length > 0 && Names.Contains(exeName);

    /// <summary>共享宿主进程不能杀，只能关窗口。</summary>
    public static bool IsHostProcess(string exeName) => exeName.Length > 0 && HostProcesses.Contains(exeName);

    public static string? RejectReason(string exeName)
    {
        if (!IsExcluded(exeName)) return null;
        return $"“{exeName}”是系统进程，锁定它会导致桌面或系统界面异常，已禁止。";
    }
}

/// <summary>规则索引（快速匹配）。</summary>
public sealed class RuleSet
{
    private readonly Dictionary<string, LockRule> _byAumid = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LockRule> _byFamily = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LockRule> _byExe = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LockRule> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public RuleSet(IEnumerable<LockRule>? rules)
    {
        foreach (var r in rules ?? Enumerable.Empty<LockRule>())
        {
            if (r.Kind == "uwp")
            {
                if (r.Aumid.Length > 0) _byAumid.TryAdd(r.Aumid, r);
                if (r.Family.Length > 0) _byFamily.TryAdd(r.Family, r);
            }
            else
            {
                if (r.ExeName.Length > 0) _byExe.TryAdd(r.ExeName, r);
                if (r.Target.Length > 0) _byPath.TryAdd(r.Target, r);
            }
        }
    }

    public int Count => _byExe.Count + _byAumid.Count;

    public LockRule? Match(WindowInfo w)
    {
        if (w.Aumid.Length > 0)
        {
            var r = _byAumid.GetValueOrDefault(w.Aumid);
            if (r != null) return r;
            if (w.Family.Length > 0)
            {
                var r2 = _byFamily.GetValueOrDefault(w.Family);
                if (r2 != null) return r2;
            }
        }
        if (w.ExeName.Length > 0)
        {
            var r = _byExe.GetValueOrDefault(w.ExeName);
            if (r != null) return r;
            if (w.ExePath.Length > 0)
            {
                var r2 = _byPath.GetValueOrDefault(w.ExePath);
                if (r2 != null) return r2;
            }
        }
        return null;
    }
}
