using System;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using T3Quota.Core;

namespace T3Quota.App;

internal static class TrayIconRenderer
{
    public static Drawing.Icon RenderGaugeIcon(GaugeLevel level, bool taskbarDark, bool isLow, bool monochrome)
    {
        const int size = 32;
        using var bitmap = new Drawing.Bitmap(size, size, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality;
            g.Clear(Drawing.Color.Transparent);

            var primaryColor = taskbarDark
                ? Drawing.Color.FromArgb(242, 244, 248)
                : Drawing.Color.FromArgb(28, 30, 34);
            var trackColor = taskbarDark
                ? Drawing.Color.FromArgb(92, 242, 244, 248)
                : Drawing.Color.FromArgb(72, 28, 30, 34);
            var accentColor = isLow && !monochrome
                ? Drawing.Color.FromArgb(245, 158, 11)
                : primaryColor;

            // GDI+ angles: 0 deg = 3 o'clock, positive = clockwise.
            // Sweep from 140 deg (lower-left) clockwise by 260 deg to 40 deg (lower-right).
            const float startDeg = 140f;
            const float sweepDeg = 260f;
            var fraction = level switch
            {
                GaugeLevel.Level100 => 1.0f,
                GaugeLevel.Level67 => 0.67f,
                GaugeLevel.Level33 => 0.33f,
                _ => 0.0f
            };

            var cx = size / 2f;
            var cy = size / 2f + 1.5f;
            var radius = 11.2f;
            var arcRect = new Drawing.RectangleF(cx - radius, cy - radius, radius * 2f, radius * 2f);

            using (var trackPen = new Drawing.Pen(trackColor, 2.8f)
            {
                StartCap = Drawing2D.LineCap.Round,
                EndCap = Drawing2D.LineCap.Round
            })
            {
                g.DrawArc(trackPen, arcRect, startDeg, sweepDeg);
            }

            if (fraction > 0.02f)
            {
                using var fillPen = new Drawing.Pen(accentColor, 2.8f)
                {
                    StartCap = Drawing2D.LineCap.Round,
                    EndCap = Drawing2D.LineCap.Round
                };
                g.DrawArc(fillPen, arcRect, startDeg, sweepDeg * fraction);
            }

            // Calibration dots around inner dial
            var dotRadius = 7.4f;
            using (var dotBrush = new Drawing.SolidBrush(trackColor))
            {
                for (var step = 0; step <= 4; step++)
                {
                    var deg = startDeg + sweepDeg * (step / 4f);
                    var rad = deg * MathF.PI / 180f;
                    var dx = cx + MathF.Cos(rad) * dotRadius;
                    var dy = cy + MathF.Sin(rad) * dotRadius;
                    g.FillEllipse(dotBrush, dx - 1.0f, dy - 1.0f, 2.0f, 2.0f);
                }
            }

            // Precision needle pointing to active level
            var needleDeg = startDeg + sweepDeg * fraction;
            var needleRad = needleDeg * MathF.PI / 180f;
            var tipX = cx + MathF.Cos(needleRad) * 8.2f;
            var tipY = cy + MathF.Sin(needleRad) * 8.2f;

            using (var needlePen = new Drawing.Pen(accentColor, 2.4f)
            {
                StartCap = Drawing2D.LineCap.Round,
                EndCap = Drawing2D.LineCap.Round
            })
            {
                g.DrawLine(needlePen, cx, cy, tipX, tipY);
            }

            using var hubBrush = new Drawing.SolidBrush(accentColor);
            g.FillEllipse(hubBrush, cx - 2.4f, cy - 2.4f, 4.8f, 4.8f);
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var tempIcon = Drawing.Icon.FromHandle(hIcon);
            return (Drawing.Icon)tempIcon.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }
}
