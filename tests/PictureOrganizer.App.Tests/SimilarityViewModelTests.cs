using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using Xunit;

namespace PictureOrganizer.App.Tests;

/// <summary>
/// Similarity review page behavior (ADR 0014): scan lifecycle, threshold plumbing,
/// cancellation status, and the scanning guard. Groups are presented read-only.
/// </summary>
public sealed class SimilarityViewModelTests
{
    private readonly FakeSimilarityScanner _scanner = new();

    private readonly InMemoryLibraryRepository _libraries = new();

    public SimilarityViewModelTests()
    {
        _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: @"C:\photos",
            NormalizedRootPath: CatalogPaths.Normalize(@"C:\photos"),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Scan_populates_groups_with_largest_first_and_summary()
    {
        var big = MakeItem("big.jpg", fileSize: 2_097_152, width: 4000, height: 3000);
        var small = MakeItem("small.jpg", fileSize: 524_288, width: 2000, height: 1500);
        _scanner.ResultToReturn = new SimilarityScanResult(
            [new SimilarityGroup([big, small])],
            FilesHashed: 2,
            FilesReused: 0,
            FilesSkipped: 0);

        var vm = await CreateStartedViewModelAsync();

        var group = Assert.Single(vm.Groups);
        Assert.Equal(2, group.MemberCount);
        Assert.True(group.Items[0].IsLargest); // Biggest pixel count leads.
        Assert.Equal("4,000 × 3,000", group.LargestResolutionText);
        Assert.Equal("512.0 KB", group.RedundantText); // Total minus the largest member.
        Assert.Contains("similar group", vm.StatusMessage);
        Assert.Contains("nothing was changed", vm.StatusMessage); // Review-only promise.
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task Balanced_is_default_threshold_and_flows_to_scanner()
    {
        var vm = await CreateStartedViewModelAsync();

        Assert.Equal(SimilarityThreshold.Balanced, Assert.Single(_scanner.RequestedThresholds));

        vm.SelectedThreshold = vm.ThresholdChoices.Single(choice => choice.Name == "Loose");
        await vm.StartScanCommand.ExecuteAsync(null);

        Assert.Equal(
            [SimilarityThreshold.Balanced, SimilarityThreshold.Loose],
            _scanner.RequestedThresholds);
    }

    [Fact]
    public async Task No_similar_pictures_sets_reassuring_status()
    {
        _scanner.ResultToReturn = new SimilarityScanResult([], 4, 2, 0);
        var vm = await CreateStartedViewModelAsync();

        Assert.Empty(vm.Groups);
        Assert.Equal("No similar pictures found.", vm.StatusMessage);
    }

    [Fact]
    public async Task Cancellation_is_reported()
    {
        _scanner.ThrowOnScan = new OperationCanceledException();
        var vm = await CreateStartedViewModelAsync();

        Assert.Empty(vm.Groups);
        Assert.Contains("cancelled", vm.StatusMessage);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task Start_command_is_disabled_while_a_scan_runs()
    {
        _scanner.Gate();

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectedLibrary = vm.Libraries[0];

        Assert.True(vm.StartScanCommand.CanExecute(null));
        var running = vm.StartScanCommand.ExecuteAsync(null);

        Assert.True(vm.IsScanning);
        Assert.False(vm.StartScanCommand.CanExecute(null));
        Assert.True(vm.CancelScanCommand.CanExecute(null));

        _scanner.Release();
        await running;
        Assert.False(vm.IsScanning);
        Assert.True(vm.StartScanCommand.CanExecute(null));
    }

    [Fact]
    public async Task Empty_libraries_show_guidance_without_scanning()
    {
        var vm = CreateViewModel(new InMemoryLibraryRepository());
        await vm.LoadLibrariesAsync();

        Assert.Contains("Add and scan a library", vm.StatusMessage);
        Assert.False(vm.StartScanCommand.CanExecute(null));
    }

    private static SimilarityItem MakeItem(string fileName, long fileSize, int width, int height) => new(
        MediaItemId: fileName == "big.jpg" ? 1 : 2,
        FileName: fileName,
        DisplayPath: @"C:\photos\" + fileName,
        DirectoryPath: @"C:\photos",
        GridThumbnailRelativePath: null,
        DateTakenUtc: null,
        FileSizeBytes: fileSize,
        LastWriteTimeUtc: DateTimeOffset.UtcNow,
        WidthPx: width,
        HeightPx: height);

    private async Task<SimilarityViewModel> CreateStartedViewModelAsync()
    {
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectedLibrary = vm.Libraries[0];
        await vm.StartScanCommand.ExecuteAsync(null);
        return vm;
    }

    private SimilarityViewModel CreateViewModel(InMemoryLibraryRepository? libraries = null) => new(
        _scanner,
        libraries ?? _libraries,
        new FakeApplicationPaths(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<SimilarityViewModel>.Instance);
}
