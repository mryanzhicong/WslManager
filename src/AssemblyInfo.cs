using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

[assembly: AssemblyTitle("WSL Manager")]
[assembly: AssemblyProduct("WslManager")]
[assembly: AssemblyVersion(WslManager.Release.Version + ".0")]
[assembly: AssemblyFileVersion(WslManager.Release.Version + ".0")]
[assembly: AssemblyInformationalVersion(WslManager.Release.Version)]
[assembly: InternalsVisibleTo("WslManager.Tests")]
[assembly: SupportedOSPlatform("windows10.0.17763")]

namespace WslManager;

internal static class Release
{
    internal const string Version = "1.0.0";
}
