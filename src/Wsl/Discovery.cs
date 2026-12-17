using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WslManager.Wsl;

internal sealed class Discovery(IWslClient client)
{
    internal static string[] Lines(string text) => text.Replace("\0", "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    internal static IReadOnlyList<Distribution> Parse(string names, string running, string verbose,
        IReadOnlyDictionary<string, string>? identities = null)
    {
        var active = new HashSet<string>(Lines(running), StringComparer.OrdinalIgnoreCase);
        var rows = Lines(verbose);
        var knownNames = Lines(names).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return knownNames.Select(name =>
        {
            int? version = null;
            foreach (string row in rows)
            {
                bool marked = row.StartsWith('*');
                string content = marked ? row[1..].TrimStart() : row;
                // A column separator has at least two spaces; match the complete known name.
                if (!content.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (knownNames.Any(other => other.Length > name.Length && content.StartsWith(other, StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(content[other.Length..], @"^\s{2,}\S.*\s+[12]\s*$"))) continue;
                string tail = content[name.Length..];
                if (!Regex.IsMatch(tail, @"^\s{2,}\S.*\s+[12]\s*$")) continue;
                version = int.Parse(tail.TrimEnd()[^1].ToString());
                break;
            }
            string? id = null;
            identities?.TryGetValue(name, out id);
            return new Distribution(name, version,
                active.Contains(name) ? DistributionState.Running : DistributionState.Stopped, id);
        }).ToArray();
    }

    internal static Dictionary<string, string> Identities()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if (root == null) return result;
            foreach (string key in root.GetSubKeyNames())
            {
                using var entry = root.OpenSubKey(key);
                if (entry?.GetValue("DistributionName") is string name) result[name] = key;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { }
        return result;
    }

    internal async Task<IReadOnlyList<Distribution>> QueryAsync()
    {
        var names = await client.RunAsync("--list", "--quiet").ConfigureAwait(false);
        names.EnsureSuccess();
        if (Lines(names.Output).Length == 0) return Array.Empty<Distribution>();
        var runningTask = client.RunAsync("--list", "--running", "--quiet");
        var verboseTask = client.RunAsync("--list", "--verbose");
        await Task.WhenAll(runningTask, verboseTask).ConfigureAwait(false);
        var running = await runningTask;
        var verbose = await verboseTask;
        running.EnsureSuccess();
        verbose.EnsureSuccess();
        return Parse(names.Output, running.Output, verbose.Output, Identities());
    }
}
