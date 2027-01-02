using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WslManager.Wsl;
using Forms = System.Windows.Forms;

namespace WslManager.UI;

public partial class Dashboard : Window
{
    private sealed record Row(Distribution Item, string StateLabel, Brush StateColor, RuntimeDisplay Runtime, IpDisplay Ip, string DiskLabel, int ModeIndex,
        bool CanEdit, bool CanStart, bool CanStop, bool TakeOver)
    {
        public string Name => Item.Name;
        public string VersionLabel => Item.Version is int version ? $"WSL {version}" : "—";
        public string NameTooltip => $"点击复制名称（{Name} · {VersionLabel}）";
        public string DiskTooltip => DiskLabel == "—" ? "点击打开安装位置" : $"点击打开安装位置（虚拟磁盘：{DiskLabel}）";
        public bool CanOpenTerminal => CanStop;
        public bool CanCompact => CanEdit && Item.Version != 1;
        public string StartLabel => TakeOver ? "转为常驻" : "启动";
        public string StartHint => TakeOver
            ? "为正在运行的发行版建立后台常驻会话，将启动方式设为后台常驻，退出管理器时将停止该发行版。"
            : "按所选启动方式启动发行版。";
        public string ModeHint => ModeIndex == (int)StartMode.Background
            ? "无可见终端，最小化到托盘时继续运行，退出程序时停止。"
            : "在可见终端中启动，关闭最后一个会话后由 WSL 决定是否继续运行。";
    }

    private enum StatusKind { Idle, Working, Success, Error }
    private enum ActiveView { Home, Log, Settings }

