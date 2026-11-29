using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppLock;

/// <summary>一条锁定规则：桌面 exe 或 UWP(打包) 应用。</summary>
public sealed class LockRule
{
    /// <summary>"exe" 或 "uwp"</summary>
    public string Kind { get; set; } = "exe";
    public string Display { get; set; } = "";
    /// <summary>exe 规则=完整路径；uwp 规则=AUMID</summary>
    public string Target { get; set; } = "";
    /// <summary>小写 exe 文件名（exe 规则）</summary>
    public string ExeName { get; set; } = "";
    public string Aumid { get; set; } = "";
    /// <summary>UWP 包家族名（AUMID 中 "!" 之前部分）</summary>
    public string Family { get; set; } = "";

    public string Key => Kind == "uwp" ? "uwp:" + Aumid : "exe:" + ExeName;

    public string TypeText => Kind == "uwp" ? "UWP" : "EXE";

    public static LockRule FromExe(string path)
    {
        var name = FileNameOf(path);
        if (string.IsNullOrWhiteSpace(name)) name = path;
        var dot = name.LastIndexOf('.');
        var r = new LockRule
        {
            Kind = "exe",
            Target = path,
            ExeName = name.ToLowerInvariant()
        };
        r.Display = dot > 0 ? name[..dot] : name;
        return r;
    }

    /// <summary>取文件名（同时兼容 \ 和 / 分隔符）。</summary>
    public static string FileNameOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        return i >= 0 ? path[(i + 1)..] : path;
    }

    public static LockRule FromAumid(string aumid, string? display)
    {
        var idx = aumid.IndexOf('!');
        var family = idx > 0 ? aumid[..idx] : aumid;
        var r = new LockRule
        {
            Kind = "uwp",
            Target = aumid,
            Aumid = aumid,
            Family = family
        };
        r.Display = string.IsNullOrWhiteSpace(display) ? aumid : display!;
        return r;
    }
}

public sealed class AppConfig
{
    /// <summary>"none" | "custom" | "windows"</summary>
    public string AuthMode { get; set; } = "none";

    public string PwdSalt { get; set; } = "";
    public string PwdHash { get; set; } = "";
    public int Iterations { get; set; } = 210000;

    public string Q1 { get; set; } = "";
    public string Q1Salt { get; set; } = "";
    public string Q1Hash { get; set; } = "";

    public string Q2 { get; set; } = "";
    public string Q2Salt { get; set; } = "";
    public string Q2Hash { get; set; } = "";

    public List<LockRule> Rules { get; set; } = new();

    public bool AutoStart { get; set; }
    /// <summary>"close" 关闭程序 | "hide" 仅隐藏窗口</summary>
    public string FailAction { get; set; } = "close";
    /// <summary>解锁后保持分钟数，0 = 直到该程序退出</summary>
    public int GraceMinutes { get; set; }
    public bool Sentinel { get; set; } = true;

    /// <summary>1.x 配置迁移标记：首次运行时把守护进程默认打开，之后尊重用户选择。</summary>
    public bool SentinelMigrated { get; set; }

    public bool HasCredential => AuthMode == "custom" && PwdHash.Length > 0 || AuthMode == "windows";

    public bool HasRecovery => Q1Hash.Length > 0 && Q2Hash.Length > 0;

    public bool Check(string password)
    {
        if (AuthMode == "windows") return Native.VerifyWindowsPassword(password);
        if (AuthMode == "custom") return Secrets.Verify(password, PwdSalt, PwdHash, Iterations);
        return true;
    }

    public void SetPassword(string password)
    {
        var h = Secrets.Hash(password, Iterations);
        PwdSalt = h.Salt;
        PwdHash = h.Hash;
        AuthMode = "custom";
    }

    public void SetAnswers(string q1, string a1, string q2, string a2)
    {
        Q1 = q1.Trim();
        Q2 = q2.Trim();
        var h1 = Secrets.Hash(Secrets.NormalizeAnswer(a1), Iterations);
        Q1Salt = h1.Salt;
        Q1Hash = h1.Hash;
        var h2 = Secrets.Hash(Secrets.NormalizeAnswer(a2), Iterations);
        Q2Salt = h2.Salt;
        Q2Hash = h2.Hash;
    }

    public bool CheckAnswers(string a1, string a2)
    {
        if (!HasRecovery) return false;
        return Secrets.Verify(Secrets.NormalizeAnswer(a1), Q1Salt, Q1Hash, Iterations)
            && Secrets.Verify(Secrets.NormalizeAnswer(a2), Q2Salt, Q2Hash, Iterations);
    }

    public AppConfig Clone()
    {
        var json = JsonSerializer.Serialize(this);
        return JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
    }
}

public static class Secrets
{
    public static string NormalizeAnswer(string s) => (s ?? string.Empty).Trim().ToLowerInvariant();

    public static (string Salt, string Hash) Hash(string text, int iterations)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(text, salt, iterations, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    public static bool Verify(string text, string saltB64, string hashB64, int iterations)
    {
        if (string.IsNullOrEmpty(saltB64) || string.IsNullOrEmpty(hashB64)) return false;
        try
        {
            var salt = Convert.FromBase64String(saltB64);
            var expected = Convert.FromBase64String(hashB64);
            var actual = Rfc2898DeriveBytes.Pbkdf2(text, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }
}

public static class ConfigStore
{
    public static string ConfigDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppLock");

    public static string ConfigPath => Path.Combine(ConfigDir, "config.json");
    public static string LogPath => Path.Combine(ConfigDir, "applock.log");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                {
                    if (!cfg.SentinelMigrated)
                    {
                        cfg.Sentinel = true;
                        cfg.SentinelMigrated = true;
                    }
                    return cfg;
                }
            }
        }
        catch (Exception ex)
        {
            Log("load config failed: " + ex.Message);
        }
        return new AppConfig();
    }

    public static void Save(AppConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Log("save config failed: " + ex.Message);
        }
    }

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}";
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
                File.Delete(LogPath);
            File.AppendAllText(LogPath, line, Encoding.UTF8);
        }
        catch
        {
            // ignore
        }
    }
}

public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AppLock";

    public static string ExePath => Environment.ProcessPath
        ?? Path.Combine(AppContext.BaseDirectory, "AppLock.exe");

    public static bool IsEnabled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string s && s.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            if (enabled) key.SetValue(ValueName, $"\"{ExePath}\" --startup");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("autostart failed: " + ex.Message);
        }
    }
}
