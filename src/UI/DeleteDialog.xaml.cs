using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WslManager.Wsl;

namespace WslManager.UI;

public partial class DeleteDialog : Window
{
    private readonly string targetName;
    private readonly DispatcherTimer copiedTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    internal DeleteDialog(Window owner, Distribution distribution, string diskLabel, int theme)
    {
        Owner = owner;
        targetName = distribution.Name;
        InitializeComponent();
        Theme.Apply(this, theme);
        SourceInitialized += (_, _) => Theme.Apply(this, theme);
        copiedTimer.Tick += (_, _) => { copiedTimer.Stop(); CopiedHint.Visibility = Visibility.Collapsed; };
        Closed += (_, _) => copiedTimer.Stop();

        WarningTitle.Text = $"永久删除“{targetName}”？";
        string sizePart = diskLabel == "—" ? "所有虚拟磁盘数据" : $"虚拟磁盘数据（{diskLabel}）";
        string runningPart = distribution.State == DistributionState.Running
            ? "\n该发行版当前正在运行，删除前将先停止其中的全部程序。"
            : "";
        WarningDetail.Text = $"将执行 wsl --unregister，彻底移除该发行版及其{sizePart}。此操作不可恢复，如需保留请先导出备份。{runningPart}";
        TargetNameText.Text = targetName;
        Loaded += (_, _) => ConfirmBox.Focus();
    }

    private void CopyTargetName(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(targetName);
            CopiedHint.Visibility = Visibility.Visible;
            copiedTimer.Stop();
            copiedTimer.Start();
            ConfirmBox.Focus();
        }
        catch (Exception) { }
    }

    private void InputChanged(object sender, TextChangedEventArgs e) =>
        DeleteButton.IsEnabled = string.Equals(ConfirmBox.Text.Trim(), targetName, StringComparison.Ordinal);

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (!DeleteButton.IsEnabled) return;
        DialogResult = true;
    }
}
