using System.Windows.Forms;

namespace AppLock;

internal static class Program
{
    private static Mutex? _mutex;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(a => a.Equals("--sentinel", StringComparison.OrdinalIgnoreCase)))
        {
            Sentinel.Run();
            return;
        }

        // 单实例：再次双击 exe 只是打开已有实例的设置窗口
        _mutex = new Mutex(true, "AppLock_Main_Mutex_v1", out var created);
        if (!created)
        {
            try
            {
                EventWaitHandle.OpenExisting("AppLock_ShowSettings").Set();
            }
            catch
            {
                // ignore
            }
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        AppDomain.CurrentDomain.UnhandledException += (_, e) => ConfigStore.Log("Unhandled: " + e.ExceptionObject);
        Application.ThreadException += (_, e) => ConfigStore.Log("ThreadException: " + e.Exception);

        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        var startHidden = args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        var ctx = new TrayContext(startHidden);
        Application.Run(ctx);

        GC.KeepAlive(_mutex);
    }
}
