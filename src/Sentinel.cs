using System.Diagnostics;

namespace AppLock;

/// <summary>
/// 守护进程：主程序被意外结束（非正常退出）时把它重新拉起。
/// 正常“退出”会写 quit.flag，所以不会被拉起，避免打扰。
/// </summary>
internal static class Sentinel
{
    private const string MainMutexName = "AppLock_Main_Mutex_v1";
    private const string SentinelMutexName = "AppLock_Sentinel_Mutex_v1";

    public static void Run()
    {
        // 只允许一个守护进程
        var guard = new Mutex(true, SentinelMutexName, out var created);
        if (!created) return;

        var quitFlag = Path.Combine(ConfigStore.ConfigDir, "quit.flag");
        var lastLaunch = DateTime.UtcNow;
        var missingSince = (DateTime?)null;

        while (true)
        {
            try
            {
                if (File.Exists(quitFlag)) return;

                var alive = IsMainAlive();
                if (alive)
                {
                    missingSince = null;
                }
                else
                {
                    missingSince ??= DateTime.UtcNow;
                    if ((DateTime.UtcNow - missingSince.Value).TotalSeconds > 5
                        && (DateTime.UtcNow - lastLaunch).TotalSeconds > 30)
                    {
                        lastLaunch = DateTime.UtcNow;
                        TryRelaunch();
                        missingSince = null;
                    }
                }
            }
            catch
            {
                // ignore
            }

            Thread.Sleep(3000);
        }
    }

    private static bool IsMainAlive()
    {
        try
        {
            using var m = Mutex.OpenExisting(MainMutexName);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryRelaunch()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = AutoStart.ExePath,
                Arguments = "--startup",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
        }
        catch
        {
            // ignore
        }
    }
}
