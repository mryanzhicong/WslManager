using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WslManager.Wsl;

internal sealed class Engine(IWslClient client, Discovery discovery, IKeepAlive keepAlive, ITerminal terminal, OperationLog log)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (Distribution Item, StartMode Mode)> started = new(StringComparer.OrdinalIgnoreCase);
    private readonly DistributionAccess access = new(client);
    private static string Label(Operation operation) => operation switch
    {
        Operation.Start => "启动", Operation.Stop => "停止", Operation.Restart => "重启", Operation.Terminal => "打开终端",
        Operation.Folder => "打开文件夹", Operation.CopyIp => "读取 IP", Operation.Installation => "打开安装位置", _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private async Task<Distribution> Find(string name) => (await discovery.QueryAsync().ConfigureAwait(false))
        .FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException("发行版已不存在：" + name);

    private async Task WaitFor(string name, DistributionState target, bool requireKeepAlive = false)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        do
        {
            var current = await Find(name).ConfigureAwait(false);
            if (current.State == target && (!requireKeepAlive || keepAlive.IsActive(name))) return;
            await Task.Delay(350).ConfigureAwait(false);
        } while (DateTime.UtcNow < deadline);
        throw new TimeoutException("未能确认目标发行版已达到预期状态，请查看日志并刷新。");
    }

    private async Task Start(string name, StartMode mode)
    {
        if (mode == StartMode.Background)
        {
            keepAlive.Launch(name);
            await WaitFor(name, DistributionState.Running, true).ConfigureAwait(false);
        }
        else
        {
            terminal.Open(name);
            await WaitFor(name, DistributionState.Running).ConfigureAwait(false);
        }
    }

    private async Task Stop(string name)
    {
        if ((await Find(name).ConfigureAwait(false)).State != DistributionState.Stopped)
        {
            var result = await client.RunAsync("--terminate", name).ConfigureAwait(false);
            result.EnsureSuccess();
            await WaitFor(name, DistributionState.Stopped).ConfigureAwait(false);
        }
        // The helper holds its mutex until it finishes its exit cleanup.
        for (int i = 0; i < 50 && keepAlive.IsPresent(name); i++) await Task.Delay(100).ConfigureAwait(false);
        if (keepAlive.IsPresent(name)) throw new InvalidOperationException("发行版已停止，但常驻进程尚未退出，请稍后重试。");
    }

    private static bool SameRegistration(Distribution previous, Distribution current) =>
        previous.RegistrationId == null || current.RegistrationId == null || previous.RegistrationId == current.RegistrationId;

    internal bool StartedInTerminal(Distribution distribution) =>
        distribution.State == DistributionState.Running &&
        started.TryGetValue(distribution.Name, out var owner) &&
        SameRegistration(owner.Item, distribution) && owner.Mode == StartMode.Terminal;

    internal void Observe(IReadOnlyList<Distribution> distributions)
    {
        foreach (var entry in started)
        {
            if (locks.TryGetValue(entry.Key, out var gate) && gate.CurrentCount == 0) continue;
            var current = distributions.FirstOrDefault(d => string.Equals(d.Name, entry.Key, StringComparison.OrdinalIgnoreCase));
            if (current == null || !SameRegistration(entry.Value.Item, current) ||
                (current.State == DistributionState.Stopped && !keepAlive.IsPresent(entry.Key)))
                started.TryRemove(entry.Key, out _);
        }
    }

    internal async Task<IReadOnlyList<Distribution>> ManagedForExit()
    {
        var distributions = await discovery.QueryAsync().ConfigureAwait(false);
        Observe(distributions);
        return distributions.Where(d => keepAlive.IsPresent(d.Name) ||
            (d.State == DistributionState.Running && started.TryGetValue(d.Name, out var owner) && SameRegistration(owner.Item, d))).ToArray();
    }

    internal async Task<string?> Execute(string name, Operation operation, StartMode mode)
    {
        string label = Label(operation);
        var gate = locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0).ConfigureAwait(false)) throw new InvalidOperationException("该发行版正在执行其他操作。");
        try
        {
            var current = await Find(name).ConfigureAwait(false);
            if (operation == Operation.Start && mode == StartMode.Background && current.State == DistributionState.Running && !keepAlive.IsActive(name))
                label = "转为常驻";
            if (operation is Operation.Terminal or Operation.Folder or Operation.CopyIp && current.State != DistributionState.Running)
                throw new InvalidOperationException("发行版尚未启动，请先启动后再执行此操作。");
            string? result = null;
            log.Write(name, "开始" + label);
            switch (operation)
            {
                case Operation.Start:
                    if (current.State == DistributionState.Stopped) started[name] = (current, mode);
                    await Start(name, mode).ConfigureAwait(false);
                    started[name] = (current, mode);
                    break;
                case Operation.Stop:
                    await Stop(name).ConfigureAwait(false);
                    started.TryRemove(name, out _);
                    break;
                case Operation.Restart:
                    await Stop(name).ConfigureAwait(false);
                    started[name] = (current, mode);
                    await Start(name, mode).ConfigureAwait(false);
                    break;
                case Operation.Terminal: terminal.Open(name); break;
                case Operation.Folder: DistributionAccess.OpenFolder(name); break;
                case Operation.Installation: DistributionAccess.OpenInstallationFolder(current); break;
                case Operation.CopyIp: result = await access.ReadAddress(name).ConfigureAwait(false); break;
            }
            log.Write(name, label + "成功");
            return result;
        }
        catch (Exception ex) { log.Write(name, label + "失败：" + ex.Message); throw; }
        finally { gate.Release(); }
    }

    internal async Task<long?> ExportAsync(string name, string destinationPath, CancellationToken cancellationToken = default)
    {
        var gate = locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("该发行版正在执行其他操作。");
        try
        {
            var current = await Find(name).ConfigureAwait(false);
            string[] arguments = DistributionTransfer.BuildExportArguments(name, destinationPath, current.Version);
            string? directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            log.Write(name, "开始导出：" + destinationPath);
            if (current.State != DistributionState.Stopped)
            {
                await Stop(name).ConfigureAwait(false);
                started.TryRemove(name, out _);
            }
            var result = await client.RunAsync(null, cancellationToken, arguments).ConfigureAwait(false);
            result.EnsureSuccess();
            long? size = File.Exists(destinationPath) ? new FileInfo(destinationPath).Length : null;
            string detail = size is long bytes ? $"{destinationPath}（{DistributionTransfer.FormatBytes(bytes)}）" : destinationPath;
            log.Write(name, "导出成功：" + detail);
            return size;
        }
        catch (Exception ex) { log.Write(name, "导出失败：" + ex.Message); throw; }
        finally { gate.Release(); }
    }

    internal async Task<(long? BeforeBytes, long? AfterBytes)> CompactAsync(string name, CancellationToken cancellationToken = default)
    {
        var gate = locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("该发行版正在执行其他操作。");
        try
        {
            var current = await Find(name).ConfigureAwait(false);
            string[] arguments = DistributionTransfer.BuildCompactArguments(name, current.Version);
            long? before = DistributionAccess.TryReadDiskSize(current);
            log.Write(name, "开始压缩磁盘");
            if (current.State != DistributionState.Stopped)
            {
                await Stop(name).ConfigureAwait(false);
                started.TryRemove(name, out _);
            }
            var result = await client.RunAsync(null, cancellationToken, arguments).ConfigureAwait(false);
            result.EnsureSuccess();
            long? after = DistributionAccess.TryReadDiskSize(current);
            log.Write(name, "压缩磁盘成功：" + DistributionTransfer.FormatCompactSummary(before, after));
            return (before, after);
        }
        catch (Exception ex) { log.Write(name, "压缩磁盘失败：" + ex.Message); throw; }
        finally { gate.Release(); }
    }

    internal async Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        var gate = locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("该发行版正在执行其他操作。");
        try
        {
            var current = await Find(name).ConfigureAwait(false);
            log.Write(name, "开始删除");
            if (current.State != DistributionState.Stopped)
            {
                await Stop(name).ConfigureAwait(false);
                started.TryRemove(name, out _);
            }
            var result = await client.RunAsync(null, cancellationToken, "--unregister", name).ConfigureAwait(false);
            result.EnsureSuccess();
            started.TryRemove(name, out _);
            log.Write(name, "删除成功");
        }
        catch (Exception ex) { log.Write(name, "删除失败：" + ex.Message); throw; }
        finally { gate.Release(); }
    }

    internal async Task ImportAsync(string name, string installDirectory, string sourceFilePath, CancellationToken cancellationToken = default)
    {
        string targetName = name.Trim();
        string targetDir = installDirectory.Trim();
        string source = sourceFilePath.Trim();
        if (!File.Exists(source)) throw new FileNotFoundException("找不到指定的备份文件：" + source, source);
        if (DistributionTransfer.ValidateImportTarget(targetDir) is string dirError)
            throw new InvalidOperationException(dirError);
        var existing = await discovery.QueryAsync().ConfigureAwait(false);
        if (DistributionTransfer.ValidateDistributionName(targetName, existing.Select(d => d.Name)) is string nameError)
            throw new InvalidOperationException(nameError);

        var gate = locks.GetOrAdd(targetName, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("该发行版正在执行其他操作。");
        bool createdDir = !Directory.Exists(targetDir);
        try
        {
            Directory.CreateDirectory(targetDir);
            string[] arguments = DistributionTransfer.BuildImportArguments(targetName, targetDir, source);
            log.Write(targetName, $"开始导入：{source} -> {targetDir}");
            var result = await client.RunAsync(null, cancellationToken, arguments).ConfigureAwait(false);
            result.EnsureSuccess();
            log.Write(targetName, "导入成功：" + targetDir);
        }
        catch (Exception ex)
        {
            if (createdDir && Directory.Exists(targetDir))
            {
                try { if (!Directory.EnumerateFileSystemEntries(targetDir).Any()) Directory.Delete(targetDir); }
                catch (Exception) { }
            }
            log.Write(targetName, "导入失败：" + ex.Message);
            throw;
        }
        finally { gate.Release(); }
    }
}
