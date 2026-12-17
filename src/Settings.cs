using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using WslManager.Wsl;

namespace WslManager;

internal sealed class DistributionSettings
{
    public StartMode Mode { get; set; }
    public string? RegistrationId { get; set; }
}

internal sealed class Settings
{
    internal static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WslManager");
    internal static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    internal static void ClearLegacyStartup()
    {
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using (var existing = Registry.CurrentUser.OpenSubKey(runKey))
            if (existing?.GetValue("WslManager") is null) return;
        using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
        key?.DeleteValue("WslManager", false);
    }
    public int Schema { get; set; } = 1;
    public int Theme { get; set; }
    public bool Tray { get; set; } = true;
    public int WindowLayoutVersion { get; set; }
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 960;
    public double Height { get; set; } = 558;
    public Dictionary<string, DistributionSettings> Distributions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal static Settings Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path)) return new Settings();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? throw new InvalidDataException("配置为空。");
        if (settings.Schema != 1) throw new InvalidDataException("无法读取此版本的配置。");
        settings.Theme = Math.Clamp(settings.Theme, 0, 2);
        settings.Distributions = new(settings.Distributions ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in settings.Distributions.Values)
            if (!Enum.IsDefined(item.Mode)) item.Mode = StartMode.Background;
        return settings;
    }

    internal void Save(string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal DistributionSettings For(Distribution distribution)
    {
        if (!Distributions.TryGetValue(distribution.Name, out var entry) ||
            (entry.RegistrationId != null && distribution.RegistrationId != null && entry.RegistrationId != distribution.RegistrationId))
        {
            entry = new DistributionSettings { RegistrationId = distribution.RegistrationId };
            Distributions[distribution.Name] = entry;
        }
        if (entry.RegistrationId == null && distribution.RegistrationId != null)
            entry.RegistrationId = distribution.RegistrationId;
        return entry;
    }

    internal bool Reconcile(IReadOnlyList<Distribution> distributions)
    {
        bool changed = false;
        foreach (var distribution in distributions)
        {
            Distributions.TryGetValue(distribution.Name, out var previous);
            string? identity = previous?.RegistrationId;
            var entry = For(distribution);
            changed |= !ReferenceEquals(previous, entry) || identity != entry.RegistrationId;
        }
        return changed;
    }
}
