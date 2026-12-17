using System;
using System.Threading;
using System.Windows;
using WslManager.UI;
using WslManager.Wsl;

namespace WslManager;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--keepalive") return KeepAlive.Run(args[1]);
        if (args.Length != 0) return 2;
        using var mutex = new Mutex(false, @"Local\WslManager.Desktop");
        bool owner;
        try { owner = mutex.WaitOne(0); } catch (AbandonedMutexException) { owner = true; }
        if (!owner)
        {
            MessageBox.Show("管理器已经运行，请从系统托盘打开。", "WSL Manager");
            return 0;
        }
        try
        {
            Settings settings;
            string? error = null;
            try { Settings.ClearLegacyStartup(); }
            catch (Exception ex) { error = "清理旧版登录启动项失败：" + ex.Message; }
            try { settings = Settings.Load(); }
            catch (Exception ex) { settings = new Settings(); error = "设置读取失败：" + ex.Message; }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var dashboard = new Dashboard(settings, error);
            app.Run(dashboard);
            return 0;
        }
        catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message, "WSL Manager"); return 1; }
        finally { mutex.ReleaseMutex(); }
    }
}
