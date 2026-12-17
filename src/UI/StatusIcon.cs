using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace WslManager.UI;

internal sealed class StatusIcon : IDisposable
{
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
    internal Icon Running { get; } = Create(Color.FromArgb(22, 163, 74));
    internal Icon Stopped { get; } = Create(Color.FromArgb(110, 118, 129));
    private static Icon Create(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        graphics.FillEllipse(brush, 2, 2, 28, 28);
        using var pen = new Pen(Color.White, 2.5f);
        graphics.DrawLines(pen, new[] { new Point(8, 10), new Point(14, 16), new Point(8, 22) });
        graphics.DrawLine(pen, 16, 22, 24, 22);
        IntPtr handle = bitmap.GetHicon();
        using var icon = Icon.FromHandle(handle);
        var copy = (Icon)icon.Clone(); DestroyIcon(handle); return copy;
    }
    public void Dispose() { Running.Dispose(); Stopped.Dispose(); }
}
