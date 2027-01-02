using System.Text;
using System.IO;
using System.Runtime.Versioning;
using WslManager;
using WslManager.Wsl;

[assembly: SupportedOSPlatform("windows10.0.17763")]

internal static class SelfTest
{
    private static void Check(bool ok, string message)
    { if (!ok) throw new Exception(message); }

    private static int RunSessionWrapper(string executable, string distribution)
    {
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new System.Diagnostics.ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-EncodedCommand", Terminal.EncodeSession(distribution, executable) })
            info.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(info) ?? throw new Exception("Session wrapper did not start.");
        if (!process.WaitForExit(10000)) { process.Kill(); throw new TimeoutException("Session wrapper test timed out."); }
        return process.ExitCode;
    }

    private sealed class Fake : IWslClient, IKeepAlive, ITerminal
    {
        private readonly HashSet<string> running = new();
        private readonly HashSet<string> alive = new();
        private readonly List<(string Name, int Version)> distros = new() { ("测试 Linux", 2), ("Ubuntu 24.04", 1) };
        internal bool RouteAvailable = true;
        internal bool FailNextTransfer;
        internal readonly List<string> Commands = new();
        internal readonly List<TimeSpan?> Timeouts = new();
        public bool IsActive(string name) => alive.Contains(name);
        public bool IsPresent(string name) => alive.Contains(name);
        public void Launch(string name) { alive.Add(name); running.Add(name); }
        public void Open(string name) => running.Add(name);
        public Task<CommandResult> RunAsync(params string[] args) => RunAsync(TimeSpan.FromSeconds(25), CancellationToken.None, args);
        public Task<CommandResult> RunAsync(TimeSpan? timeout, CancellationToken cancellationToken, params string[] args)
        {
            Timeouts.Add(timeout);
            Commands.Add(string.Join("|", args));
            if (args[0] == "--terminate") { running.Remove(args[1]); alive.Remove(args[1]); }
            if (args[0] == "--export")
            {
                if (FailNextTransfer) { FailNextTransfer = false; return Task.FromResult(new CommandResult(1, "", "disk full")); }
                File.WriteAllBytes(args[2], new byte[2048]);
                return Task.FromResult(new CommandResult(0, "", ""));
            }
            if (args[0] == "--import")
            {
                if (FailNextTransfer) { FailNextTransfer = false; return Task.FromResult(new CommandResult(1, "", "corrupt archive")); }
                distros.Add((args[1], 2));
                File.WriteAllBytes(Path.Combine(args[2], "ext4.vhdx"), new byte[1024]);
                return Task.FromResult(new CommandResult(0, "", ""));
            }
            if (args[0] == "--unregister")
            {
                running.Remove(args[1]);
                alive.Remove(args[1]);
                distros.RemoveAll(d => string.Equals(d.Name, args[1], StringComparison.OrdinalIgnoreCase));
                return Task.FromResult(new CommandResult(0, "", ""));
            }
            if (args[0] == "--manage" && args.Length >= 3 && args[2] == "--compact")
            {
                if (running.Contains(args[1])) return Task.FromResult(new CommandResult(1, "", "distribution is running"));
                return Task.FromResult(new CommandResult(0, "", ""));
            }
            string output = args switch
            {
                ["--list", "--quiet"] => string.Join("\r\n", distros.Select(d => d.Name)) + "\r\n",
                ["--list", "--running", "--quiet"] => string.Join("\r\n", running),
                ["--list", "--verbose"] => "  名称    状态   版本\r\n" + string.Join("\r\n", distros.Select((d, i) =>
                    $"{(i == 0 ? "*" : " ")} {d.Name}    {(running.Contains(d.Name) ? "运行中" : "已停止")}    {d.Version}")),
                ["--distribution", _, "--exec", "ip", "-4", "route", "get", "1.1.1.1"] => RouteAvailable ? "1.1.1.1 via 172.17.0.1 dev eth0 src 172.17.234.231" : "",
                ["--distribution", _, "--exec", "hostname", "-I"] => "127.0.0.1 169.254.1.2 fe80::1 172.17.234.231 172.17.0.1",
                _ => ""
            };
            return Task.FromResult(new CommandResult(0, output, ""));
        }
    }

    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--resolve-profile", var name])
        {
            var actual = Terminal.ResolveProfile(name, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            var command = Terminal.CreateLaunchInfo(name, actual.Executable, actual.Profile);
            Console.WriteLine(command.FileName);
            Console.WriteLine(string.Join(" | ", command.ArgumentList));
            return actual.Profile == null ? 1 : 0;
        }
        string path = Path.Combine(Path.GetTempPath(), "WslManager-Test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            string names = "测试 Linux\r\nUbuntu 24.04\r\n";
            Check(WslClient.Decode(Encoding.Unicode.GetBytes(names)) == names, "UTF16 decoding");
            Check(WslClient.Decode(Encoding.Unicode.GetBytes("测试发行版测试发行版测试发行版\r\n")) == "测试发行版测试发行版测试发行版\r\n", "UTF16 CJK-only name");
            Check(WslClient.Decode(Encoding.UTF8.GetBytes(names)) == names, "UTF8 decoding");
            var rows = Discovery.Parse(names, "测试 Linux", "名称      状态     版本\r\n* 测试 Linux    运行中       2\r\n  Ubuntu 24.04    已停止     1");
            Check(rows.Count == 2 && rows[0].Name == "测试 Linux" && rows[0].Version == 2 && rows[0].State == DistributionState.Running, "localized list parsing");
            Check(rows[1].Version == 1 && rows[1].State == DistributionState.Stopped, "independent status");
            Check(DistributionAccess.FolderPath("测试 Linux") == @"\\wsl$\测试 Linux", "distribution file system path");
            Check(DistributionAccess.RouteAddress("1.1.1.1 via 172.17.0.1 dev eth0 src 172.17.234.231") == "172.17.234.231", "primary IP from default route");
            Check(DistributionAccess.FirstAddress("127.0.0.1 169.254.1.2 fe80::1 172.17.234.231 2001:db8::1") == "172.17.234.231", "skip unusable addresses and prefer IPv4");
            Check(DistributionAccess.NormalizeInstallationPath(@"\\?\D:\WSL\My Linux") == @"D:\WSL\My Linux", "extended disk path");
            Check(DistributionAccess.NormalizeInstallationPath(@"\\?\UNC\server\share") == @"\\server\share", "extended UNC path");
            Check(DistributionAccess.NormalizeInstallationPath(@"D:\WSL\My Linux") == @"D:\WSL\My Linux", "regular installation path");
            string procSample = "11892.32 189900.10\n1 (systemd) S 0 1 1 0 -1 4194560 4353 107706 135 922 45 91 111 94 20 0 1 0 140 20094976 2424\n100\n";
            Check(RuntimeProbe.Parse(procSample) is double duration && Math.Abs(duration - 11890.92) < 0.01, "per-distribution PID 1 uptime calculation");
            Check(RuntimeProbe.Parse("invalid") == null, "invalid runtime data");
            Check(WslManager.UI.RuntimeDisplay.Format(3661) == "01:01:01" && WslManager.UI.RuntimeDisplay.Format(86400 + 123) == "1天 00:02:03", "run duration display");
            var runtime = new WslManager.UI.RuntimeDisplay();
            int generation = runtime.BeginSample()!.Value;
            runtime.Complete(generation, 125);
            Check(runtime.Text == "00:02:05" && runtime.BeginSample() == null, "sample updates without resampling on every tick");
            runtime.Reset();
            runtime.Complete(generation, 125);
            Check(runtime.Text == "—", "ignore late runtime sample after stop");
            var terminal = Terminal.CreateLaunchInfo("测试 Linux", "wt.exe");
            Check(terminal.FileName == "wt.exe" && terminal.ArgumentList.Take(3).SequenceEqual(new[] { "new-tab", "--profile", "测试 Linux" }) && terminal.ArgumentList[^2] == "-EncodedCommand", "matching Terminal profile and local session wrapper");
            Check(Encoding.Unicode.GetString(Convert.FromBase64String(terminal.ArgumentList[^1])).Contains("$distribution = '测试 Linux'"), "encode target distribution");
            var direct = Terminal.CreateLaunchInfo("Ubuntu 24.04", null);
            Check(direct.FileName == WslClient.Executable && direct.ArgumentList.SequenceEqual(new[] { "--distribution", "Ubuntu 24.04", "--cd", "~" }), "direct terminal fallback");
            Check(Terminal.CreateLaunchInfo("Linux;test", "wt.exe").FileName == WslClient.Executable, "terminal command separator fallback");
            const string profileId = "{18c14bcd-9913-57e7-ac61-62797b5ddc35}";
            string stablePackage = "Microsoft.WindowsTerminal_8wekyb3d8bbwe";
            string previewPackage = "Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe";
            foreach (string package in new[] { stablePackage, previewPackage })
            {
                string alias = Path.Combine(path, "Microsoft", "WindowsApps", package, "wt.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(alias)!);
                File.WriteAllText(alias, "");
                string config = Path.Combine(path, "Packages", package, "LocalState", "settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(config)!);
                string profileName = package == stablePackage ? "测试 Linux" : "renamed profile";
                File.WriteAllText(config, $$"""
                    // Windows Terminal settings may contain comments and trailing commas.
                    { "profiles": { "list": [{ "name": "{{profileName}}", "guid": "{{profileId}}", "source": "Microsoft.WSL", "hidden": false, }] } }
                    """);
            }
            var resolved = Terminal.ResolveProfile("测试 Linux", path);
            Check(resolved.Executable == Path.Combine(path, "Microsoft", "WindowsApps", previewPackage, "wt.exe") && resolved.Profile == profileId, "prefer Preview and resolve renamed WSL profile by shared GUID");
            var inherited = Terminal.CreateLaunchInfo("测试 Linux", resolved.Executable, resolved.Profile);
            Check(inherited.ArgumentList.Take(3).SequenceEqual(new[] { "new-tab", "--profile", profileId }) && inherited.ArgumentList[^2] == "-EncodedCommand", "inherit saved profile and scope closure behavior to own session");
            Check(Encoding.Unicode.GetString(Convert.FromBase64String(Terminal.EncodeSession("O'Linux", "mock.exe"))).Contains("'O''Linux'"), "escape distribution name in session command");
            string stoppedSession = Path.Combine(path, "stopped-session.cmd");
            File.WriteAllText(stoppedSession, "@echo off\r\nif \"%~1\"==\"--list\" exit /b 0\r\nexit /b 1\r\n");
            Check(RunSessionWrapper(stoppedSession, "Test Distro") == 0, "nonzero termination exit closes app-managed Terminal session");
            string runningSession = Path.Combine(path, "running-session.cmd");
            File.WriteAllText(runningSession, "@echo off\r\nif \"%~1\"==\"--list\" (echo Test Distro& exit /b 0)\r\nexit /b 7\r\n");
            Check(RunSessionWrapper(runningSession, "Test Distro") == 7, "retain nonzero exit if distribution remains running");
            Check(Terminal.ResolveProfile("renamed profile", path).Profile == profileId, "match Preview profile by name when configured there");
            File.Delete(Path.Combine(path, "Microsoft", "WindowsApps", previewPackage, "wt.exe"));
            Check(Terminal.ResolveProfile("测试 Linux", path).Executable == Path.Combine(path, "Microsoft", "WindowsApps", stablePackage, "wt.exe"), "stable fallback when Preview unavailable");
            var settings = new Settings();
            settings.For(rows[1]).Mode = StartMode.Terminal;
            string file = Path.Combine(path, "settings.json");
            settings.Save(file);
            string legacy = File.ReadAllText(file).Replace("\"Mode\": 1", "\"Mode\": 1,\n      \"AutoStart\": true");
            Check(legacy.Contains("\"AutoStart\": true"), "legacy settings fixture");
            File.WriteAllText(file, legacy);
            settings = Settings.Load(file);
            Check(settings.For(rows[0]).Mode == StartMode.Background && settings.For(rows[1]).Mode == StartMode.Terminal, "settings persistence and legacy compatibility");
            settings.Save(file);
            Check(!File.ReadAllText(file).Contains("AutoStart"), "obsolete automatic startup setting is removed on save");
            settings.Reconcile(new[] { rows[1] });
            Check(settings.For(rows[1]).Mode == StartMode.Terminal, "reconcile preserves existing preference");
            var before = rows[0] with { RegistrationId = "old" };
            settings.For(before).Mode = StartMode.Terminal;
            Check(settings.For(before with { RegistrationId = "new" }).Mode == StartMode.Background, "re-registered distribution resets preferences");
            var fake = new Fake();
            var discovery = new Discovery(fake);
            var log = new OperationLog(Path.Combine(path, "logs"));
            var engine = new Engine(fake, discovery, fake, fake, log);
            bool rejected = false;
            try { await engine.Execute("测试 Linux", Operation.Terminal, StartMode.Background); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("尚未启动")) { rejected = true; }
            Check(rejected && (await discovery.QueryAsync()).First(d => d.Name == "测试 Linux").State == DistributionState.Stopped, "stopped distribution cannot open terminal");
            foreach (var op in new[] { Operation.Folder, Operation.CopyIp })
            {
                bool refused = false;
                try { await engine.Execute("测试 Linux", op, StartMode.Background); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("尚未启动")) { refused = true; }
                Check(refused, "stopped distribution cannot use file or IP shortcuts");
            }
            await engine.Execute("测试 Linux", Operation.Start, StartMode.Background);
            Check(await engine.Execute("测试 Linux", Operation.CopyIp, StartMode.Background) == "172.17.234.231", "copy IP reads route source");
            fake.RouteAvailable = false;
            Check(await engine.Execute("测试 Linux", Operation.CopyIp, StartMode.Background) == "172.17.234.231", "IP lookup falls back to hostname");
            await engine.Execute("测试 Linux", Operation.Terminal, StartMode.Background);
            await engine.Execute("Ubuntu 24.04", Operation.Start, StartMode.Terminal);
            await engine.Execute("测试 Linux", Operation.Restart, StartMode.Background);
            Check((await discovery.QueryAsync()).All(d => d.State == DistributionState.Running), "restart isolation");
            await engine.Execute("测试 Linux", Operation.Stop, StartMode.Background);
            Check((await discovery.QueryAsync()).Single(d => d.Name == "Ubuntu 24.04").State == DistributionState.Running, "stop isolation");
            Check(!fake.Commands.Any(c => c.Contains("--shutdown")), "no global shutdown");
            Check(log.Read("测试 Linux").Contains("停止成功"), "per-distribution log");
            var exitFake = new Fake();
            var exitDiscovery = new Discovery(exitFake);
            var exitEngine = new Engine(exitFake, exitDiscovery, exitFake, exitFake, log);
            exitFake.Launch("测试 Linux"); // A previously launched Manager keepalive session.
            exitFake.Open("Ubuntu 24.04"); // An external WSL session.
            var exitTargets = await exitEngine.ManagedForExit();
            Check(exitTargets.Count == 1 && exitTargets[0].Name == "测试 Linux", "exit adopts existing managed keepalive only");
            await exitEngine.Execute(exitTargets[0].Name, Operation.Stop, StartMode.Background);
            Check(!exitFake.IsActive("测试 Linux") && (await exitDiscovery.QueryAsync()).Single(d => d.Name == "Ubuntu 24.04").State == DistributionState.Running, "exit stops keepalive without affecting external WSL");
            await exitEngine.Execute("测试 Linux", Operation.Start, StartMode.Terminal);
            var interactive = (await exitDiscovery.QueryAsync()).Single(d => d.Name == "测试 Linux");
            Check(exitEngine.StartedInTerminal(interactive) && !exitEngine.StartedInTerminal((await exitDiscovery.QueryAsync()).Single(d => d.Name == "Ubuntu 24.04")), "distinguish Manager terminal startup from external startup");
            Check((await exitEngine.ManagedForExit()).Single().Name == "测试 Linux", "exit recognizes Manager-started interactive WSL");
            int terminalTakeoverCommands = exitFake.Commands.Count;
            await exitEngine.Execute("测试 Linux", Operation.Start, StartMode.Background);
            Check(!exitEngine.StartedInTerminal(interactive) && exitFake.IsActive("测试 Linux") &&
                !exitFake.Commands.Skip(terminalTakeoverCommands).Any(c => c.StartsWith("--terminate|")), "terminal startup converts to background without restart");
            await exitFake.RunAsync("--terminate", "测试 Linux");
            exitEngine.Observe(await exitDiscovery.QueryAsync());
            exitFake.Open("测试 Linux");
            Check((await exitEngine.ManagedForExit()).Count == 0 && !exitEngine.StartedInTerminal(interactive), "external restart after observed stop is not Manager-owned");
            int takeoverCommandStart = exitFake.Commands.Count;
            await exitEngine.Execute("测试 Linux", Operation.Start, StartMode.Background);
            Check(!exitFake.Commands.Skip(takeoverCommandStart).Any(c => c.StartsWith("--terminate|")), "takeover preserves running session");
            Check(exitFake.IsActive("测试 Linux") &&
                (await exitEngine.ManagedForExit()).Single().Name == "测试 Linux" &&
                (await exitDiscovery.QueryAsync()).All(d => d.State == DistributionState.Running),
                "take over running external distribution without stopping other distributions");
            Check(log.Read("测试 Linux").Contains("转为常驻成功"), "takeover operation log");
            var stopAllTargets = (await exitDiscovery.QueryAsync()).Where(d => d.State == DistributionState.Running).ToArray();
            int stopAllCommandStart = exitFake.Commands.Count;
            foreach (var target in stopAllTargets) await exitEngine.Execute(target.Name, Operation.Stop, StartMode.Background);
            Check((await exitDiscovery.QueryAsync()).All(d => d.State == DistributionState.Stopped) &&
                !exitFake.IsPresent("测试 Linux") && (await exitEngine.ManagedForExit()).Count == 0, "stop all releases managed and external distributions");
            Check(exitFake.Commands.Skip(stopAllCommandStart).Where(c => c.StartsWith("--terminate|"))
                .SequenceEqual(stopAllTargets.Select(d => "--terminate|" + d.Name)) &&
                !exitFake.Commands.Skip(stopAllCommandStart).Any(c => c.Contains("--shutdown")), "stop all targets each named distribution");

            // IP display and non-waking IP probe tests
            var ipDisplay = new WslManager.UI.IpDisplay();
            Check(ipDisplay.Text == "—" && !ipDisplay.HasIp, "default empty IP display");
            int ipGen = ipDisplay.BeginSample()!.Value;
            ipDisplay.Complete(ipGen, "172.17.234.231");
            Check(ipDisplay.Text == "172.17.234.231" && ipDisplay.HasIp && ipDisplay.BeginSample() == null, "IP sample caches and throttles");
            ipDisplay.Reset();
            ipDisplay.Complete(ipGen, "172.17.234.231");
            Check(ipDisplay.Text == "—" && !ipDisplay.HasIp, "ignore late IP sample after reset");
            ipDisplay.Update("10.0.0.2");
            Check(ipDisplay.Text == "10.0.0.2" && ipDisplay.HasIp, "direct IP update");

            var transferFake = new Fake();
            var transferAccess = new DistributionAccess(transferFake);
            Check(await transferAccess.TryReadAddressIfRunning("测试 Linux") == null &&
                !transferFake.Commands.Any(c => c.Contains("--exec")), "background IP probe never wakes stopped distribution");
            transferFake.Launch("测试 Linux");
            Check(await transferAccess.TryReadAddressIfRunning("测试 Linux") == "172.17.234.231", "background IP probe reads running distribution IP");

            // Export/import validation and execution tests
            Check(DistributionTransfer.SuggestDistributionName(@"D:\bak\openEuler-24.03-SP5.tar.gz") == "openEuler-24.03-SP5", "suggest name strips .tar.gz");
            Check(DistributionTransfer.SuggestDistributionName(@"D:\bak\ubuntu.vhdx") == "ubuntu", "suggest name strips .vhdx");
            Check(DistributionTransfer.ValidateDistributionName("测试 linux", new[] { "测试 Linux" }) != null, "reject case-insensitive duplicate name");
            Check(DistributionTransfer.ValidateDistributionName("bad/name", Array.Empty<string>()) != null, "reject path separators in name");
            Check(DistributionTransfer.ValidateDistributionName("openEuler-SP5", new[] { "测试 Linux" }) == null, "accept valid unique name");
            Check(DistributionTransfer.BuildExportArguments("d", @"C:\out\a.tar", 2).SequenceEqual(new[] { "--export", "d", @"C:\out\a.tar" }), "tar export args");
            Check(DistributionTransfer.BuildExportArguments("d", @"C:\out\a.vhdx", 2).SequenceEqual(new[] { "--export", "d", @"C:\out\a.vhdx", "--vhd" }), "vhd export args");
            bool wsl1VhdBlocked = false;
            try { DistributionTransfer.BuildExportArguments("Ubuntu 24.04", @"C:\out\a.vhdx", 1); }
            catch (InvalidOperationException) { wsl1VhdBlocked = true; }
            Check(wsl1VhdBlocked, "block vhdx export for WSL 1");
            Check(DistributionTransfer.BuildImportArguments("d", @"C:\wsl\d", @"C:\bak\a.vhdx").SequenceEqual(new[] { "--import", "d", @"C:\wsl\d", @"C:\bak\a.vhdx", "--vhd" }), "vhd import args");
            Check(DistributionTransfer.BuildCompactArguments("d", 2).SequenceEqual(new[] { "--manage", "d", "--compact" }), "wsl2 compact args");
            bool wsl1CompactBlocked = false;
            try { DistributionTransfer.BuildCompactArguments("Ubuntu 24.04", 1); }
            catch (InvalidOperationException) { wsl1CompactBlocked = true; }
            Check(wsl1CompactBlocked, "block compact for WSL 1");
            Check(DistributionTransfer.FormatCompactSummary(4L * 1024 * 1024 * 1024, 3L * 1024 * 1024 * 1024).Contains("释放 1.00 GB"), "compact summary reports freed space");
            Check(DistributionTransfer.FormatCompactSummary(2048, 2048).Contains("无可回收空间"), "compact summary when no space freed");
            Check(DistributionTransfer.FormatBytes(2048) == "2.0 KB", "byte formatting");

            var transferDiscovery = new Discovery(transferFake);
            var transferEngine = new Engine(transferFake, transferDiscovery, transferFake, transferFake, log);
            string exportVhd = Path.Combine(path, "exports", "test.vhdx");
            int exportCmdStart = transferFake.Commands.Count;
            long? exportedSize = await transferEngine.ExportAsync("测试 Linux", exportVhd);
            Check(exportedSize == 2048 && File.Exists(exportVhd), "export produces file and returns size");
            Check(transferFake.Commands.Skip(exportCmdStart).Any(c => c == "--terminate|测试 Linux") &&
                transferFake.Commands.Skip(exportCmdStart).Any(c => c == $"--export|测试 Linux|{exportVhd}|--vhd") &&
                transferFake.Timeouts[^1] == null, "export stops running distro first and runs without short timeout");
            Check(log.Read("测试 Linux").Contains("导出成功"), "export log entry");

            string failedImportDir = Path.Combine(path, "imports", "failed-distro");
            transferFake.FailNextTransfer = true;
            bool importFailed = false;
            try { await transferEngine.ImportAsync("FailedDistro", failedImportDir, exportVhd); }
            catch (InvalidOperationException) { importFailed = true; }
            Check(importFailed && !Directory.Exists(failedImportDir), "failed import cleans up newly created empty directory");

            string importDir = Path.Combine(path, "imports", "openEuler-Imported");
            await transferEngine.ImportAsync("openEuler-Imported", importDir, exportVhd);
            Check((await transferDiscovery.QueryAsync()).Any(d => d.Name == "openEuler-Imported"), "imported distribution appears in discovery");
            Check(DistributionTransfer.ValidateImportTarget(importDir) != null, "reject install directory already containing ext4.vhdx");
            Check(DistributionAccess.ReadDiskSizeFromDirectory(importDir) == 1024, "read ext4.vhdx disk size from directory");
            Check(DistributionAccess.ReadDiskSizeFromDirectory(path) == null, "return null when directory has no vhdx");
            Check(log.Read("openEuler-Imported").Contains("导入成功"), "import log entry");

            transferFake.Launch("openEuler-Imported");
            int compactCmdStart = transferFake.Commands.Count;
            await transferEngine.CompactAsync("openEuler-Imported");
            Check(transferFake.Commands.Skip(compactCmdStart).Any(c => c == "--terminate|openEuler-Imported") &&
                transferFake.Commands.Skip(compactCmdStart).Any(c => c == "--manage|openEuler-Imported|--compact") &&
                transferFake.Timeouts[^1] == null, "compact stops running distro first and runs without short timeout");
            Check(log.Read("openEuler-Imported").Contains("压缩磁盘成功"), "compact log entry");

            transferFake.Launch("openEuler-Imported");
            int deleteCmdStart = transferFake.Commands.Count;
            await transferEngine.DeleteAsync("openEuler-Imported");
            Check(transferFake.Commands.Skip(deleteCmdStart).Any(c => c == "--terminate|openEuler-Imported") &&
                transferFake.Commands.Skip(deleteCmdStart).Any(c => c == "--unregister|openEuler-Imported") &&
                transferFake.Timeouts[^1] == null, "delete stops running distro first and unregisters without short timeout");
            Check(!(await transferDiscovery.QueryAsync()).Any(d => d.Name == "openEuler-Imported"), "deleted distribution removed from discovery");
            Check(log.Read("openEuler-Imported").Contains("删除成功"), "delete log entry");

            // Metadata sourced from Directory.Build.props
            Check(AppInfo.Product == "WSL Manager", "product title from metadata");
            Check(AppInfo.Version == "1.1.1", "version from Directory.Build.props");
            Check(AppInfo.Copyright.Contains("yanzhicong"), "copyright from Directory.Build.props");
            Check(AppInfo.FormatVersion("v2.3.4+sha256") == "2.3.4", "strip build metadata suffix from version");
            Check(AppInfo.AboutText.Contains("v" + AppInfo.Version) && AppInfo.AboutText.Contains(AppInfo.Copyright), "about summary includes version and copyright");

            Console.WriteLine("Offline self-test passed (encoding, discovery, settings, isolated lifecycle, IP probe, import/export, metadata, logs).");
            return 0;
        }
        finally { Directory.Delete(path, true); }
    }
}
