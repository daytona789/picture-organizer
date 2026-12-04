using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PictureOrganizer.App.Services;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class BitmapLruCacheTests
{
    private static BitmapSource CreateTestBitmap(int width = 4, int height = 4)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    [Fact]
    public void InitialState_IsCorrect()
    {
        var cache = new BitmapLruCache(maxCapacity: 50, maxSizeBytes: 2 * 1024 * 1024);

        Assert.Equal(50, cache.MaxCapacity);
        Assert.Equal(2 * 1024 * 1024, cache.MaxSizeBytes);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedSizeBytes);
        Assert.Equal(0.0, cache.EstimatedSizeMb);
        Assert.Equal(0, cache.Hits);
        Assert.Equal(0, cache.Misses);
        Assert.Equal(0.0, cache.HitRatio);
    }

    [Fact]
    public void Put_And_TryGet_RetrievesBitmap()
    {
        var cache = new BitmapLruCache(maxCapacity: 10);
        var bitmap = CreateTestBitmap(8, 8);

        cache.Put("test-image-1", bitmap);

        Assert.Equal(1, cache.Count);
        Assert.True(cache.EstimatedSizeBytes > 0);

        var found = cache.TryGet("test-image-1", out var retrieved);
        Assert.True(found);
        Assert.Same(bitmap, retrieved);
        Assert.Equal(1, cache.Hits);
        Assert.Equal(0, cache.Misses);
        Assert.Equal(1.0, cache.HitRatio);
    }

    [Fact]
    public void TryGet_Miss_UpdatesMissCount()
    {
        var cache = new BitmapLruCache(maxCapacity: 10);

        var found = cache.TryGet("non-existent", out var retrieved);

        Assert.False(found);
        Assert.Null(retrieved);
        Assert.Equal(0, cache.Hits);
        Assert.Equal(1, cache.Misses);
        Assert.Equal(0.0, cache.HitRatio);
    }

    [Fact]
    public void Eviction_ByCapacity_EvictsOldestFromStrongCache()
    {
        // Minimum capacity allowed by constructor is 10
        var cache = new BitmapLruCache(maxCapacity: 10, maxSizeBytes: 100 * 1024 * 1024);

        var bitmaps = new List<BitmapSource>();
        for (var i = 0; i < 12; i++)
        {
            var bmp = CreateTestBitmap(4, 4);
            bitmaps.Add(bmp);
            cache.Put($"key-{i}", bmp);
        }

        // Capacity is 10, so count should be capped at 10
        Assert.Equal(10, cache.Count);

        // keys 0 and 1 were evicted from strong cache to weak cache
        // But since we hold strong references in `bitmaps`, weak cache should rescue key-0 and re-promote it
        var foundKey0 = cache.TryGet("key-0", out var rescuedKey0);
        Assert.True(foundKey0);
        Assert.Same(bitmaps[0], rescuedKey0);
    }

    [Fact]
    public void Eviction_ByByteBudget_EvictsOldestItem()
    {
        // Set max capacity high, but byte budget low (1MB minimum)
        // 600x600 Bgr32 is 600*600*4 = 1,440,000 bytes (~1.37 MB)
        var cache = new BitmapLruCache(maxCapacity: 100, maxSizeBytes: 1024 * 1024);

        var bmp1 = CreateTestBitmap(600, 600);
        var bmp2 = CreateTestBitmap(600, 600);

        cache.Put("large-1", bmp1);
        Assert.Equal(1, cache.Count);

        cache.Put("large-2", bmp2);
        // large-1 exceeds byte budget and count > 1, so oldest is evicted
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Access_PromotesItemToFrontOfLru()
    {
        var cache = new BitmapLruCache(maxCapacity: 10, maxSizeBytes: 100 * 1024 * 1024);

        var bitmaps = new List<BitmapSource>();
        for (var i = 0; i < 10; i++)
        {
            var bmp = CreateTestBitmap(2, 2);
            bitmaps.Add(bmp);
            cache.Put($"key-{i}", bmp);
        }

        // Access key-0 so it becomes MRU (Most Recently Used)
        Assert.True(cache.TryGet("key-0", out _));

        // Now add an 11th item: key-1 should be evicted instead of key-0
        var newBmp = CreateTestBitmap(2, 2);
        cache.Put("key-10", newBmp);

        // Verify key-0 is still in cache
        Assert.True(cache.TryGet("key-0", out var item0));
        Assert.Same(bitmaps[0], item0);
    }

    [Fact]
    public void Trim_ReducesStrongCacheByHalf()
    {
        var cache = new BitmapLruCache(maxCapacity: 20);

        for (var i = 0; i < 10; i++)
        {
            cache.Put($"key-{i}", CreateTestBitmap(4, 4));
        }

        Assert.Equal(10, cache.Count);

        cache.Trim();

        Assert.Equal(5, cache.Count);
    }

    [Fact]
    public void Clear_EmptiesAllCachesAndResetsBytes()
    {
        var cache = new BitmapLruCache(maxCapacity: 20);

        for (var i = 0; i < 5; i++)
        {
            cache.Put($"key-{i}", CreateTestBitmap(4, 4));
        }

        Assert.Equal(5, cache.Count);
        Assert.True(cache.EstimatedSizeBytes > 0);

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedSizeBytes);
        Assert.Equal(0.0, cache.EstimatedSizeMb);
    }

    [Fact]
    public void GetOrLoad_ReturnsNullForMissingFile()
    {
        var cache = new BitmapLruCache();
        var result = cache.GetOrLoad("C:\\non_existent_folder_xyz_123\\missing.jpg");

        Assert.Null(result);
        Assert.Equal(1, cache.Misses);
    }

    [Fact]
    public void GetOrLoad_ReturnsNullForEmptyPath()
    {
        var cache = new BitmapLruCache();
        var result = cache.GetOrLoad("");

        Assert.Null(result);
    }

    [Fact]
    public void ConcurrentAccess_IsThreadSafe()
    {
        var cache = new BitmapLruCache(maxCapacity: 50);
        var iterations = 200;

        Parallel.For(0, iterations, i =>
        {
            var key = $"concurrent-{i % 20}";
            if (i % 2 == 0)
            {
                var bmp = CreateTestBitmap(2, 2);
                cache.Put(key, bmp);
            }
            else
            {
                cache.TryGet(key, out _);
            }
        });

        Assert.True(cache.Count <= 50);
        Assert.True(cache.Hits + cache.Misses >= iterations / 2);
    }
}
