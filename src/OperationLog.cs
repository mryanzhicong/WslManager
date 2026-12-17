using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WslManager;

internal sealed record LogEntry(DateTime Time, string Distribution, string Message);

internal sealed class OperationLog
{
    internal static string DirectoryPath => Path.Combine(Settings.DirectoryPath, "Logs");
    private readonly object gate = new();
    private readonly string directory;
    private readonly List<LogEntry> pending = new();
    internal OperationLog(string? path = null) => directory = path ?? DirectoryPath;

    internal void Write(string name, string message)
    {
        var entry = new LogEntry(DateTime.Now, name, message);
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string date = entry.Time.ToString("yyyy-MM-dd");
                string file = Path.Combine(directory, date + ".jsonl");
                if (File.Exists(file) && new FileInfo(file).Length > 2_000_000)
                    File.Move(file, Path.Combine(directory, date + "-" + Guid.NewGuid().ToString("N") + ".jsonl"));
                File.AppendAllText(file, JsonSerializer.Serialize(entry) + Environment.NewLine, Encoding.UTF8);
                foreach (string old in Directory.EnumerateFiles(directory, "*.jsonl"))
                    if (File.GetLastWriteTime(old) < DateTime.Now.AddDays(-30)) File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                pending.Add(entry);
                if (pending.Count > 500) pending.RemoveAt(0);
            }
        }
    }

    internal string Read(string distribution)
    {
        lock (gate)
        {
            var entries = new List<LogEntry>(pending);
            if (Directory.Exists(directory))
            {
                foreach (string file in Directory.EnumerateFiles(directory, "*.jsonl").OrderByDescending(File.GetLastWriteTime).Take(20))
                    foreach (string line in File.ReadLines(file))
                        try { if (JsonSerializer.Deserialize<LogEntry>(line) is LogEntry entry) entries.Add(entry); }
                        catch (JsonException) { }
            }
            return string.Join(Environment.NewLine, entries.Where(e => string.Equals(e.Distribution, distribution, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Time).TakeLast(500).Select(e => $"[{e.Time:yyyy-MM-dd HH:mm:ss}] {e.Message}"));
        }
    }
}