    private static readonly Brush RunningBrush = new SolidColorBrush(Color.FromRgb(22, 163, 74));
    private static readonly Brush StoppedBrush = new SolidColorBrush(Color.FromRgb(110, 118, 129));
    private static readonly Brush WorkingBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235));
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));

    private readonly Settings settings;
    private readonly Discovery discovery;
    private readonly RuntimeProbe runtimeProbe;
    private readonly DistributionAccess access;
    private readonly Engine engine;
    private readonly KeepAlive keepAlive = new();
    private readonly OperationLog log = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer runtimeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, string> busy = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? RegistrationId, RuntimeDisplay Display)> runtimes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> runtimeTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? RegistrationId, IpDisplay Display)> ips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> ipTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> diskSizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Forms.NotifyIcon tray;
    private readonly StatusIcon statusIcons = new();
    private IReadOnlyList<Distribution> items = Array.Empty<Distribution>();
    private bool refreshing, updating, exiting, exitPending, initialized, queryFailed, stoppingAll, importing;
    private bool trayMenuDirty = true;
    private string? lastError;
    private string? operationMessage;
    private StatusKind operationKind;
    private ActiveView currentView;
    internal Dashboard(Settings settings, string? initialError)
    {
        this.settings = settings;
        operationMessage = initialError;
        operationKind = initialError == null ? StatusKind.Idle : StatusKind.Error;
        var client = new WslClient();
        discovery = new Discovery(client);
        runtimeProbe = new RuntimeProbe(client);
        access = new DistributionAccess(client);
        engine = new Engine(client, discovery, keepAlive, new Terminal(), log);
        InitializeComponent();
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/WslManager;component/UI/WslManager.ico"));
        BrandIcon.Source = Icon;
        if (settings.WindowLayoutVersion < 5)
        {
            if (settings.Width <= 1120) settings.Width = 960;
            settings.Height = Math.Max(settings.Height, 558);
            settings.WindowLayoutVersion = 5;
        }
        Width = Math.Clamp(settings.Width, MinWidth, SystemParameters.WorkArea.Width > MinWidth ? SystemParameters.WorkArea.Width : MinWidth);
        Height = Math.Clamp(settings.Height, MinHeight, SystemParameters.WorkArea.Height > MinHeight ? SystemParameters.WorkArea.Height : MinHeight);
        if (settings.Left is double left && settings.Top is double top && SystemParameters.VirtualScreenWidth > 0 &&
            left >= SystemParameters.VirtualScreenLeft && left + 100 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            top >= SystemParameters.VirtualScreenTop && top + 80 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        { WindowStartupLocation = WindowStartupLocation.Manual; Left = left; Top = top; }
        tray = new Forms.NotifyIcon { Icon = statusIcons.Stopped, Text = "WSL Manager", Visible = true };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowWindow);
        SyncThemeButtons();
        TrayBox.IsChecked = settings.Tray;
        Theme.Apply(this, settings.Theme);
        SourceInitialized += (_, _) => Theme.Apply(this, settings.Theme);
        SystemEvents.UserPreferenceChanged += SystemThemeChanged;
        Loaded += async (_, _) =>
        {
            if (initialized) return;
            initialized = true;
            await Refresh();
            timer.Start();
            runtimeTimer.Start();
        };
        timer.Tick += async (_, _) => await Refresh();
        runtimeTimer.Tick += (_, _) => { foreach (var entry in runtimes.Values) entry.Display.Tick(); };
        statusTimer.Tick += (_, _) => { statusTimer.Stop(); operationMessage = null; operationKind = StatusKind.Idle; UpdateHint(); };
        ImportButton.Click += async (_, _) => await ImportDistribution();
        RefreshButton.Click += async (_, _) => await Refresh(manual: true);
        StopAllButton.Click += async (_, _) => await StopAll();
        LogButton.Click += (_, _) => ShowView(currentView == ActiveView.Log ? ActiveView.Home : ActiveView.Log);
        SettingsButton.Click += (_, _) => ShowView(currentView == ActiveView.Settings ? ActiveView.Home : ActiveView.Settings);
        SettingsPathText.Text = Settings.DirectoryPath;
        AboutText.Text = AppInfo.AboutText;
        OpenConfigDirButton.Click += (_, _) => { try { Directory.CreateDirectory(Settings.DirectoryPath); Process.Start(new ProcessStartInfo(Settings.DirectoryPath) { UseShellExecute = true }); } catch (Exception ex) { Notify(ex.Message); } };
        LogNames.SelectionChanged += (_, _) => RefreshLog();
        CopyLogButton.Click += (_, _) => { try { if (!string.IsNullOrEmpty(LogText.Text)) Clipboard.SetText(LogText.Text); } catch (Exception ex) { Notify(ex.Message); } };
        OpenLogDirButton.Click += (_, _) => { try { Directory.CreateDirectory(OperationLog.DirectoryPath); Process.Start(new ProcessStartInfo(OperationLog.DirectoryPath) { UseShellExecute = true }); } catch (Exception ex) { Notify(ex.Message); } };
        ThemeSystem.Click += (_, _) => SelectTheme(0);
        ThemeLight.Click += (_, _) => SelectTheme(1);
        ThemeDark.Click += (_, _) => SelectTheme(2);
        TrayBox.Click += (_, _) => { settings.Tray = TrayBox.IsChecked == true; Persist(); };
        ExitButton.Click += async (_, _) => await RequestExit();
        Closing += OnClosing;
        Closed += (_, _) => { timer.Stop(); statusTimer.Stop(); runtimeTimer.Stop(); SystemEvents.UserPreferenceChanged -= SystemThemeChanged; tray.Visible = false; tray.Dispose(); statusIcons.Dispose(); Application.Current.Shutdown(); };
        UpdateHint();
    }

    private Distribution? Selected => (Distributions.SelectedItem as Row)?.Item;
    private void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    { if (settings.Theme == 0) Dispatcher.BeginInvoke(() => Theme.Apply(this, 0)); }

    private void SyncThemeButtons()
    {
        ThemeSystem.IsChecked = settings.Theme == 0;
        ThemeLight.IsChecked = settings.Theme == 1;
        ThemeDark.IsChecked = settings.Theme == 2;
    }

    private void SelectTheme(int choice)
    {
        if (settings.Theme == choice) return;
        settings.Theme = choice;
        Theme.Apply(this, settings.Theme);
        Persist();
    }

    private void Notify(string message)
    {
        SetStatus(message, kind: StatusKind.Error);
        if (!IsVisible) { tray.BalloonTipTitle = "WSL Manager"; tray.BalloonTipText = message; tray.ShowBalloonTip(4000); }
    }

    private void Persist()
    {
        try { settings.Save(); }
        catch (Exception ex) { Notify("保存设置失败：" + ex.Message); }
    }

    private async Task Refresh(bool manual = false)
    {
        if (refreshing || exiting || exitPending || stoppingAll) return;
        refreshing = true;
        try
        {
            var snapshot = await discovery.QueryAsync();
            if (exiting) return;
            var sizes = await Task.Run(() => snapshot.ToDictionary(
                d => d.Name,
                d => DistributionAccess.TryReadDiskSize(d) is long bytes ? DistributionTransfer.FormatBytes(bytes) : "—",
                StringComparer.OrdinalIgnoreCase));
            if (exiting) return;
            items = snapshot;
            diskSizes.Clear();
            foreach (var pair in sizes) diskSizes[pair.Key] = pair.Value;
            engine.Observe(items);
            queryFailed = false;
            lastError = null;
            if (settings.Reconcile(items)) Persist();
            if (manual) SetStatus("已刷新", true);
        }
        catch (Exception ex)
        {
            queryFailed = true;
            lastError = ex.Message;
            items = items.Select(d => d with { State = DistributionState.Unknown }).ToArray();
        }
        finally
        {
            refreshing = false;
            if (!exiting) { ReconcileRuntimes(manual); ReconcileIps(manual); Render(); }
        }
    }

    private RuntimeDisplay RuntimeFor(Distribution d)
    {
        if (!runtimes.TryGetValue(d.Name, out var entry) || entry.RegistrationId != d.RegistrationId)
        {
            entry = (d.RegistrationId, new RuntimeDisplay());
            runtimes[d.Name] = entry;
        }
        return entry.Display;
    }

    private IpDisplay IpFor(Distribution d)
    {
        if (!ips.TryGetValue(d.Name, out var entry) || entry.RegistrationId != d.RegistrationId)
        {
            entry = (d.RegistrationId, new IpDisplay());
            ips[d.Name] = entry;
        }
        return entry.Display;
    }

    private void ReconcileRuntimes(bool manual)
    {
        foreach (string missing in runtimes.Keys.Where(name => !items.Any(d => string.Equals(name, d.Name, StringComparison.OrdinalIgnoreCase))).ToArray())
        {
            runtimes[missing].Display.Reset();
            runtimes.Remove(missing);
            runtimeTasks.Remove(missing);
        }
        foreach (var d in items)
        {
            var runtime = RuntimeFor(d);
            if (d.State != DistributionState.Running) { runtime.Reset(); continue; }
            if (exitPending || stoppingAll || busy.ContainsKey(d.Name) || (runtimeTasks.TryGetValue(d.Name, out var task) && !task.IsCompleted)) continue;
            if (runtime.BeginSample(manual) is int generation)
                runtimeTasks[d.Name] = ReadRuntime(d.Name, runtime, generation);
        }
    }

    private void ReconcileIps(bool manual)
    {
        foreach (string missing in ips.Keys.Where(name => !items.Any(d => string.Equals(name, d.Name, StringComparison.OrdinalIgnoreCase))).ToArray())
        {
            ips[missing].Display.Reset();
            ips.Remove(missing);
            ipTasks.Remove(missing);
        }
        foreach (var d in items)
        {
            var ip = IpFor(d);
            if (d.State != DistributionState.Running) { ip.Reset(); continue; }
            if (exitPending || stoppingAll || busy.ContainsKey(d.Name) || (ipTasks.TryGetValue(d.Name, out var task) && !task.IsCompleted)) continue;
            if (ip.BeginSample(manual) is int generation)
                ipTasks[d.Name] = ReadIp(d.Name, ip, generation);
        }
    }

    private async Task ReadRuntime(string name, RuntimeDisplay runtime, int generation)
    {
        double? elapsed = null;
        try { elapsed = await runtimeProbe.QueryAsync(name); }
        catch (Exception) { }
        runtime.Complete(generation, elapsed);
    }

    private async Task ReadIp(string name, IpDisplay ip, int generation)
    {
        string? address = null;
        try { address = await access.TryReadAddressIfRunning(name); }
        catch (Exception) { }
        ip.Complete(generation, address);
    }

    private Row MakeRow(Distribution d)
    {
        var preferences = settings.For(d);
        bool working = busy.TryGetValue(d.Name, out string? label);
        bool idle = !working && !queryFailed && !exitPending && !stoppingAll;
        bool resident = d.State == DistributionState.Running && keepAlive.IsActive(d.Name);
        string runningLabel = resident ? "运行中 · 常驻" :
            engine.StartedInTerminal(d) ? "运行中 · 终端" : "运行中 · 外部";
        var (stateLabel, color) = working ? (label!, Brushes.DarkOrange) : d.State switch
        {
            DistributionState.Running => (runningLabel, RunningBrush),
            DistributionState.Stopped => ("已停止", StoppedBrush),
            _ => ("未知", Brushes.DarkOrange)
        };
        bool takeOver = d.State == DistributionState.Running && !resident;
        bool canStart = idle && (d.State != DistributionState.Running || takeOver);
        bool canStop = idle && d.State == DistributionState.Running;
        string diskLabel = diskSizes.TryGetValue(d.Name, out string? size) ? size : "—";
        return new Row(d, stateLabel, color, RuntimeFor(d), IpFor(d), diskLabel, (int)preferences.Mode, idle, canStart, canStop, takeOver);
    }

    private void Render()
    {
        string? previous = Selected?.Name;
        var rows = items.Select(MakeRow).ToArray();
        updating = true;
        var oldRows = Distributions.ItemsSource as IEnumerable<Row>;
        if (oldRows == null || !oldRows.SequenceEqual(rows))
        {
            Distributions.ItemsSource = rows;
            Distributions.SelectedItem = rows.FirstOrDefault(r => r.Name == previous) ?? (previous == null ? rows.FirstOrDefault() : null);
            trayMenuDirty = true;
        }
        updating = false;
        EmptyText.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = lastError ?? "未发现 WSL 发行版";
        string count = queryFailed ? "状态查询失败" : $"{items.Count} 个发行版 · {items.Count(d => d.State == DistributionState.Running)} 个运行中";
        if (CountText.Text != count) CountText.Text = count;
        ImportButton.IsEnabled = !importing && !stoppingAll && !exitPending;
        StopAllButton.IsEnabled = CanStopAll;
        RefreshButton.IsEnabled = !stoppingAll;
        ExitButton.IsEnabled = !importing && !stoppingAll && !exitPending;
        string versions = string.Join(" / ", items.Where(d => d.Version != null).Select(d => d.Version!.Value).Distinct().OrderBy(v => v));
        WslTypeText.Text = versions.Length == 0 ? "" : "   WSL " + versions;
        var icon = items.Any(d => d.State == DistributionState.Running) ? statusIcons.Running : statusIcons.Stopped;
        if (!ReferenceEquals(tray.Icon, icon)) tray.Icon = icon;
        UpdateHint();
        if (trayMenuDirty && tray.ContextMenuStrip?.Visible != true)
        {
            RebuildTray();
            trayMenuDirty = false;
        }
        if (LogView.Visibility == Visibility.Visible) UpdateLogNames();
    }

    private void UpdateHint()
    {
        string? active = lastError ?? operationMessage;
        StatusKind kind = lastError != null ? StatusKind.Error : active == null ? StatusKind.Idle : operationKind;
        string hint = active ?? "就绪";
        if (DetailHint.Text != hint) { DetailHint.Text = hint; DetailHint.ToolTip = active; }
        StatusDot.Visibility = kind == StatusKind.Idle ? Visibility.Collapsed : Visibility.Visible;
        StatusDot.Fill = kind switch
        {
            StatusKind.Success => RunningBrush,
            StatusKind.Error => ErrorBrush,
            _ => WorkingBrush
        };
    }

    private void SetStatus(string message, bool transient = false, StatusKind? kind = null)
    {
        statusTimer.Stop();
        operationMessage = message;
        operationKind = kind ?? (transient ? StatusKind.Success : StatusKind.Working);
        UpdateHint();
        if (transient) statusTimer.Start();
    }

    private void RowModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || sender is not ComboBox { IsLoaded: true, SelectedIndex: >= 0, DataContext: Row row } box || !row.CanEdit) return;
        var preferences = settings.For(row.Item);
        var mode = (StartMode)box.SelectedIndex;
        if (preferences.Mode == mode) return;
        Distributions.SelectedItem = row;
        preferences.Mode = mode;
        Persist();
        Render();
    }

    private Task RowOperation(object sender, Operation operation)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return Task.CompletedTask;
        Distributions.SelectedItem = row;
        return Perform(row.Item, operation);
    }

    private async void RowStart(object sender, RoutedEventArgs e) => await RowOperation(sender, Operation.Start);
    private async void RowStop(object sender, RoutedEventArgs e) => await RowOperation(sender, Operation.Stop);
    private async void RowRestart(object sender, RoutedEventArgs e) => await RowOperation(sender, Operation.Restart);
    private async void RowTerminal(object sender, RoutedEventArgs e) => await RowOperation(sender, Operation.Terminal);
    private void RowMore(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row, ContextMenu: ContextMenu menu } button || !row.CanEdit) return;
        Distributions.SelectedItem = row;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private async void RowFolder(object sender, RoutedEventArgs e) => await RowOperation(sender, Operation.Folder);
    private async void RowInstallation(object sender, RoutedEventArgs e) => await RowOperation(sender, Operation.Installation);
    private void RowCopyName(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        Distributions.SelectedItem = row;
        try
        {
            Clipboard.SetText(row.Name);
            SetStatus($"已复制名称：{row.Name}", true);
        }
        catch (Exception ex) { Notify($"复制名称失败：{ex.Message}"); }
    }

    private void RowCopyIpDirect(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row } || !row.Ip.HasIp) return;
        Distributions.SelectedItem = row;
        try
        {
            Clipboard.SetText(row.Ip.Text);
            log.Write(row.Name, "已复制 IP 地址");
            SetStatus($"{row.Name}：已复制 {row.Ip.Text}", true);
        }
        catch (Exception ex) { Notify($"{row.Name}：复制 IP 失败：{ex.Message}"); }
    }

    private async void RowExport(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        Distributions.SelectedItem = row;
        await ExportDistribution(row.Item);
    }

    private async void RowCompact(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        Distributions.SelectedItem = row;
        await CompactDistribution(row.Item);
    }

    private async Task CompactDistribution(Distribution d)
    {
        if (busy.ContainsKey(d.Name) || queryFailed || exitPending || stoppingAll) return;
        if (d.Version == 1)
        {
            Notify($"{d.Name}：WSL 1 发行版没有 VHDX 虚拟磁盘，不支持压缩磁盘。");
            return;
        }
        if (d.State == DistributionState.Running && MessageBox.Show(this,
            $"压缩磁盘前需要先停止 {d.Name}，这将结束该发行版内正在运行的程序。\n\n确定继续压缩磁盘吗？",
            "压缩磁盘", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        busy[d.Name] = "压缩中";
        SetStatus($"{d.Name}：正在压缩虚拟磁盘…");
        Render();
        try
        {
            if (runtimeTasks.TryGetValue(d.Name, out var sample)) await sample;
            if (ipTasks.TryGetValue(d.Name, out var ipSample)) await ipSample;
            if (d.State == DistributionState.Running) { RuntimeFor(d).Reset(); IpFor(d).Reset(); }
            var (before, after) = await engine.CompactAsync(d.Name);
            SetStatus($"{d.Name}：{DistributionTransfer.FormatCompactSummary(before, after)}", true);
        }
        catch (Exception ex) { Notify($"{d.Name}：压缩磁盘失败：{ex.Message}"); }
        finally { busy.Remove(d.Name); while (refreshing) await Task.Delay(50); await Refresh(); Render(); }
    }

    private async void RowDelete(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        Distributions.SelectedItem = row;
        await DeleteDistribution(row);
    }

    private async Task DeleteDistribution(Row row)
    {
        var d = row.Item;
        if (busy.ContainsKey(d.Name) || queryFailed || exitPending || stoppingAll) return;
        var dialog = new DeleteDialog(this, d, row.DiskLabel, settings.Theme);
        if (dialog.ShowDialog() != true) return;

        busy[d.Name] = "删除中";
        SetStatus($"{d.Name}：正在删除…");
        Render();
        try
        {
            if (runtimeTasks.TryGetValue(d.Name, out var sample)) await sample;
            if (ipTasks.TryGetValue(d.Name, out var ipSample)) await ipSample;
            RuntimeFor(d).Reset();
            IpFor(d).Reset();
            await engine.DeleteAsync(d.Name);
            SetStatus($"{d.Name}：已删除", true);
        }
        catch (Exception ex) { Notify($"{d.Name}：删除失败：{ex.Message}"); }
        finally { busy.Remove(d.Name); while (refreshing) await Task.Delay(50); await Refresh(); Render(); }
    }

    private async Task ExportDistribution(Distribution d)
    {
        if (busy.ContainsKey(d.Name) || queryFailed || exitPending || stoppingAll) return;
        var dialog = new SaveFileDialog
        {
            Title = $"导出 {d.Name}",
            FileName = $"{d.Name}-{DateTime.Now:yyyyMMdd}",
            DefaultExt = ".tar",
            AddExtension = true,
            OverwritePrompt = true,
            Filter = d.Version == 1
                ? "TAR 归档 (*.tar)|*.tar"
                : "TAR 归档 (*.tar)|*.tar|WSL 2 虚拟磁盘 (*.vhdx)|*.vhdx"
        };
        if (dialog.ShowDialog(this) != true) return;
        string destination = dialog.FileName;
        if (d.State == DistributionState.Running && MessageBox.Show(this,
            $"导出前需要先停止 {d.Name}，这将结束该发行版内正在运行的程序。\n\n确定继续导出吗？",
            "导出发行版", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        busy[d.Name] = "导出中";
        SetStatus($"{d.Name}：正在导出到 {Path.GetFileName(destination)}…");
        Render();
        try
        {
            if (runtimeTasks.TryGetValue(d.Name, out var sample)) await sample;
            if (ipTasks.TryGetValue(d.Name, out var ipSample)) await ipSample;
            if (d.State == DistributionState.Running) { RuntimeFor(d).Reset(); IpFor(d).Reset(); }
            long? size = await engine.ExportAsync(d.Name, destination);
            string summary = size is long bytes ? $"导出成功（{DistributionTransfer.FormatBytes(bytes)}）" : "导出成功";
            SetStatus($"{d.Name}：{summary}", true);
        }
        catch (Exception ex) { Notify($"{d.Name}：导出失败：{ex.Message}"); }
        finally { busy.Remove(d.Name); while (refreshing) await Task.Delay(50); await Refresh(); Render(); }
    }

    private async Task ImportDistribution()
    {
        if (importing || stoppingAll || exitPending) return;
        var dialog = new ImportDialog(this, items, settings.Theme);
        if (dialog.ShowDialog() != true) return;
        string name = dialog.DistributionName;
        string installDir = dialog.InstallDirectory;
        string sourceFile = dialog.SourceFilePath;

        importing = true;
        SetStatus($"正在导入 {name}…");
        Render();
        try
        {
            await engine.ImportAsync(name, installDir, sourceFile);
            while (refreshing) await Task.Delay(50);
            await Refresh();
            ShowView(ActiveView.Home);
            if (Distributions.ItemsSource is IEnumerable<Row> rows &&
                rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) is Row imported)
                Distributions.SelectedItem = imported;
            SetStatus($"{name}：导入成功", true);
        }
        catch (Exception ex) { Notify($"{name}：导入失败：{ex.Message}"); }
        finally { importing = false; Render(); }
    }

    private async Task Perform(Distribution d, Operation operation)
    {
        if (busy.ContainsKey(d.Name) || queryFailed || exitPending || stoppingAll) return;
        if (operation is Operation.Stop or Operation.Restart && MessageBox.Show(this,
            $"确定{(operation == Operation.Stop ? "停止" : "重启")} {d.Name}？这将结束该发行版内正在运行的程序。", "WSL Manager", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        bool takingOver = operation == Operation.Start && MakeRow(d).TakeOver;
        string label = operation switch { Operation.Start => takingOver ? "转为常驻中" : "启动中", Operation.Stop => "停止中", Operation.Restart => "重启中", Operation.Terminal => "打开终端", Operation.Folder => "打开文件夹", Operation.Installation => "打开安装位置", _ => "读取 IP" };
        busy[d.Name] = label;
        SetStatus($"{d.Name}：{label}");
        Render();
        try
        {
            if (runtimeTasks.TryGetValue(d.Name, out var sample)) await sample;
            if (ipTasks.TryGetValue(d.Name, out var ipSample)) await ipSample;
            if (operation is Operation.Stop or Operation.Restart || (operation == Operation.Start && !takingOver))
            {
                RuntimeFor(d).Reset();
                IpFor(d).Reset();
            }
            var preferences = settings.For(d);
            var mode = takingOver ? StartMode.Background : preferences.Mode;
            string? result = await engine.Execute(d.Name, operation, mode);
            if (takingOver && preferences.Mode != StartMode.Background)
            {
                preferences.Mode = StartMode.Background;
                Persist();
            }
            if (operation == Operation.CopyIp && result != null)
            {
                IpFor(d).Update(result);
                Clipboard.SetText(result);
                log.Write(d.Name, "已复制 IP 地址");
                SetStatus($"{d.Name}：已复制 {result}", true);
            }
            else
            {
                string message = operation switch { Operation.Start when takingOver => "已转为常驻", Operation.Terminal => "已打开终端", Operation.Folder => "已打开文件夹", Operation.Installation => "已打开安装位置", _ => "操作成功" };
                SetStatus($"{d.Name}：{message}", true);
            }
        }
        catch (Exception ex) { Notify($"{d.Name}：{ex.Message}"); }
        finally { busy.Remove(d.Name); await Refresh(); Render(); }
    }

    private void ShowView(ActiveView view)
    {
        currentView = view;
        HomeView.Visibility = view == ActiveView.Home ? Visibility.Visible : Visibility.Collapsed;
        LogView.Visibility = view == ActiveView.Log ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view == ActiveView.Settings ? Visibility.Visible : Visibility.Collapsed;
        LogButton.Content = view == ActiveView.Log ? "返回主页" : "日志";
        SettingsButton.Content = view == ActiveView.Settings ? "返回主页" : "设置";
        if (view == ActiveView.Log)
        {
            UpdateLogNames();
            if (Selected != null) LogNames.SelectedItem = Selected.Name;
            RefreshLog();
        }
    }

    private void UpdateLogNames()
    {
        string? previous = LogNames.SelectedItem as string;
        string[] names = items.Select(d => d.Name).Concat(settings.Distributions.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!names.SequenceEqual((LogNames.ItemsSource as IEnumerable<string>) ?? Array.Empty<string>()))
            LogNames.ItemsSource = names;
        LogNames.SelectedItem = names.FirstOrDefault(n => n == previous) ?? names.FirstOrDefault();
    }

    private void RefreshLog()
    {
        try { LogText.Text = LogNames.SelectedItem is string name ? log.Read(name) : ""; LogText.ScrollToEnd(); }
        catch (Exception ex) { LogText.Text = "读取日志失败：" + ex.Message; }
    }

    private void RebuildTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开管理器", null, (_, _) => Dispatcher.Invoke(ShowWindow));
        foreach (var d in items)
        {
            var row = MakeRow(d);
            var sub = new Forms.ToolStripMenuItem(d.Name);
            foreach (var op in new[] { Operation.Start, Operation.Stop, Operation.Restart, Operation.Terminal, Operation.Folder, Operation.CopyIp, Operation.Installation })
            {
                var item = new Forms.ToolStripMenuItem(op switch { Operation.Start => row.StartLabel, Operation.Stop => "停止", Operation.Restart => "重启", Operation.Terminal => "打开终端", Operation.Folder => "打开文件夹", Operation.Installation => "安装位置", _ => "复制 IP" });
                item.Enabled = op == Operation.Start ? row.CanStart : op == Operation.Installation ? row.CanEdit : row.CanStop;
                item.Click += (_, _) => Dispatcher.InvokeAsync(async () => { if (op is Operation.Stop or Operation.Restart) ShowWindow(); await Perform(d, op); });
                sub.DropDownItems.Add(item);
            }
            var exportItem = new Forms.ToolStripMenuItem("导出…") { Enabled = row.CanEdit };
            exportItem.Click += (_, _) => Dispatcher.InvokeAsync(async () => { ShowWindow(); await ExportDistribution(d); });
            sub.DropDownItems.Add(exportItem);
            var compactItem = new Forms.ToolStripMenuItem("压缩磁盘") { Enabled = row.CanCompact };
            compactItem.Click += (_, _) => Dispatcher.InvokeAsync(async () => { ShowWindow(); await CompactDistribution(d); });
            sub.DropDownItems.Add(compactItem);
            menu.Items.Add(sub);
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出程序", null, (_, _) => Dispatcher.InvokeAsync(RequestExit));
        var old = tray.ContextMenuStrip;
        if (old?.Visible == true) { menu.Dispose(); return; }
        tray.ContextMenuStrip = menu;
        old?.Dispose();
    }

    private void ShowWindow() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
    private bool CanStopAll => !importing && !stoppingAll && !exitPending && !queryFailed &&
        busy.Count == 0 && items.Any(d => d.State == DistributionState.Running);

    private async Task StopAll()
    {
        if (!CanStopAll) return;
        stoppingAll = true;
        timer.Stop();
        Render();
        try
        {
            while (refreshing) await Task.Delay(50);
            var targets = (await discovery.QueryAsync()).Where(d => d.State == DistributionState.Running).ToArray();
            if (targets.Length == 0)
            {
                SetStatus("没有运行中的发行版", true);
                return;
            }

            string names = string.Join("、", targets.Select(d => d.Name));
            if (MessageBox.Show(this,
                $"确定停止以下全部运行中的发行版？这将结束其中正在运行的程序。\n\n{names}",
                "全部停止", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            SetStatus($"正在停止 {targets.Length} 个发行版…");
            await Task.WhenAll(runtimeTasks.Values.Concat(ipTasks.Values).ToArray());
            var errors = new List<string>();
            foreach (var distribution in targets)
            {
                if (await StopDistribution(distribution) is string error) errors.Add(error);
            }

            if (errors.Count == 0) SetStatus($"已停止 {targets.Length} 个发行版", true);
            else Notify("全部停止未完成：" + string.Join("；", errors));
        }
        catch (Exception ex) { Notify("全部停止失败：" + ex.Message); }
        finally
        {
            stoppingAll = false;
            timer.Start();
            await Refresh();
            Render();
        }
    }

    private async Task RequestExit()
    {
        if (exiting || exitPending) return;
        if (importing || stoppingAll || busy.Count != 0) { Notify("发行版操作进行中，请稍后退出。"); return; }
        exitPending = true;
        timer.Stop();
        ExitButton.IsEnabled = false;
        Render();
        try
        {
            await Task.WhenAll(runtimeTasks.Values.Concat(ipTasks.Values).ToArray());
            var managed = await engine.ManagedForExit();
            if (managed.Count != 0)
            {
                ShowWindow();
                string names = string.Join("、", managed.Select(d => d.Name));
                if (MessageBox.Show(this, $"退出程序将停止以下由管理器启动的发行版，并结束其中正在运行的程序：\n\n{names}\n\n确定退出吗？",
                    "退出 WSL Manager", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

                SetStatus("正在停止受管理的发行版…");
                var failures = await Task.WhenAll(managed.Select(StopDistribution));
                var errors = failures.OfType<string>().ToArray();
                if (errors.Length != 0)
                {
                    Notify("退出未完成：" + string.Join("；", errors));
                    return;
                }
            }
            exiting = true;
            Close();
        }
        catch (Exception ex) { Notify("无法完成退出：" + ex.Message); }
        finally
        {
            if (!exiting)
            {
                exitPending = false;
                ExitButton.IsEnabled = true;
                timer.Start();
                await Refresh();
                Render();
            }
        }
    }

    private async Task<string?> StopDistribution(Distribution distribution)
    {
        busy[distribution.Name] = "停止中";
        Render();
        try
        {
            await engine.Execute(distribution.Name, Operation.Stop, settings.For(distribution).Mode);
            items = items.Select(d => string.Equals(d.Name, distribution.Name, StringComparison.OrdinalIgnoreCase)
                ? d with { State = DistributionState.Stopped } : d).ToArray();
            RuntimeFor(distribution).Reset();
            IpFor(distribution).Reset();
            return null;
        }
        catch (Exception ex) { return $"{distribution.Name}：{ex.Message}"; }
        finally { busy.Remove(distribution.Name); Render(); }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal) { settings.Left = Left; settings.Top = Top; settings.Width = Width; settings.Height = Height; }
        Persist();
        if (exiting) return;
        e.Cancel = true;
        if (exitPending) return;
        if (settings.Tray) Hide();
        else Dispatcher.BeginInvoke(async () => await RequestExit());
    }
}
