using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WslManager.Wsl;

internal sealed record CommandResult(int ExitCode, string Output, string Error)
{
    internal void EnsureSuccess()
    {
        if (ExitCode != 0)
            throw new InvalidOperationException($"WSL 返回 {ExitCode}：{(string.IsNullOrWhiteSpace(Error) ? Output : Error).Trim()}");
    }
}

internal interface IWslClient
{
    Task<CommandResult> RunAsync(params string[] arguments);
    Task<CommandResult> RunAsync(TimeSpan? timeout, CancellationToken cancellationToken, params string[] arguments) =>
        RunAsync(arguments);
}

internal sealed class WslClient : IWslClient
{
    internal static string Executable => Path.Combine(Environment.SystemDirectory, "wsl.exe");

    internal static ProcessStartInfo Hidden(params string[] arguments)
    {
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    internal static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).TrimStart('\ufeff');
        if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2).TrimStart('\ufeff');
        int zeros = 0;
        for (int i = 1; i < bytes.Length; i += 2) if (bytes[i] == 0) zeros++;
        // The WSL listing uses UTF-16LE even when a distribution name contains only CJK characters.
        if (bytes.Length % 2 == 0 && zeros > 0)
            return Encoding.Unicode.GetString(bytes).TrimStart('\ufeff');
        return Encoding.UTF8.GetString(bytes).TrimStart('\ufeff');
    }

    public Task<CommandResult> RunAsync(params string[] arguments) =>
        RunAsync(TimeSpan.FromSeconds(25), CancellationToken.None, arguments);

    public async Task<CommandResult> RunAsync(TimeSpan? timeout, CancellationToken cancellationToken, params string[] arguments)
    {
        using var process = Process.Start(Hidden(arguments)) ?? throw new InvalidOperationException("无法启动 WSL。");
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        Task readOut = process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        Task readErr = process.StandardError.BaseStream.CopyToAsync(error, cancellationToken);
        using var linked = timeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeout.HasValue) linked!.CancelAfter(timeout.Value);
        CancellationToken waitToken = linked?.Token ?? cancellationToken;
        try { await process.WaitForExitAsync(waitToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited) process.Kill();
            throw new TimeoutException("WSL 命令超时，请刷新状态后重试。");
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw;
        }
        await Task.WhenAll(readOut, readErr).ConfigureAwait(false);
        return new CommandResult(process.ExitCode, Decode(output.ToArray()), Decode(error.ToArray()));
    }
}
