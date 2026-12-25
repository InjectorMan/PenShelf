using Avalonia.Media.Imaging;
using PenShelf.Core;
using PenShelf.Core.Images;

namespace PenShelf.App.ViewModels;

/// <summary>Downloads (via <see cref="CoverCache"/>) and decodes cover images.</summary>
public static class CoverLoader
{
    /// <summary>List thumbnails (shown at 48 px).</summary>
    public const int SmallWidth = 96;

    /// <summary>Cards of the library (shown at about 160 px); sharp on a Retina display.</summary>
    public const int CardWidth = 360;

    /// <summary>Hover preview (shown at 300 px); 600 px keeps it sharp at 200 % display scaling.</summary>
    public const int LargeWidth = 600;

    // Large previews are kept only for the last few hovered books instead of in every row,
    // otherwise moving the mouse over the whole catalog would keep hundreds of MB of bitmaps alive.
    private static readonly LruCache<string, Bitmap> LargeCovers = new(12);

    /// <summary>Returns null when the image cannot be downloaded or decoded; the row then keeps its placeholder.</summary>
    public static async Task<Bitmap?> LoadAsync(CoverCache cache, string url, int decodeWidth = SmallWidth)
    {
        var path = await cache.GetAsync(url);
        if (path is null) return null;

        return await Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, decodeWidth);
            }
            catch (Exception ex)
            {
                if (ex is not IOException) cache.Reject(url); // a corrupt or unsupported image
                return null;
            }
        });
    }

    public static Bitmap? TryGetLarge(string url) => LargeCovers.TryGet(url, out var bitmap) ? bitmap : null;

    public static async Task<Bitmap?> LoadLargeAsync(CoverCache cache, string url)
    {
        if (TryGetLarge(url) is { } cached) return cached;
        var bitmap = await LoadAsync(cache, url, LargeWidth);
        if (bitmap is not null) LargeCovers.Set(url, bitmap);
        return bitmap;
    }
}
