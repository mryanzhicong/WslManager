using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using WslManager.Wsl;

namespace WslManager.UI;

public partial class ImportDialog : Window
{
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));
    private readonly IReadOnlyList<string> existingNames;
    private readonly string defaultRoot;
    private bool customName;
    private bool customDirectory;
    private bool syncing;

    internal string SourceFilePath => SourceBox.Text.Trim();
    internal string DistributionName => NameBox.Text.Trim();
    internal string InstallDirectory => DirectoryBox.Text.Trim();

    internal ImportDialog(Window owner, IReadOnlyList<Distribution> distributions, int theme)
    {
        Owner = owner;
        existingNames = distributions.Select(d => d.Name).ToArray();
        defaultRoot = DistributionTransfer.SuggestInstallRoot(distributions);
        InitializeComponent();
        Theme.Apply(this, theme);
        SourceInitialized += (_, _) => Theme.Apply(this, theme);
        Validate();
    }

    private void BrowseSource(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 WSL 备份文件",
            Filter = "WSL 备份文件 (*.tar;*.tar.gz;*.tgz;*.vhdx)|*.tar;*.tar.gz;*.tgz;*.vhdx|TAR 归档 (*.tar;*.tar.gz;*.tgz)|*.tar;*.tar.gz;*.tgz|WSL 2 虚拟磁盘 (*.vhdx)|*.vhdx|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        SourceBox.Text = dialog.FileName;
        if (!customName || string.IsNullOrWhiteSpace(NameBox.Text))
        {
            string suggested = DistributionTransfer.SuggestDistributionName(dialog.FileName);
            syncing = true;
            NameBox.Text = suggested;
            customName = false;
            SyncDefaultDirectory(suggested);
            syncing = false;
        }
        Validate();
    }

    private void BrowseDirectory(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择发行版安装目录"
        };
        string current = DirectoryBox.Text.Trim();
        if (Directory.Exists(current)) dialog.InitialDirectory = current;
        else if (Directory.Exists(defaultRoot)) dialog.InitialDirectory = defaultRoot;
        if (dialog.ShowDialog(this) != true) return;
        syncing = true;
        DirectoryBox.Text = dialog.FolderName;
        customDirectory = true;
        syncing = false;
        Validate();
    }

    private void SyncDefaultDirectory(string name)
    {
        if (customDirectory) return;
        string safe = name.Trim();
        DirectoryBox.Text = safe.Length == 0 || safe is "." or ".." || safe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? ""
            : Path.Combine(defaultRoot, safe);
    }

    private void InputChanged(object sender, TextChangedEventArgs e)
    {
        if (!syncing) Validate();
    }

    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (syncing) return;
        customName = !string.IsNullOrWhiteSpace(NameBox.Text);
        syncing = true;
        SyncDefaultDirectory(NameBox.Text);
        syncing = false;
        Validate();
    }

    private void DirectoryChanged(object sender, TextChangedEventArgs e)
    {
        if (syncing) return;
        customDirectory = !string.IsNullOrWhiteSpace(DirectoryBox.Text);
        Validate();
    }

    private void Validate()
    {
        string? error = null;
        if (string.IsNullOrWhiteSpace(SourceFilePath)) error = "请选择要导入的 .tar 或 .vhdx 备份文件。";
        else if (!File.Exists(SourceFilePath)) error = "找不到所选的备份文件。";
        else error = DistributionTransfer.ValidateDistributionName(DistributionName, existingNames)
                  ?? DistributionTransfer.ValidateImportTarget(InstallDirectory);

        ConfirmButton.IsEnabled = error == null;
        if (error != null)
        {
            HintText.Text = error;
            HintText.Foreground = string.IsNullOrWhiteSpace(SourceFilePath)
                ? (Brush)FindResource("TextSecondary")
                : ErrorBrush;
        }
        else
        {
            string format = DistributionTransfer.IsVhdFile(SourceFilePath)
                ? "将作为 WSL 2 虚拟磁盘 (--vhd) 导入。"
                : "将作为 TAR 归档导入为新发行版。";
            HintText.Text = format;
            HintText.Foreground = (Brush)FindResource("TextSecondary");
        }
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        Validate();
        if (!ConfirmButton.IsEnabled) return;
        DialogResult = true;
    }
}
