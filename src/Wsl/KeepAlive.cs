using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WslManager.Wsl;

internal interface IKeepAlive
{
    bool IsActive(string name);
    bool IsPresent(string name);
    void Launch(string name);
}

internal sealed class KeepAlive : IKeepAlive
{
    private static string Token(string name) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        WindowsIdentity.GetCurrent().User!.Value + "\n" + name.ToUpperInvariant())));
    private static string MutexName(string name) => @"Local\WslManager.KeepAlive." + Token(name);
    private static string ReadyName(string name) => MutexName(name) + ".Ready";

    public bool IsActive(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(ReadyName(name), out var ready)) return false;
        using (ready) return ready.WaitOne(0);
    }

    public bool IsPresent(string name)
    {
        if (!Mutex.TryOpenExisting(MutexName(name), out var mutex)) return false;
        using (mutex)
        {
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) return true;
            mutex.ReleaseMutex();
            return false;
        }
    }

    public void Launch(string name)
    {
        if (IsActive(name)) return;
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--keepalive");
        info.ArgumentList.Add(name);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法创建后台常驻进程。");
    }

    internal static int Run(string name)
    {
        using var mutex = new Mutex(false, MutexName(name));
        bool owner;
        try { owner = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owner = true; }
        if (!owner) return 0;
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyName(name));
        ready.Reset();
        try
        {
            using var process = Process.Start(WslClient.Hidden("--distribution", name, "--exec", "/bin/sleep", "infinity"))
                ?? throw new InvalidOperationException("无法启动 WSL 常驻命令。");
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(750)) ready.Set();
            process.WaitForExit();
            Task.WaitAll(output, error);
            ready.Reset();
            if (process.ExitCode != 0)
                new OperationLog().Write(name, $"常驻会话退出 ({process.ExitCode})：{error.Result.Trim()}");
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            new OperationLog().Write(name, "常驻会话异常：" + ex.Message);
            return 1;
        }
        finally { ready.Reset(); mutex.ReleaseMutex(); }
    }
}
