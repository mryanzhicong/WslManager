using System.Reflection;
using System.Runtime.InteropServices;

namespace WslManager;

internal static class AppInfo
{
    private static readonly Assembly Assembly = typeof(AppInfo).Assembly;

    internal static string Product =>
        Assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title
        ?? Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product
        ?? "WSL Manager";

    internal static string Version => FormatVersion(
        Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetName().Version?.ToString(3));

    internal static string Copyright =>
        Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";

    internal static string RuntimeIdentifier =>
        "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    internal static string AboutText =>
        string.IsNullOrWhiteSpace(Copyright)
            ? $"{Product} · v{Version}"
            : $"{Product} · v{Version}   {Copyright}";

    internal static string FormatVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        int plus = raw.IndexOf('+');
        string clean = (plus >= 0 ? raw[..plus] : raw).Trim().TrimStart('v', 'V');
        return clean.Length == 0 ? "0.0.0" : clean;
    }
}
