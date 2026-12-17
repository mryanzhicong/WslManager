using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace WslManager.Wsl;

internal sealed class RuntimeProbe(IWslClient client)
{
    internal static double? Parse(string output)
    {
        string[] lines = Discovery.Lines(output);
        if (lines.Length != 3) return null;
        string[] uptime = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int end = lines[1].LastIndexOf(')');
        if (uptime.Length == 0 || end < 0) return null;
        string[] fields = lines[1][(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length <= 19 || !double.TryParse(uptime[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double kernelUptime) ||
            !long.TryParse(fields[19], NumberStyles.Integer, CultureInfo.InvariantCulture, out long initTicks) ||
            !long.TryParse(lines[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticksPerSecond) || ticksPerSecond <= 0 || initTicks < 0)
            return null;
        double elapsed = kernelUptime - (double)initTicks / ticksPerSecond;
        return double.IsFinite(elapsed) && elapsed >= 0 ? elapsed : null;
    }

    internal async Task<double?> QueryAsync(string name)
    {
        // Check the target immediately before entering it, then read only its PID 1 timing data.
        var running = await client.RunAsync("--list", "--running", "--quiet").ConfigureAwait(false);
        if (running.ExitCode != 0 || !Discovery.Lines(running.Output).Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
        var sample = await client.RunAsync("--distribution", name, "--exec", "/bin/sh", "-c",
            "cat /proc/uptime; cat /proc/1/stat; getconf CLK_TCK").ConfigureAwait(false);
        return sample.ExitCode == 0 ? Parse(sample.Output) : null;
    }
}
