using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace AppLock;

public sealed class StartAppInfo
{
    public string Name { get; init; } = "";
    public string Target { get; init; } = "";
    public string Source { get; init; } = "";
    public bool IsUwp => Target.Contains('!');
}

/// <summary>
/// 读取本机应用清单。多路来源合并，尽量不依赖命令行：
/// 1) shell:AppsFolder（UWP 的 AUMID + 部分 Win32 应用的入口）
/// 2) 开始菜单里的快捷方式（解析 .lnk 拿到真实 exe 路径）
/// 3) 注册表卸载项（DisplayIcon 指向 exe 的桌面程序）
/// 4) 以上都失败时，退回 PowerShell Get-StartApps（用 JSON 传数据，避免中文被吞）
/// </summary>
public static class AppCatalog
{
    public static List<StartAppInfo> GetInstalledApps()
    {
        var raw = new List<StartAppInfo>();
        SafeRun(() => AddAppsFolder(raw), "AppsFolder");
        SafeRun(() => AddStartMenuShortcuts(raw), "StartMenu");
        SafeRun(() => AddRegistryUninstall(raw), "Registry");
        if (raw.Count == 0) SafeRun(() => AddPowerShellStartApps(raw), "PowerShell");
        return Normalize(raw);
    }

    private static void SafeRun(Action action, string tag)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            ConfigStore.Log($"enumerate {tag} failed: {ex.Message}");
        }
    }

    // ---------------- 1) shell:AppsFolder ----------------

    private static void AddAppsFolder(List<StartAppInfo> list)
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType == null) return;

        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell == null) return;
            dynamic sh = shell;
            dynamic? folder = sh.NameSpace("shell:AppsFolder");
            if (folder == null) return;

            dynamic items = folder.Items();
            var count = Convert.ToInt32(items.Count);
            for (var i = 0; i < count; i++)
            {
                try
                {
                    dynamic item = items.Item(i);
                    var name = (Convert.ToString(item.Name) ?? "").Trim();
                    var path = (Convert.ToString(item.Path) ?? "").Trim();
                    if (name.Length == 0 || path.Length == 0) continue;

                    if (path.Contains('!'))
                    {
                        list.Add(new StartAppInfo { Name = name, Target = path, Source = "UWP" });
                    }
                    else if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        var target = ResolveShortcutPath(path);
                        if (target != null)
                            list.Add(new StartAppInfo { Name = name, Target = target, Source = "开始菜单" });
                    }
                    else if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(new StartAppInfo { Name = name, Target = path, Source = "开始菜单" });
                    }
                }
                catch
                {
                    // 单个项目读失败就跳过
                }
            }
        }
        finally
        {
            if (shell is IDisposable d)
            {
                try { d.Dispose(); } catch { }
            }
        }
    }

    // ---------------- 2) 开始菜单快捷方式 ----------------

    private static void AddStartMenuShortcuts(List<StartAppInfo> list)
    {
        var dirs = new List<string>();
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
        if (common.Length > 0) dirs.Add(Path.Combine(common, "Programs"));
        if (user.Length > 0) dirs.Add(Path.Combine(user, "Programs"));

        object? wsh = null;
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t != null) wsh = Activator.CreateInstance(t);
        }
        catch
        {
            wsh = null;
        }

        try
        {
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                string[] files;
                try
                {
                    files = Directory.GetFiles(dir, "*.lnk", SearchOption.AllDirectories);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    var target = ResolveShortcut(wsh, file);
                    if (target == null) continue;
                    list.Add(new StartAppInfo
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        Target = target,
                        Source = "开始菜单"
                    });
                }
            }
        }
        finally
        {
            if (wsh is IDisposable d)
            {
                try { d.Dispose(); } catch { }
            }
        }
    }

    private static string? ResolveShortcutPath(string lnkPath)
    {
        object? wsh = null;
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            wsh = Activator.CreateInstance(t);
            return ResolveShortcut(wsh, lnkPath);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (wsh is IDisposable d)
            {
                try { d.Dispose(); } catch { }
            }
        }
    }

    private static string? ResolveShortcut(object? wsh, string lnkPath)
    {
        if (wsh == null) return null;
        try
        {
            dynamic w = wsh;
            dynamic sc = w.CreateShortcut(lnkPath);
            var target = (Convert.ToString(sc.TargetPath) ?? "").Trim();
            if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(target) ? target : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------------- 3) 注册表已安装程序 ----------------

    private static void AddRegistryUninstall(List<StartAppInfo> list)
    {
        var subPaths = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var path in subPaths)
            {
                RegistryKey? root = null;
                try
                {
                    root = hive.OpenSubKey(path);
                    if (root == null) continue;
                    foreach (var sub in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var key = root.OpenSubKey(sub);
                            if (key == null) continue;
                            var systemComponent = key.GetValue("SystemComponent");
                            if (systemComponent != null && Convert.ToInt32(systemComponent) == 1) continue;

                            var name = (key.GetValue("DisplayName") as string ?? "").Trim();
                            var icon = key.GetValue("DisplayIcon") as string;
                            if (name.Length == 0 || string.IsNullOrWhiteSpace(icon)) continue;

                            var exe = ParseIconPath(icon!);
                            if (exe == null) continue;
                            list.Add(new StartAppInfo { Name = name, Target = exe, Source = "已安装" });
                        }
                        catch
                        {
                            // 跳过异常项
                        }
                    }
                }
                catch
                {
                    // 没有访问权限的键直接跳过
                }
                finally
                {
                    root?.Dispose();
                }
            }
        }
    }

    private static string? ParseIconPath(string icon)
    {
        var s = icon.Trim();
        if (s.StartsWith("\"", StringComparison.Ordinal))
        {
            var end = s.IndexOf('"', 1);
            s = end > 0 ? s[1..end] : s.Trim('"');
        }
        else
        {
            var comma = s.LastIndexOf(',');
            if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out _))
                s = s[..comma];
        }

        s = s.Trim();
        if (!s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(s) ? s : null;
    }

    // ---------------- 4) PowerShell 兜底 ----------------

    private static void AddPowerShellStartApps(List<StartAppInfo> list)
    {
        var script = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " +
                     "Get-StartApps | Select-Object Name,AppID | ConvertTo-Json -Compress";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var p = Process.Start(psi);
        if (p == null) return;
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        if (stdout.Trim().Length == 0) return;

        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in root.EnumerateArray()) AddPwshItem(list, el);
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            AddPwshItem(list, root);
        }
    }

    private static void AddPwshItem(List<StartAppInfo> list, JsonElement el)
    {
        try
        {
            var name = el.GetProperty("Name").GetString() ?? "";
            var id = el.GetProperty("AppID").GetString() ?? "";
            if (name.Length == 0 || id.Length == 0) return;
            if (id.Contains('!') || id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                list.Add(new StartAppInfo { Name = name, Target = id, Source = "开始菜单" });
        }
        catch
        {
            // 跳过
        }
    }

    // ---------------- 归一化 ----------------

    private static readonly string[] NoisePrefixes =
    {
        "unins", "uninstall", "setup", "msiexec", "update.exe", "vcamp", "dotnetfx"
    };

    private static bool IsNoise(string exeName)
    {
        foreach (var pfx in NoisePrefixes)
            if (exeName.StartsWith(pfx, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static List<StartAppInfo> Normalize(List<StartAppInfo> raw)
    {
        var map = new Dictionary<string, StartAppInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var a in raw)
        {
            var target = (a.Target ?? "").Trim();
            if (target.Length == 0) continue;

            string key;
            if (target.Contains('!'))
            {
                key = "uwp:" + target.ToLowerInvariant();
            }
            else
            {
                if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                var exe = LockRule.FileNameOf(target).ToLowerInvariant();
                if (exe.Length == 0 || Exclusions.IsExcluded(exe) || IsNoise(exe)) continue;
                key = "exe:" + exe;      // 同一个 exe 只留一项，避免列表重复
            }

            var display = (a.Name ?? "").Trim();
            if (display.Length == 0) display = LockRule.FileNameOf(target);

            if (!map.ContainsKey(key))
                map[key] = new StartAppInfo { Name = display, Target = target, Source = a.Source };
        }

        var list = map.Values.ToList();
        list.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    // ---------------- 正在运行 ----------------

    public static List<StartAppInfo> GetRunningApps()
    {
        var map = new Dictionary<string, StartAppInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                if (p.Id == Environment.ProcessId) continue;
                var path = Native.GetProcessImagePath((uint)p.Id);
                var exe = path != null ? Path.GetFileName(path) : p.ProcessName + ".exe";
                if (Exclusions.IsExcluded(exe)) continue;
                var key = (path ?? exe).ToLowerInvariant();
                if (map.ContainsKey(key)) continue;
                map[key] = new StartAppInfo
                {
                    Name = exe,
                    Target = path ?? exe,
                    Source = "运行中"
                };
            }
            catch
            {
                // 忽略无权限的进程
            }
        }

        var list = map.Values.ToList();
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }
}
