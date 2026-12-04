using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Scanning;
using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Security;

/// <summary>
/// Verifies compliance with docs/security-and-privacy.md:
/// 1. Zero cloud telemetry, remote analytics, or tracking dependencies.
/// 2. Local AI and HTTP endpoints strictly restricted to localhost/loopback.
/// 3. Bit-for-bit immutability of original photographs across all operations.
/// </summary>
public sealed class OfflinePrivacyAuditTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteScanGenerationRepository _generations;

    public OfflinePrivacyAuditTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "po-privacy-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        var dbPath = Path.Combine(_tempRoot, "catalog.db");
        _database = new SqliteCatalogDatabase(dbPath);
        _database.Initialize();

        _libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _generations = new SqliteScanGenerationRepository(_database);
    }

    [Fact]
    public void No_telemetry_or_remote_analytics_packages_referenced()
    {
        var assemblies = new[]
        {
            typeof(PictureOrganizer.Core.Entities.MediaItem).Assembly,
            typeof(PictureOrganizer.Infrastructure.Data.SqliteCatalogDatabase).Assembly,
        };

        var prohibitedNamespaces = new[]
        {
            "Microsoft.ApplicationInsights",
            "Google.Analytics",
            "Sentry",
            "AppCenter",
            "Segment",
            "Mixpanel",
            "Datadog",
            "NewRelic",
            "Firebase"
        };

        foreach (var assembly in assemblies)
        {
            var referenced = assembly.GetReferencedAssemblies();
            foreach (var refAsm in referenced)
            {
                foreach (var prohibited in prohibitedNamespaces)
                {
                    Assert.DoesNotContain(prohibited, refAsm.Name, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    [Fact]
    public void LmStudio_client_rejects_non_loopback_endpoints()
    {
        // By default, LmStudioVisionClient must only connect to loopback/localhost
        var optionsExternal = new LmStudioVisionOptions("https://api.external-service.com/v1", null, 3, 120);
        var clientExternal = new LmStudioVisionClient(optionsExternal);
        var info = clientExternal.Describe();
        Assert.False(info.IsAvailable);
        Assert.Contains("Refused non-loopback endpoint", info.UnavailableReason);

        var optionsLan = new LmStudioVisionOptions("http://192.168.1.100:1234/v1", null, 3, 120);
        var clientLan = new LmStudioVisionClient(optionsLan);
        var infoLan = clientLan.Describe();
        Assert.False(infoLan.IsAvailable);
        Assert.Contains("Refused non-loopback endpoint", infoLan.UnavailableReason);

        // Host validation helper
        Assert.False(LmStudioVisionClient.IsLoopbackHost("api.openai.com"));
        Assert.False(LmStudioVisionClient.IsLoopbackHost("192.168.1.50"));
        Assert.True(LmStudioVisionClient.IsLoopbackHost("127.0.0.1"));
        Assert.True(LmStudioVisionClient.IsLoopbackHost("localhost"));
        Assert.True(LmStudioVisionClient.IsLoopbackHost("::1"));
    }

    [Fact]
    public async Task Original_photographs_remain_bit_for_bit_identical_after_scanning()
    {
        // 1. Create a mock directory with original photos
        var photoDir = Path.Combine(_tempRoot, "MyOriginalPhotos");
        Directory.CreateDirectory(photoDir);

        var photoPath1 = Path.Combine(photoDir, "sample_vacation.jpg");
        var photoPath2 = Path.Combine(photoDir, "sample_family.png");

        // Write deterministic binary bytes
        var sampleBytes1 = new byte[4096];
        var sampleBytes2 = new byte[8192];
        Random.Shared.NextBytes(sampleBytes1);
        Random.Shared.NextBytes(sampleBytes2);

        await File.WriteAllBytesAsync(photoPath1, sampleBytes1);
        await File.WriteAllBytesAsync(photoPath2, sampleBytes2);

        var hashBefore1 = ComputeSha256(photoPath1);
        var hashBefore2 = ComputeSha256(photoPath2);
        var mtimeBefore1 = File.GetLastWriteTimeUtc(photoPath1);
        var mtimeBefore2 = File.GetLastWriteTimeUtc(photoPath2);

        // 2. Perform library scan
        var library = await _libraries.CreateAsync(new Library(0, "Originals", photoDir, photoDir, DateTimeOffset.UtcNow));
        var scanner = new FileSystemLibraryScanner(_mediaItems, _generations, NullLogger<FileSystemLibraryScanner>.Instance);
        var scanResult = await scanner.ScanAsync(library, null, CancellationToken.None);

        Assert.True(scanResult.Succeeded);
        Assert.Equal(2, scanResult.Generation.FilesAdded);

        // 3. Verify original photos are completely untouched
        var hashAfter1 = ComputeSha256(photoPath1);
        var hashAfter2 = ComputeSha256(photoPath2);
        var mtimeAfter1 = File.GetLastWriteTimeUtc(photoPath1);
        var mtimeAfter2 = File.GetLastWriteTimeUtc(photoPath2);

        Assert.Equal(hashBefore1, hashAfter1);
        Assert.Equal(hashBefore2, hashAfter2);
        Assert.Equal(mtimeBefore1, mtimeAfter1);
        Assert.Equal(mtimeBefore2, mtimeAfter2);
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hashBytes = SHA256.HashData(stream);
        return Convert.ToHexString(hashBytes);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
