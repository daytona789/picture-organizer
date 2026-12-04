using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media.Imaging;

namespace PictureOrganizer.App.Services;

/// <summary>
/// Thread-safe, two-tier LRU texture cache for WPF bitmap images (ADR 0041).
/// Tier 1: Strong LRU cache bounded by item count and estimated unmanaged byte footprint.
/// Tier 2: Weak-reference cache that rescues images still referenced by WPF visual containers without disk I/O.
/// </summary>
public sealed class BitmapLruCache
{
    public static BitmapLruCache Default { get; } = new(maxCapacity: 1200, maxSizeBytes: 192 * 1024 * 1024);

    private readonly object _sync = new();
    private readonly int _maxCapacity;
    private readonly long _maxSizeBytes;
    private readonly Dictionary<string, LinkedListNode<CacheItem>> _map;
    private readonly LinkedList<CacheItem> _lruList = new();
    private readonly ConcurrentDictionary<string, WeakReference<BitmapSource>> _weakMap = new(StringComparer.OrdinalIgnoreCase);

    private long _currentEstimatedBytes;
    private long _hits;
    private long _misses;

    public BitmapLruCache(int maxCapacity = 1200, long maxSizeBytes = 192 * 1024 * 1024)
    {
        _maxCapacity = Math.Max(10, maxCapacity);
        _maxSizeBytes = Math.Max(1024 * 1024, maxSizeBytes);
        _map = new Dictionary<string, LinkedListNode<CacheItem>>(StringComparer.OrdinalIgnoreCase);
    }

    public int MaxCapacity => _maxCapacity;

    public long MaxSizeBytes => _maxSizeBytes;

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _map.Count;
            }
        }
    }

    public long EstimatedSizeBytes
    {
        get
        {
            lock (_sync)
            {
                return _currentEstimatedBytes;
            }
        }
    }

    public double EstimatedSizeMb => EstimatedSizeBytes / (1024.0 * 1024.0);

    public long Hits => Interlocked.Read(ref _hits);

    public long Misses => Interlocked.Read(ref _misses);

    public double HitRatio
    {
        get
        {
            var hits = Hits;
            var total = hits + Misses;
            return total > 0 ? (double)hits / total : 0.0;
        }
    }

    /// <summary>
    /// Retrieves a cached bitmap or loads and caches it from the specified file path.
    /// </summary>
    public BitmapSource? GetOrLoad(string filePath, int decodePixelWidth = 0, int decodePixelHeight = 0)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var cacheKey = FormatKey(filePath, decodePixelWidth, decodePixelHeight);

        lock (_sync)
        {
            if (_map.TryGetValue(cacheKey, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                Interlocked.Increment(ref _hits);
                return node.Value.Bitmap;
            }
        }

        // Check weak cache (Tier 2)
        if (_weakMap.TryGetValue(cacheKey, out var weakRef) && weakRef.TryGetTarget(out var cachedBitmap))
        {
            Put(cacheKey, cachedBitmap);
            Interlocked.Increment(ref _hits);
            return cachedBitmap;
        }

        Interlocked.Increment(ref _misses);

        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad; // Release file handle immediately.
            bitmap.UriSource = new Uri(filePath, UriKind.Absolute);

            if (decodePixelWidth > 0)
            {
                bitmap.DecodePixelWidth = decodePixelWidth;
            }

            if (decodePixelHeight > 0)
            {
                bitmap.DecodePixelHeight = decodePixelHeight;
            }

            bitmap.EndInit();
            bitmap.Freeze(); // Cross-thread safety + no dispatcher affinity.

            Put(cacheKey, bitmap);
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Attempts to retrieve an item from strong or weak cache without disk I/O.
    /// </summary>
    public bool TryGet(string filePath, out BitmapSource? bitmap, int decodePixelWidth = 0, int decodePixelHeight = 0)
    {
        var cacheKey = FormatKey(filePath, decodePixelWidth, decodePixelHeight);

        lock (_sync)
        {
            if (_map.TryGetValue(cacheKey, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                Interlocked.Increment(ref _hits);
                bitmap = node.Value.Bitmap;
                return true;
            }
        }

        if (_weakMap.TryGetValue(cacheKey, out var weakRef) && weakRef.TryGetTarget(out var cached))
        {
            Put(cacheKey, cached);
            Interlocked.Increment(ref _hits);
            bitmap = cached;
            return true;
        }

        Interlocked.Increment(ref _misses);
        bitmap = null;
        return false;
    }

    /// <summary>
    /// Explicitly puts a bitmap into the cache.
    /// </summary>
    public void Put(string key, BitmapSource bitmap)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(bitmap);

        var estimatedBytes = EstimateBytes(bitmap);

        lock (_sync)
        {
            if (_map.TryGetValue(key, out var existingNode))
            {
                _lruList.Remove(existingNode);
                _currentEstimatedBytes -= existingNode.Value.EstimatedBytes;
            }

            var item = new CacheItem(key, bitmap, estimatedBytes);
            var newNode = _lruList.AddFirst(item);
            _map[key] = newNode;
            _currentEstimatedBytes += estimatedBytes;

            _weakMap[key] = new WeakReference<BitmapSource>(bitmap);

            // Evict if over capacity or byte budget
            while (_map.Count > _maxCapacity || (_currentEstimatedBytes > _maxSizeBytes && _map.Count > 1))
            {
                var oldest = _lruList.Last;
                if (oldest is null)
                {
                    break;
                }

                _lruList.RemoveLast();
                _map.Remove(oldest.Value.Key);
                _currentEstimatedBytes -= oldest.Value.EstimatedBytes;
            }
        }
    }

    /// <summary>
    /// Evicts approximately half of the strong cache to relieve memory pressure.
    /// </summary>
    public void Trim()
    {
        lock (_sync)
        {
            var targetCount = _map.Count / 2;
            while (_map.Count > targetCount)
            {
                var oldest = _lruList.Last;
                if (oldest is null)
                {
                    break;
                }

                _lruList.RemoveLast();
                _map.Remove(oldest.Value.Key);
                _currentEstimatedBytes -= oldest.Value.EstimatedBytes;
            }
        }
    }

    /// <summary>
    /// Clears both strong and weak caches.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _lruList.Clear();
            _map.Clear();
            _currentEstimatedBytes = 0;
            _weakMap.Clear();
        }
    }

    private static string FormatKey(string filePath, int width, int height) =>
        width > 0 || height > 0
            ? $"{filePath}?w={width}&h={height}"
            : filePath;

    private static long EstimateBytes(BitmapSource bitmap)
    {
        try
        {
            var bpp = bitmap.Format.BitsPerPixel;
            var width = Math.Max(1, bitmap.PixelWidth);
            var height = Math.Max(1, bitmap.PixelHeight);
            return (long)width * height * ((bpp + 7) / 8);
        }
        catch
        {
            return 256 * 256 * 4; // Sensible default (256 KB)
        }
    }

    private sealed record CacheItem(string Key, BitmapSource Bitmap, long EstimatedBytes);
}
