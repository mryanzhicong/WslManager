using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace WslManager.UI;

internal static class Theme
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    internal static void Apply(Window window, int choice)
    {
        bool dark = choice == 2 || (choice == 0 && Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)) == 0);
        string[] names = { "WinBg", "CardBg", "CardBorder", "TextPrimary", "TextSecondary", "ControlBg", "ControlBorder", "ControlHover", "Accent", "AccentSoft", "RowHover" };
        string[] colors = dark ? new[] { "#202020", "#2B2B2B", "#3A3A3A", "#F3F3F3", "#A6A6A6", "#333333", "#484848", "#3D3D3D", "#60A5FA", "#1E3A5F", "#353535" }
            : new[] { "#F3F3F3", "#FFFFFF", "#E5E5E5", "#1A1A1A", "#5F6368", "#FBFBFB", "#D4D4D4", "#F3F3F3", "#2563EB", "#EFF6FF", "#F4F5F7" };
        for (int i = 0; i < names.Length; i++) window.Resources[names[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        IntPtr handle = new WindowInteropHelper(window).Handle;
        int value = dark ? 1 : 0;
        if (handle != IntPtr.Zero) DwmSetWindowAttribute(handle, 20, ref value, sizeof(int));
    }
}
