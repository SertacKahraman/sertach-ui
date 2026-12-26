using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SertachUI.Native;

namespace SertachUI.Services;

internal readonly record struct ZoneLuminanceState(
    bool LeftLightBackdrop,
    bool CenterLightBackdrop,
    bool RightLightBackdrop,
    bool LeftBusyBackdrop = false,
    bool RightBusyBackdrop = false,
    double LeftMeanLum = 0.0,
    double RightMeanLum = 0.0);

/// <summary>
/// Samples tiny 2px edge strips behind the 100% transparent navbar (top/bottom margins free of text/icons)
/// using LockBits direct memory read (zero per-pixel GetPixel overhead), WCAG 2.1 linearized relative
/// luminance, per-zone variance detection, and hysteresis so icons/text stay legible across every wallpaper.
/// </summary>
internal sealed class BackdropLuminanceService : IDisposable
{
    private const double SwitchToDarkFgThreshold = 0.50;
    private const double SwitchToLightFgThreshold = 0.40;

    private static readonly double[] SrgbToLinear = BuildSrgbLookup();

    private static double[] BuildSrgbLookup()
    {
        var lut = new double[256];
        for (int i = 0; i < 256; i++)
        {
            double c = i / 255.0;
            lut[i] = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return lut;
    }

    private Bitmap? _stripBitmap;
    private byte[]? _pixelBuffer;
    private int _stripWidth;

    public ZoneLuminanceState Current { get; private set; } = new(false, false, false);

    public bool Sample(Win32Native.RECT barPhysicalRect)
    {
        int width = barPhysicalRect.Right - barPhysicalRect.Left;
        int height = barPhysicalRect.Bottom - barPhysicalRect.Top;
        if (width < 200 || height < 24) return false;

        try
        {
            if (_stripBitmap == null || _stripWidth != width)
            {
                _stripBitmap?.Dispose();
                _stripBitmap = new Bitmap(width, 4, PixelFormat.Format32bppArgb);
                _stripWidth = width;
                _pixelBuffer = null;
            }

            using (var gfx = Graphics.FromImage(_stripBitmap))
            {
                gfx.CopyFromScreen(
                    barPhysicalRect.Left,
                    barPhysicalRect.Top + 2,
                    0,
                    0,
                    new Size(width, 2),
                    CopyPixelOperation.SourceCopy);

                gfx.CopyFromScreen(
                    barPhysicalRect.Left,
                    barPhysicalRect.Bottom - 4,
                    0,
                    2,
                    new Size(width, 2),
                    CopyPixelOperation.SourceCopy);
            }

            var lockRect = new Rectangle(0, 0, width, 4);
            var data = _stripBitmap.LockBits(lockRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int stride = Math.Abs(data.Stride);
            int totalBytes = stride * 4;
            if (_pixelBuffer == null || _pixelBuffer.Length < totalBytes)
            {
                _pixelBuffer = new byte[totalBytes];
            }

            try
            {
                Marshal.Copy(data.Scan0, _pixelBuffer, 0, totalBytes);
            }
            finally
            {
                _stripBitmap.UnlockBits(data);
            }

            int leftEnd = width < 700 ? Math.Max(120, width / 3) : Math.Min(220, width / 4);
            int centerStart = width / 3;
            int centerEnd = (width * 2) / 3;
            int rightStart = Math.Max(width - 360, (width * 3) / 4);

            var (leftLum, leftStd) = MeasureRegion(_pixelBuffer, stride, width, 10, leftEnd);
            var (centerLum, centerStd) = MeasureRegion(_pixelBuffer, stride, width, centerStart, centerEnd);
            var (rightLum, rightStd) = MeasureRegion(_pixelBuffer, stride, width, rightStart, width - 10);

            bool nextLeft = ApplyHysteresis(Current.LeftLightBackdrop, leftLum, leftStd);
            bool nextCenter = ApplyHysteresis(Current.CenterLightBackdrop, centerLum, centerStd);
            bool nextRight = ApplyHysteresis(Current.RightLightBackdrop, rightLum, rightStd);
            bool nextLeftBusy = IsBusyZone(leftLum, leftStd);
            bool nextRightBusy = IsBusyZone(rightLum, rightStd);

            var next = new ZoneLuminanceState(nextLeft, nextCenter, nextRight, nextLeftBusy, nextRightBusy, leftLum, rightLum);
            if (next != Current)
            {
                Current = next;
                return true;
            }
        }
        catch
        {
            // Ignore transient desktop lock / UAC secure desktop screen-capture errors
        }

        return false;
    }

    private static bool IsBusyZone(double meanLum, double stdDev) =>
        (meanLum >= 0.20 && meanLum <= 0.62) || stdDev > 0.12;

    private static bool ApplyHysteresis(bool currentlyLightBackdrop, double lum, double stdDev)
    {
        // Split light/dark zones (e.g. bright patch next to dark rust) stay in white-fg mode with subtle top fade
        if (stdDev > 0.14 && lum < 0.62) return false;
        if (!currentlyLightBackdrop && lum > SwitchToDarkFgThreshold) return true;
        if (currentlyLightBackdrop && lum < SwitchToLightFgThreshold) return false;
        return currentlyLightBackdrop;
    }

    private static (double Mean, double StdDev) MeasureRegion(byte[] bgra, int stride, int width, int xStart, int xEnd)
    {
        int start = Math.Clamp(xStart, 0, width - 1);
        int end = Math.Clamp(xEnd, start + 1, width);
        int step = Math.Max(4, (end - start) / 20);

        double sum = 0;
        double sumSq = 0;
        int count = 0;

        for (int y = 0; y < 4; y++)
        {
            int rowBase = y * stride;
            for (int x = start; x < end; x += step)
            {
                int idx = rowBase + (x << 2);
                double lum = 0.2126 * SrgbToLinear[bgra[idx + 2]]
                    + 0.7152 * SrgbToLinear[bgra[idx + 1]]
                    + 0.0722 * SrgbToLinear[bgra[idx]];
                sum += lum;
                sumSq += lum * lum;
                count++;
            }
        }

        if (count == 0) return (0.0, 0.0);
        double mean = sum / count;
        double variance = Math.Max(0.0, (sumSq / count) - mean * mean);
        return (mean, Math.Sqrt(variance));
    }

    public void Dispose()
    {
        _stripBitmap?.Dispose();
        _stripBitmap = null;
        _pixelBuffer = null;
    }
}
