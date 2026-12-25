using System.Windows;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Imaging = System.Drawing.Imaging;

namespace SideButtonTranslate.Services;

internal static class ScreenCaptureService
{
    public const int MinCaptureDimensionPx = 8;
    private const int PaddingPx = 12;

    public static Drawing.Bitmap? CapturePhysicalRect(Rect physicalRect)
    {
        int x = (int)Math.Round(physicalRect.X);
        int y = (int)Math.Round(physicalRect.Y);
        int w = (int)Math.Round(physicalRect.Width);
        int h = (int)Math.Round(physicalRect.Height);

        if (w < MinCaptureDimensionPx || h < MinCaptureDimensionPx)
            return null;

        var bmp = new Drawing.Bitmap(w, h, Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Drawing.Graphics.FromImage(bmp);
            g.CopyFromScreen(x, y, 0, 0, new Drawing.Size(w, h), Drawing.CopyPixelOperation.SourceCopy);
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            return null;
        }
    }

    public static Drawing.Bitmap PrepareForOcr(Drawing.Bitmap source, uint maxDimension)
    {
        int maxDim = maxDimension >= 256 ? (int)Math.Min(maxDimension, 4096) : 2600;
        int srcW = source.Width;
        int srcH = source.Height;

        int scale = 1;
        if (Math.Min(srcW, srcH) < 32)
            scale = 3;
        else if (srcW < 140 || srcH < 64)
            scale = 2;

        int maxScaledW = Math.Max(1, maxDim - PaddingPx * 2);
        int maxScaledH = Math.Max(1, maxDim - PaddingPx * 2);

        double factor = scale;
        if (srcW * factor > maxScaledW)
            factor = Math.Min(factor, (double)maxScaledW / srcW);
        if (srcH * factor > maxScaledH)
            factor = Math.Min(factor, (double)maxScaledH / srcH);

        int drawW = Math.Max(1, (int)Math.Round(srcW * factor));
        int drawH = Math.Max(1, (int)Math.Round(srcH * factor));
        int pad = (drawW + PaddingPx * 2 <= maxDim && drawH + PaddingPx * 2 <= maxDim) ? PaddingPx : 0;

        Drawing.Color bgColor = SampleBorderAverageColor(source);
        var target = new Drawing.Bitmap(drawW + pad * 2, drawH + pad * 2, Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Drawing.Graphics.FromImage(target);
            g.Clear(bgColor);
            g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality;
            g.CompositingQuality = Drawing2D.CompositingQuality.HighQuality;
            g.SmoothingMode = Drawing2D.SmoothingMode.HighQuality;
            g.DrawImage(source, new Drawing.Rectangle(pad, pad, drawW, drawH), new Drawing.Rectangle(0, 0, srcW, srcH), Drawing.GraphicsUnit.Pixel);
            return target;
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    private static Drawing.Color SampleBorderAverageColor(Drawing.Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        if (w <= 0 || h <= 0)
            return Drawing.Color.White;

        long r = 0, g = 0, b = 0, count = 0;
        int stepX = Math.Max(1, w / 24);
        int stepY = Math.Max(1, h / 24);

        for (int x = 0; x < w; x += stepX)
        {
            var top = bmp.GetPixel(x, 0);
            r += top.R; g += top.G; b += top.B; count++;
            if (h > 1)
            {
                var bot = bmp.GetPixel(x, h - 1);
                r += bot.R; g += bot.G; b += bot.B; count++;
            }
        }

        for (int y = 1; y < h - 1; y += stepY)
        {
            var left = bmp.GetPixel(0, y);
            r += left.R; g += left.G; b += left.B; count++;
            if (w > 1)
            {
                var right = bmp.GetPixel(w - 1, y);
                r += right.R; g += right.G; b += right.B; count++;
            }
        }

        if (count == 0)
            return Drawing.Color.White;

        return Drawing.Color.FromArgb(
            255,
            (int)(r / count),
            (int)(g / count),
            (int)(b / count));
    }
}
