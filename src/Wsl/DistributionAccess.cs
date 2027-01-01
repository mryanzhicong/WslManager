using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WslManager.Wsl;

internal sealed class DistributionAccess(IWslClient client)
{
    internal static string FolderPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('\\') || name.Contains('/'))
            throw new ArgumentException("发行版名称无法用于文件夹路径。");
        return @"\\wsl$\" + name;
    }

    internal static void OpenFolder(string name) => OpenWindowsFolder(FolderPath(name));

    internal static string NormalizeInstallationPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length >= 7 &&
            path[5] == ':' && path[6] == '\\')
            return path[4..];
        return path;
    }

    internal static string InstallationPath(Distribution distribution)
    {
        if (!Guid.TryParse(distribution.RegistrationId, out var id))
            throw new InvalidOperationException("未找到发行版的 Windows 注册信息。");
        using var entry = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Lxss\" + id.ToString("B"));
        if (entry?.GetValue("DistributionName") is not string name ||
            !string.Equals(name, distribution.Name, StringComparison.OrdinalIgnoreCase) ||
            entry.GetValue("BasePath") is not string path || string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("未找到发行版的安装目录。");

        path = NormalizeInstallationPath(path);
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException("发行版安装目录不可访问：" + path);
        return path;
    }

    internal static long? ReadDiskSizeFromDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;
        string primary = Path.Combine(directory, "ext4.vhdx");
        if (File.Exists(primary)) return new FileInfo(primary).Length;
        long total = 0;
        bool found = false;
        foreach (string vhd in Directory.EnumerateFiles(directory, "*.vhdx", SearchOption.TopDirectoryOnly))
        {
            total += new FileInfo(vhd).Length;
            found = true;
        }
        return found ? total : null;
    }

    internal static long? TryReadDiskSize(Distribution distribution)
    {
        try { return ReadDiskSizeFromDirectory(InstallationPath(distribution)); }
        catch (Exception) { return null; }
    }

    internal static void OpenInstallationFolder(Distribution distribution) =>
        OpenWindowsFolder(InstallationPath(distribution));

    private static void OpenWindowsFolder(string path)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Normal };
        info.ArgumentList.Add(path);
        using var process = Process.Start(info);
    }

    private static bool UsableAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return false;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = address.GetAddressBytes();
            return bytes[0] != 0 && bytes[0] < 224 && !(bytes[0] == 169 && bytes[1] == 254);
        }
        return address.AddressFamily == AddressFamily.InterNetworkV6 && !address.Equals(IPAddress.IPv6Any) &&
            !address.IsIPv6LinkLocal && !address.IsIPv6Multicast;
    }

    internal static string? RouteAddress(string output)
    {
        var match = Regex.Match(output, @"\bsrc\s+(?<ip>\S+)");
        return match.Success && IPAddress.TryParse(match.Groups["ip"].Value, out var address) && UsableAddress(address) ? address.ToString() : null;
    }

    internal static string? FirstAddress(string output)
    {
        var addresses = output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => IPAddress.TryParse(value, out var address) ? address : null)
            .OfType<IPAddress>().Where(UsableAddress).ToArray();
        return (addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault())?.ToString();
    }

    internal async Task<string?> TryReadAddressIfRunning(string name)
    {
        var running = await client.RunAsync("--list", "--running", "--quiet").ConfigureAwait(false);
        if (running.ExitCode != 0 || !Discovery.Lines(running.Output).Contains(name, StringComparer.OrdinalIgnoreCase))
            return null;
        var route = await client.RunAsync("--distribution", name, "--exec", "ip", "-4", "route", "get", "1.1.1.1").ConfigureAwait(false);
        if (route.ExitCode == 0 && RouteAddress(route.Output) is string primary) return primary;
        var result = await client.RunAsync("--distribution", name, "--exec", "hostname", "-I").ConfigureAwait(false);
        return result.ExitCode == 0 ? FirstAddress(result.Output) : null;
    }

    internal async Task<string> ReadAddress(string name)
    {
        // `ip route get` is a local route lookup and does not transmit network packets.
        var route = await client.RunAsync("--distribution", name, "--exec", "ip", "-4", "route", "get", "1.1.1.1").ConfigureAwait(false);
        if (route.ExitCode == 0 && RouteAddress(route.Output) is string primary) return primary;

        var running = await client.RunAsync("--list", "--running", "--quiet").ConfigureAwait(false);
        running.EnsureSuccess();
        if (!Discovery.Lines(running.Output).Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("发行版已停止，无法读取 IP 地址。");
        var result = await client.RunAsync("--distribution", name, "--exec", "hostname", "-I").ConfigureAwait(false);
        result.EnsureSuccess();
        return FirstAddress(result.Output) ?? throw new InvalidOperationException("未发现可用的 IP 地址。");
    }
}
