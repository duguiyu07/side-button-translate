using System.Runtime.InteropServices;
using System.Windows;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Imaging = System.Drawing.Imaging;

namespace SideButtonTranslate.Services;

internal static class ScreenCaptureService
{
    public const int MinCaptureDimensionPx = 8;
    private const int PaddingPx = 20;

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

    public static Drawing.Bitmap PrepareForOcr(Drawing.Bitmap source, uint maxDimension) =>
        PrepareUpscaledForOcr(source, maxDimension);

    internal static bool IsDarkBackground(Drawing.Color bg)
    {
        double luma = 0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B;
        return luma < 115.0;
    }

    internal static Drawing.Bitmap PrepareUpscaledForOcr(Drawing.Bitmap source, uint maxDimension)
    {
        int maxDim = maxDimension >= 256 ? (int)Math.Min(maxDimension, 4096) : 2600;
        int srcW = source.Width;
        int srcH = source.Height;

        double targetScale;
        if (Math.Min(srcW, srcH) < 48)
            targetScale = 3.0;
        else if (Math.Max(srcW, srcH) < 1100)
            targetScale = 2.0;
        else if (Math.Max(srcW, srcH) < 1600)
            targetScale = 1.5;
        else
            targetScale = 1.0;

        int maxScaledW = Math.Max(1, maxDim - PaddingPx * 2);
        int maxScaledH = Math.Max(1, maxDim - PaddingPx * 2);

        double factor = targetScale;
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

    internal static Drawing.Bitmap PrepareEnhancedForOcr(Drawing.Bitmap source, uint maxDimension, bool? forceInvert = null)
    {
        bool invert = forceInvert ?? IsDarkBackground(SampleBorderAverageColor(source));
        var bmp = PrepareUpscaledForOcr(source, maxDimension);
        try
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int pixelCount = w * h;
            if (pixelCount <= 0)
                return bmp;

            var rect = new Drawing.Rectangle(0, 0, w, h);
            Imaging.BitmapData data = bmp.LockBits(rect, Imaging.ImageLockMode.ReadWrite, Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                int rowBytes = w * 4;
                byte[] bgra = new byte[rowBytes * h];
                if (data.Stride == rowBytes)
                {
                    Marshal.Copy(data.Scan0, bgra, 0, bgra.Length);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(data.Scan0 + y * data.Stride, bgra, y * rowBytes, rowBytes);
                }

                byte[] gray = new byte[pixelCount];
                int[] hist = new int[256];
                for (int i = 0; i < pixelCount; i++)
                {
                    int off = i * 4;
                    int b = bgra[off];
                    int g = bgra[off + 1];
                    int r = bgra[off + 2];
                    int luma = (int)(0.2126 * r + 0.7152 * g + 0.0722 * b + 0.5);
                    if (luma < 0) luma = 0;
                    else if (luma > 255) luma = 255;

                    byte val = invert ? (byte)(255 - luma) : (byte)luma;
                    gray[i] = val;
                    hist[val]++;
                }

                // 1st–99th percentile contrast stretch when dynamic range benefits
                int loTarget = Math.Max(1, pixelCount / 100);
                int hiTarget = Math.Max(loTarget, pixelCount - loTarget);
                int cumulative = 0;
                int lo = 0;
                int hi = 255;
                bool foundLo = false;
                for (int v = 0; v < 256; v++)
                {
                    cumulative += hist[v];
                    if (!foundLo && cumulative >= loTarget)
                    {
                        lo = v;
                        foundLo = true;
                    }
                    if (cumulative >= hiTarget)
                    {
                        hi = v;
                        break;
                    }
                }

                if (hi - lo >= 24 && (lo > 8 || hi < 247))
                {
                    byte[] lut = new byte[256];
                    double span = hi - lo;
                    for (int v = 0; v < 256; v++)
                    {
                        int mapped = (int)Math.Round((v - lo) * 255.0 / span);
                        lut[v] = (byte)Math.Clamp(mapped, 0, 255);
                    }
                    for (int i = 0; i < pixelCount; i++)
                        gray[i] = lut[gray[i]];
                }

                // Gentle 3x3 Gaussian unsharp mask for crisp strokes after upscaling
                byte[] output = new byte[pixelCount];
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    int yUp = y > 0 ? (y - 1) * w : row;
                    int yDn = y + 1 < h ? (y + 1) * w : row;
                    for (int x = 0; x < w; x++)
                    {
                        int xL = x > 0 ? x - 1 : x;
                        int xR = x + 1 < w ? x + 1 : x;

                        int c = gray[row + x];
                        int blur = (
                            4 * c +
                            2 * (gray[yUp + x] + gray[yDn + x] + gray[row + xL] + gray[row + xR]) +
                            gray[yUp + xL] + gray[yUp + xR] + gray[yDn + xL] + gray[yDn + xR]) >> 4;

                        int sharp = c + (int)((c - blur) * 0.55);
                        output[row + x] = (byte)Math.Clamp(sharp, 0, 255);
                    }
                }

                for (int i = 0; i < pixelCount; i++)
                {
                    int off = i * 4;
                    byte v = output[i];
                    bgra[off] = v;
                    bgra[off + 1] = v;
                    bgra[off + 2] = v;
                    bgra[off + 3] = 255;
                }

                if (data.Stride == rowBytes)
                {
                    Marshal.Copy(bgra, 0, data.Scan0, bgra.Length);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(bgra, y * rowBytes, data.Scan0 + y * data.Stride, rowBytes);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    internal static Drawing.Color SampleBorderAverageColor(Drawing.Bitmap bmp)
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
