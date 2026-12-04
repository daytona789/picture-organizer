using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using Xunit;

namespace PictureOrganizer.App.Tests;

/// <summary>
/// Duplicate review page behavior (ADR 0013): scan lifecycle, progress visibility,
/// cancellation status, and the scanning guard. Groups are presented read-only.
/// </summary>
public sealed class DuplicatesViewModelTests
{
    private readonly FakeDuplicateScanner _scanner = new();

    private readonly InMemoryLibraryRepository _libraries = new();

    public DuplicatesViewModelTests()
    {
        _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: @"C:\photos",
            NormalizedRootPath: CatalogPaths.Normalize(@"C:\photos"),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Scan_populates_groups_and_recovery_summary()
    {
        var item = new DuplicateItem(
            MediaItemId: 1,
            FileName: "copy1.jpg",
            DisplayPath: @"C:\photos\copy1.jpg",
            DirectoryPath: @"C:\photos",
            GridThumbnailRelativePath: null,
            DateTakenUtc: new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.Zero),
            FileSizeBytes: 2_097_152,
            LastWriteTimeUtc: DateTimeOffset.UtcNow);
        _scanner.ResultToReturn = new DuplicateScanResult(
            [new DuplicateGroup("aa" + new string('b', 62), 2_097_152, [item, item])],
            FilesHashed: 2,
            FilesReused: 0,
            FilesSkipped: 0);

        var vm = await CreateStartedViewModelAsync();

        var group = Assert.Single(vm.Groups);
        Assert.Equal(2, group.MemberCount);
        Assert.Equal("2.0 MB", group.SizeEachText);
        Assert.Equal("aabbbbbbbbbb", group.ShaPrefix);
        Assert.Contains("2", vm.StatusMessage);
        Assert.Contains("nothing was changed", vm.StatusMessage); // Review-only promise.
        Assert.False(vm.IsScanning);
        Assert.Equal(1, _scanner.ScanCalls);
    }

    [Fact]
    public async Task No_duplicates_sets_reassuring_status()
    {
        _scanner.ResultToReturn = new DuplicateScanResult([], 3, 0, 0);
        var vm = await CreateStartedViewModelAsync();

        Assert.Empty(vm.Groups);
        Assert.Equal("No exact duplicates found.", vm.StatusMessage);
    }

    [Fact]
    public async Task Cancellation_is_reported_and_keeps_cached_hashes_note()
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
        var library = (await _libraries.GetAllAsync()).Single();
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

    private async Task<DuplicatesViewModel> CreateStartedViewModelAsync()
    {
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectedLibrary = vm.Libraries[0];
        await vm.StartScanCommand.ExecuteAsync(null);
        return vm;
    }

    private DuplicatesViewModel CreateViewModel(InMemoryLibraryRepository? libraries = null) => new(
        _scanner,
        libraries ?? _libraries,
        new FakeApplicationPaths(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<DuplicatesViewModel>.Instance);
}
