using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media.Imaging;

namespace SertachUI.Services;

/// <summary>
/// Lightweight frozen icon cache for Modern Alt+Tab cards.
/// Window previews themselves are rendered directly on the GPU via DwmRegisterThumbnail
/// (zero GDI allocations, zero CPU downscaling, live minimized window support).
/// </summary>
internal static class WindowThumbnailCapture
{
    private const int MaxIconCacheEntries = 64;
    private static readonly ConcurrentDictionary<string, BitmapSource> IconCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> IconCacheOrder = new();

    public static BitmapSource? DecodeDataUrlIcon(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        if (IconCache.TryGetValue(dataUrl, out var cached)) return cached;

        try
        {
            int commaIdx = dataUrl.IndexOf(',');
            string base64 = commaIdx >= 0 ? dataUrl[(commaIdx + 1)..] : dataUrl;
            byte[] bytes = Convert.FromBase64String(base64);

            using var ms = new MemoryStream(bytes);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 48;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();

            if (IconCache.TryAdd(dataUrl, img))
            {
                IconCacheOrder.Enqueue(dataUrl);
            }
            while (IconCache.Count > MaxIconCacheEntries && IconCacheOrder.TryDequeue(out string? oldKey))
            {
                IconCache.TryRemove(oldKey, out _);
            }

            return img;
        }
        catch
        {
            return null;
        }
    }
}
