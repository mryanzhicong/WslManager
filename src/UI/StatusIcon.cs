using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WslManager.UI;

internal sealed class StatusIcon : IDisposable
{
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

    internal Icon Running { get; } = Create(running: true);
    internal Icon Stopped { get; } = Create(running: false);

    internal static Bitmap RenderBitmap(bool running, int targetSize)
    {
        int size = Math.Clamp(targetSize, 16, 128);
        int scale = size <= 32 ? 4 : 2;
        int canvas = size * scale;
        float s = canvas / 256f;

        using var hiRes = new Bitmap(canvas, canvas, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(hiRes))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);

            // 1. Four Fluent Windows tiles
            (float X, float Y, Color C1, Color C2)[] tiles = running
                ? new[]
                {
                    (10f, 10f, Color.FromArgb(96, 165, 250), Color.FromArgb(59, 130, 246)),
                    (132f, 10f, Color.FromArgb(59, 130, 246), Color.FromArgb(37, 99, 235)),
                    (10f, 132f, Color.FromArgb(37, 99, 235), Color.FromArgb(29, 78, 216)),
                    (132f, 132f, Color.FromArgb(29, 78, 216), Color.FromArgb(30, 58, 138))
                }
                : new[]
                {
                    (10f, 10f, Color.FromArgb(148, 163, 184), Color.FromArgb(116, 131, 152)),
                    (132f, 10f, Color.FromArgb(124, 139, 158), Color.FromArgb(94, 108, 128)),
                    (10f, 132f, Color.FromArgb(100, 116, 139), Color.FromArgb(71, 85, 105)),
                    (132f, 132f, Color.FromArgb(71, 85, 105), Color.FromArgb(51, 65, 85))
                };

            foreach (var tile in tiles)
            {
                var rect = new RectangleF(tile.X * s, tile.Y * s, 110f * s, 110f * s);
                FillRoundedGradient(g, rect, 26f * s, tile.C1, tile.C2);
                StrokeRounded(g, rect, 26f * s, Color.FromArgb(running ? 70 : 48, 255, 255, 255), 2.5f * s);
            }

            // 2. Soft shadow + overlapping dark Linux terminal badge
            var shadowRect = new RectangleF(84f * s, 96f * s, 162f * s, 156f * s);
            using (var shadowPath = RoundedRect(shadowRect, 38f * s))
            using (var shadowBrush = new SolidBrush(Color.FromArgb(95, 15, 23, 42)))
                g.FillPath(shadowBrush, shadowPath);

            var badgeRect = new RectangleF(86f * s, 90f * s, 160f * s, 156f * s);
            FillRoundedGradient(g, badgeRect, 36f * s,
                running ? Color.FromArgb(51, 65, 85) : Color.FromArgb(63, 72, 86),
                running ? Color.FromArgb(15, 23, 42) : Color.FromArgb(26, 32, 44));
            StrokeRounded(g, badgeRect, 36f * s, Color.FromArgb(145, 148, 163, 184), 4.5f * s);

            // 3. Crisp terminal prompt `>_` (sized for 16px-32px legibility)
            float stroke = size <= 20 ? 25f * s : 22f * s;
            using (var chevronPen = new Pen(running ? Color.White : Color.FromArgb(203, 213, 225), stroke)
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(chevronPen, new[]
                {
                    new PointF(122f * s, 138f * s),
                    new PointF(158f * s, 168f * s),
                    new PointF(122f * s, 198f * s)
                });
            }

            using (var barPen = new Pen(running ? Color.FromArgb(52, 211, 153) : Color.FromArgb(148, 163, 184), stroke)
            { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(barPen, new PointF(172f * s, 198f * s), new PointF(214f * s, 198f * s));
            }

            // 4. Refined emerald active indicator when running
            if (running)
            {
                float r = 29f * s;
                float cx = 212f * s;
                float cy = 44f * s;
                using var shadow = new SolidBrush(Color.FromArgb(95, 15, 23, 42));
                g.FillEllipse(shadow, cx - r - 2f * s, cy - r + 2f * s, (r + 2f * s) * 2, (r + 2f * s) * 2);
                using var border = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
                g.FillEllipse(border, cx - r - 6f * s, cy - r - 6f * s, (r + 6f * s) * 2, (r + 6f * s) * 2);
                using var dot = new SolidBrush(Color.FromArgb(22, 163, 74));
                g.FillEllipse(dot, cx - r, cy - r, r * 2, r * 2);
            }
        }

        var result = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(hiRes, 0, 0, size, size);
        }
        return result;
    }

    private static Icon Create(bool running)
    {
        int size = Math.Clamp(SystemInformation.SmallIconSize.Width, 16, 64);
        using var bitmap = RenderBitmap(running, size);
        IntPtr handle = bitmap.GetHicon();
        using var icon = Icon.FromHandle(handle);
        var copy = (Icon)icon.Clone();
        DestroyIcon(handle);
        return copy;
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void FillRoundedGradient(Graphics g, RectangleF rect, float radius, Color c1, Color c2)
    {
        using var path = RoundedRect(rect, radius);
        using var brush = new LinearGradientBrush(rect, c1, c2, 45f);
        g.FillPath(brush, path);
    }

    private static void StrokeRounded(Graphics g, RectangleF rect, float radius, Color color, float width)
    {
        float half = width / 2f;
        var inset = RectangleF.Inflate(rect, -half, -half);
        using var path = RoundedRect(inset, Math.Max(0f, radius - half));
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    public void Dispose() { Running.Dispose(); Stopped.Dispose(); }
}
