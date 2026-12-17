using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WslManager.Wsl;

internal interface ITerminal { void Open(string name); }

internal sealed class Terminal : ITerminal
{
    internal static string? FindProfile(string settingsJson, string value, bool matchGuid = false)
    {
        using var document = JsonDocument.Parse(settingsJson, new JsonDocumentOptions
        { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (!document.RootElement.TryGetProperty("profiles", out var profiles)) return null;
        if (profiles.ValueKind == JsonValueKind.Object && !profiles.TryGetProperty("list", out profiles)) return null;
        if (profiles.ValueKind != JsonValueKind.Array) return null;
        foreach (var item in profiles.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (item.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
            if (!item.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String ||
                source.GetString() is not ("Microsoft.WSL" or "Windows.Terminal.Wsl" or "Microsoft.Terminal.Wsl")) continue;
            if (!item.TryGetProperty("guid", out var guid) || guid.ValueKind != JsonValueKind.String || !Guid.TryParse(guid.GetString(), out var identity)) continue;
            if (matchGuid ? Guid.TryParse(value, out var target) && identity == target :
                item.TryGetProperty("name", out var profileName) && profileName.ValueKind == JsonValueKind.String &&
                string.Equals(profileName.GetString(), value, StringComparison.OrdinalIgnoreCase)) return identity.ToString("B");
        }
        return null;
    }

    internal static (string? Executable, string? Profile) ResolveProfile(string name, string localAppData)
    {
        string aliases = Path.Combine(localAppData, "Microsoft", "WindowsApps");
        const string stablePackage = "Microsoft.WindowsTerminal_8wekyb3d8bbwe";
        const string previewPackage = "Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe";
        string? ReadProfile(string package, string value, bool matchGuid = false)
        {
            string settings = Path.Combine(localAppData, "Packages", package, "LocalState", "settings.json");
            if (!File.Exists(settings)) return null;
            try
            {
                return FindProfile(File.ReadAllText(settings), value, matchGuid);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
        string preview = Path.Combine(aliases, previewPackage, "wt.exe");
        string stable = Path.Combine(aliases, stablePackage, "wt.exe");
        string? stableProfile = ReadProfile(stablePackage, name);
        if (File.Exists(preview))
        {
            string? previewProfile = ReadProfile(previewPackage, name);
            if (previewProfile == null && stableProfile != null)
                previewProfile = ReadProfile(previewPackage, stableProfile, matchGuid: true);
            return (preview, previewProfile);
        }
        if (File.Exists(stable)) return (stable, stableProfile);
        string fallback = Path.Combine(aliases, "wt.exe");
        return (File.Exists(fallback) ? fallback : null, null);
    }

    internal static ProcessStartInfo CreateLaunchInfo(string name, string? terminalExecutable, string? profile = null)
    {
        // Windows Terminal interprets semicolons as command separators. Fall back to direct WSL for these names.
        bool useTerminal = !string.IsNullOrEmpty(terminalExecutable) && (profile != null || !name.Contains(';'));
        var info = new ProcessStartInfo(useTerminal ? terminalExecutable! : WslClient.Executable)
        { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Normal };
        if (useTerminal)
        {
            // Keep the selected profile's appearance. Only this session's command is wrapped.
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            foreach (string argument in new[] { "new-tab", "--profile", profile ?? name, powershell,
                "-NoLogo", "-NoProfile", "-EncodedCommand", EncodeSession(name, WslClient.Executable) })
                info.ArgumentList.Add(argument);
            return info;
        }
        foreach (string argument in new[] { "--distribution", name })
            info.ArgumentList.Add(argument);
        info.ArgumentList.Add("--cd");
        info.ArgumentList.Add("~");
        return info;
    }

    internal static string EncodeSession(string name, string wslExecutable)
    {
        // EncodedCommand avoids interpolating a distribution name into the Terminal command parser.
        static string Literal(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
        string script = $$"""
            $wsl = {{Literal(wslExecutable)}}
            $distribution = {{Literal(name)}}
            & $wsl '--distribution' $distribution '--cd' '~'
            $sessionExit = $LASTEXITCODE
            if ($sessionExit -eq 0) { exit 0 }
            # Terminating a distribution also ends its console process with a nonzero exit code.
            # Only normalize that exit once the named distribution has actually stopped.
            for ($attempt = 0; $attempt -lt 6; $attempt++) {
                $running = @(& $wsl '--list' '--running' '--quiet' 2>$null | ForEach-Object { ($_ -replace '\x00', '').Trim().TrimStart([char]0xFEFF) })
                if ($LASTEXITCODE -eq 0 -and $running -notcontains $distribution) { exit 0 }
                Start-Sleep -Milliseconds 200
            }
            exit $sessionExit
            """;
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }

    public void Open(string name)
    {
        var (terminalExecutable, profile) = ResolveProfile(name, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var info = CreateLaunchInfo(name, terminalExecutable, profile);
        try
        {
            using var process = Process.Start(info);
        }
        catch (Win32Exception ex) when (info.FileName != WslClient.Executable && ex.NativeErrorCode is 2 or 3 or 5 or 1155)
        {
            // Windows Terminal may be absent, disabled, or inaccessible. Open the specified WSL distribution directly.
            using var process = Process.Start(CreateLaunchInfo(name, null));
        }
    }
}
