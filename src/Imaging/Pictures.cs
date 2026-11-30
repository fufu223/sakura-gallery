using System.Windows.Media.Imaging;
namespace PrismShelf;

internal static class Pictures
{
    private static readonly SemaphoreSlim Slots = new(3);
    // The wall requests thumbnails from the UI thread. Only decoding runs off-thread.
    private static readonly Dictionary<string, BitmapSource> Cache = new();
    private static readonly Queue<string> Order = new();
    private static long decodedBytes;
    public static async Task<BitmapSource> Read(Photo photo, int edge, bool cache, CancellationToken token)
    {
        string key = $"{photo.FilePath}|{photo.Bytes}|{photo.Added.Ticks}|{edge}";
        if (cache && Cache.TryGetValue(key, out var found)) return found;
        await Slots.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var result = await Task.Run(() => Decode(photo, edge), token);
            token.ThrowIfCancellationRequested();
            if (cache && !Cache.ContainsKey(key))
            {
                Cache[key] = result; Order.Enqueue(key); decodedBytes += Cost(result);
                while (decodedBytes > 64L * 1024 * 1024 && Order.Count > 1)
                {
                    var old = Order.Dequeue(); decodedBytes -= Cost(Cache[old]); Cache.Remove(old);
                }
            }
            return result;
        }
        finally { Slots.Release(); }
    }
    private static long Cost(BitmapSource s) => (long)s.PixelWidth * s.PixelHeight * 4;
    private static BitmapSource Decode(Photo p, int edge)
    {
        using var stream = Library.OpenRead(p.FilePath);
        var image = new BitmapImage(); image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (edge > 0 && (p.LongEdge == 0 || p.LongEdge > edge))
        {
            if (p.Height > p.Width) image.DecodePixelHeight = edge; else image.DecodePixelWidth = edge;
        }
        image.StreamSource = stream; image.EndInit(); image.Freeze();
        return image;
    }
}
