using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.App.Services;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class OrganizeViewModelTests
{
    private readonly InMemoryLibraryRepository _libraries = new();
    private readonly InMemoryAlbumRepository _albums = new();
    private readonly FakeFolderPicker _folderPicker = new();
    private readonly FakeFileOrganizerService _organizer = new();
    private readonly FakeFileOperationRepository _fileOperations = new();
    private readonly FakeFileOperationJournalService _journal = new();
    private readonly FakeShellService _shell = new();
    private readonly FakeClipboardService _clipboard = new();

    private OrganizeViewModel CreateViewModel()
    {
        return new OrganizeViewModel(
            _organizer,
            _libraries,
            _albums,
            _fileOperations,
            _journal,
            _folderPicker,
            _shell,
            _clipboard,
            NullLogger<OrganizeViewModel>.Instance,
            uiMarshal: action => action()); // Synchronous dispatch in tests
    }

    [Fact]
    public async Task InitializeAsync_loads_libraries_and_albums()
    {
        await _libraries.CreateAsync(new Library(1, "Vacations", @"C:\Photos\Vacations", "c:/photos/vacations", DateTimeOffset.UtcNow));
        await _albums.CreateAsync("Summer Trip");

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.Single(vm.LibraryOptions);
        Assert.Equal("Vacations (C:\\Photos\\Vacations)", vm.LibraryOptions[0].DisplayText);
        Assert.Equal(vm.LibraryOptions[0], vm.SelectedLibraryOption);

        Assert.Single(vm.AlbumOptions);
        Assert.Equal("Summer Trip (0 photos)", vm.AlbumOptions[0].DisplayText);
        Assert.Equal(vm.AlbumOptions[0], vm.SelectedAlbumOption);
    }

    [Fact]
    public async Task SelectLibrary_and_SelectAlbum_update_state()
    {
        var libA = await _libraries.CreateAsync(new Library(0, "LibA", @"C:\LibA", "c:/liba", DateTimeOffset.UtcNow));
        var libB = await _libraries.CreateAsync(new Library(0, "LibB", @"C:\LibB", "c:/libb", DateTimeOffset.UtcNow));
        var albumA = await _albums.CreateAsync("AlbumA");

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        vm.SelectLibrary(libB.Id);
        Assert.Equal(OrganizeSourceKind.Library, vm.SelectedSourceKind);
        Assert.Equal(libB.Id, vm.SelectedLibraryOption?.Id);

        vm.SelectAlbum(albumA.Id);
        Assert.Equal(OrganizeSourceKind.Album, vm.SelectedSourceKind);
        Assert.Equal(albumA.Id, vm.SelectedAlbumOption?.Id);
    }

    [Fact]
    public void PickDestinationFolder_updates_DestinationPath_and_resets_plan()
    {
        var vm = CreateViewModel();
        _folderPicker.NextResult = @"D:\OrganizedPictures";

        vm.PickDestinationFolderCommand.Execute(null);

        Assert.Equal(@"D:\OrganizedPictures", vm.DestinationPath);
        Assert.False(vm.HasPlan);
        Assert.Empty(vm.SamplePlanItems);
    }

    [Fact]
    public async Task PreviewAsync_generates_plan_and_sample_items()
    {
        var vm = CreateViewModel();
        vm.DestinationPath = @"D:\Organized";

        _organizer.NextPlan = new OrganizePlan(
            DestinationRoot: @"D:\Organized",
            TotalFiles: 42,
            TotalBytes: 104857600,
            ExistingFiles: 3,
            IdenticalFiles: 2,
            Conflicts: 1,
            SampleItems:
            [
                new OrganizePlanItem(
                    MediaItemId: 1,
                    SourcePath: @"C:\Src\img.jpg",
                    DestinationPath: @"D:\Organized\2024\2024-05\img.jpg",
                    FileSizeBytes: 1024,
                    DateTaken: new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero),
                    DestinationExists: false,
                    IsIdentical: false,
                    FinalFileName: "img.jpg"),
            ]);

        await vm.PreviewCommand.ExecuteAsync(null);

        Assert.True(vm.HasPlan);
        Assert.Equal(42, vm.CurrentPlan?.TotalFiles);
        Assert.Single(vm.SamplePlanItems);
        Assert.Contains("Plan ready: 42 photos", vm.StatusMessage);
    }

    [Fact]
    public async Task StartOrganizeAsync_runs_service_and_shows_completion()
    {
        var tempDest = Path.Combine(Path.GetTempPath(), "po-dest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDest);

        try
        {
            var vm = CreateViewModel();
            vm.DestinationPath = tempDest;
            vm.AddAsNewLibrary = true;

            _organizer.NextResult = new OrganizeResult(
                Succeeded: true,
                FilesCopied: 5,
                BytesCopied: 2048,
                FilesSkipped: 1,
                ConflictsResolved: 0,
                Error: null);

            await vm.StartOrganizeCommand.ExecuteAsync(null);

            Assert.True(vm.ShowCompletionNotice);
            Assert.Contains("Successfully organized 5 photos", vm.LastCompletionSummary);

            // Verify the destination was registered as a new library
            var allLibs = await _libraries.GetAllAsync();
            Assert.Contains(allLibs, l => l.RootPath == tempDest);
        }
        finally
        {
            if (Directory.Exists(tempDest))
            {
                Directory.Delete(tempDest, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Cancel_aborts_active_run()
    {
        var vm = CreateViewModel();
        vm.DestinationPath = @"D:\TestDest";

        _organizer.OnExecuteAsync = async (req, progress, ct) =>
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(10, ct);
            }
            ct.ThrowIfCancellationRequested();
            return new OrganizeResult(false, 0, 0, 0, 0, "Cancelled");
        };

        var runTask = vm.StartOrganizeCommand.ExecuteAsync(null);
        vm.CancelCommand.Execute(null);

        await runTask;

        Assert.Contains("cancelled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.IsOrganizing);
    }

    [Fact]
    public async Task InitializeAsync_loads_the_persisted_operation_journal()
    {
        _fileOperations.Recent.Add(Operation("older.jpg"));
        _fileOperations.Recent.Add(Operation("newer.jpg"));

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.True(vm.HasRecentOperations);
        Assert.Equal(2, vm.RecentOperations.Count);
        Assert.Equal(@"C:\photos\older.jpg", vm.RecentOperations[0].SourcePath);
    }

    [Fact]
    public async Task InitializeAsync_survives_a_journal_read_failure()
    {
        await _libraries.CreateAsync(new Library(1, "Lib", @"C:\Lib", "c:/lib", DateTimeOffset.UtcNow));
        _fileOperations.GetRecentError = new InvalidOperationException("database is busy");

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.False(vm.HasRecentOperations);
        Assert.Empty(vm.RecentOperations);
        Assert.Single(vm.LibraryOptions); // The rest of the page still loads.
    }

    [Fact]
    public async Task StartOrganizeAsync_refreshes_the_journal_after_the_run()
    {
        var vm = CreateViewModel();
        vm.DestinationPath = @"D:\JournalDest";
        vm.AddAsNewLibrary = false;

        _organizer.OnExecuteAsync = (_, _, _) =>
        {
            // The real service journals as it copies; the fake records the resulting row.
            _fileOperations.Recent.Insert(0, Operation("copied.jpg") with { Outcome = FileOperationOutcome.ConflictCopied });
            return Task.FromResult(OrganizeResult.Success(1, 0, 1, 4));
        };

        await vm.StartOrganizeCommand.ExecuteAsync(null);

        Assert.True(vm.HasRecentOperations);
        var row = Assert.Single(vm.RecentOperations);
        Assert.Equal(FileOperationOutcome.ConflictCopied, row.Outcome);
        Assert.Equal(@"C:\out\copied.jpg", row.DestinationPath);
    }

    [Fact]
    public async Task StartOrganizeAsync_refreshes_the_journal_even_when_the_run_fails()
    {
        var vm = CreateViewModel();
        vm.DestinationPath = @"D:\JournalDest";
        vm.AddAsNewLibrary = false;

        _organizer.OnExecuteAsync = (_, _, _) =>
        {
            _fileOperations.Recent.Insert(0, Operation("failed.jpg") with
            {
                Outcome = FileOperationOutcome.Failed,
                DestinationPath = null,
                Error = "access denied",
            });
            return Task.FromResult(OrganizeResult.Failed("access denied"));
        };

        await vm.StartOrganizeCommand.ExecuteAsync(null);

        Assert.Contains("access denied", vm.StatusMessage);
        Assert.True(vm.HasRecentOperations);
        Assert.Equal(FileOperationOutcome.Failed, Assert.Single(vm.RecentOperations).Outcome);
    }

    [Fact]
    public async Task InitializeAsync_loads_the_journal_row_count()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 42;

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.Equal(42, vm.JournalEntryCount);
        Assert.True(vm.HasJournalEntries);
        Assert.True(vm.ExportJournalCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_falls_back_to_loaded_rows_when_the_count_fails()
    {
        await _libraries.CreateAsync(new Library(1, "Lib", @"C:\Lib", "c:/lib", DateTimeOffset.UtcNow));
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _fileOperations.Recent.Add(Operation("b.jpg"));
        _journal.CountError = new InvalidOperationException("database is busy");

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.Equal(2, vm.JournalEntryCount);
        Assert.Single(vm.LibraryOptions); // The rest of the page still loads.
    }

    [Fact]
    public async Task ExportJournal_reports_the_written_file()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 1;
        _journal.ExportedRows = 7;
        _journal.ExportedPath = @"C:\exports\file-operations-20261113-093000.csv";

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        await vm.ExportJournalCommand.ExecuteAsync(null);

        Assert.Contains("Exported 7 journal row(s)", vm.StatusMessage);
        Assert.Contains("file-operations-20261113-093000.csv", vm.StatusMessage);
        Assert.Equal(1, vm.JournalEntryCount); // Export never drops rows.
    }

    [Fact]
    public async Task ClearJournal_removes_rows_and_refreshes_the_card()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _fileOperations.Recent.Add(Operation("b.jpg"));
        _journal.Count = 2;
        _journal.OnCleared = () => _fileOperations.Recent.Clear();

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        await vm.ClearJournalAsync();

        Assert.Contains("Cleared 2 journal row(s)", vm.StatusMessage);
        Assert.Equal(0, vm.JournalEntryCount);
        Assert.False(vm.HasJournalEntries);
        Assert.Empty(vm.RecentOperations);
        Assert.False(vm.HasRecentOperations);
        Assert.False(vm.ExportJournalCommand.CanExecute(null));
        Assert.False(vm.VerifyJournalCommand.CanExecute(null));
        Assert.False(vm.HasJournalVerification);
    }

    [Fact]
    public async Task VerifyJournal_populates_headline_and_caps_detail_lines()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 12;

        var rows = new List<JournalVerificationRow>
        {
            new(1, JournalVerificationStatus.SizeMatches, @"C:\out\ok.jpg", 4),
            new(2, JournalVerificationStatus.NotCopied, null, null),
        };
        for (var i = 3; i <= 12; i++)
        {
            rows.Add(new JournalVerificationRow(i, JournalVerificationStatus.Missing, $@"C:\out\missing-{i}.jpg", null));
        }

        _journal.VerificationResult = new JournalVerificationResult(
            Checked: 12,
            SizeMatches: 1,
            SizeDiffers: 0,
            Missing: 10,
            Unreadable: 0,
            NotCopied: 1,
            Rows: rows);

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        Assert.True(vm.VerifyJournalCommand.CanExecute(null));

        await vm.VerifyJournalCommand.ExecuteAsync(null);

        Assert.True(vm.HasJournalVerification);
        Assert.NotNull(vm.JournalVerificationHeadline);
        Assert.Contains("12 row(s) shown", vm.JournalVerificationHeadline);
        Assert.Contains("10 missing", vm.JournalVerificationHeadline);
        Assert.NotNull(vm.JournalVerificationDetail);
        Assert.Contains(@"Missing: C:\out\missing-3.jpg", vm.JournalVerificationDetail);
        Assert.Contains("and 2 more.", vm.JournalVerificationDetail);
        Assert.Equal(vm.JournalVerificationHeadline, vm.StatusMessage);
    }

    [Fact]
    public async Task VerifyJournal_reports_all_matched_when_no_discrepancies_exist()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 1;
        _journal.VerificationResult = new JournalVerificationResult(
            Checked: 1,
            SizeMatches: 1,
            SizeDiffers: 0,
            Missing: 0,
            Unreadable: 0,
            NotCopied: 0,
            Rows: [new JournalVerificationRow(1, JournalVerificationStatus.SizeMatches, @"C:\out\a.jpg", 4)]);

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        await vm.VerifyJournalCommand.ExecuteAsync(null);

        Assert.True(vm.HasJournalVerification);
        Assert.NotNull(vm.JournalVerificationDetail);
        Assert.Contains("not a byte-for-byte hash", vm.JournalVerificationDetail);
    }

    [Fact]
    public async Task VerifyJournal_checks_only_the_rows_currently_shown()
    {
        _fileOperations.Recent.Add(Operation("failed.jpg") with { Id = 3, Outcome = FileOperationOutcome.Failed });
        _fileOperations.Recent.Add(Operation("copied.jpg") with { Id = 2, Outcome = FileOperationOutcome.Copied });
        _fileOperations.Recent.Add(Operation("older.jpg") with { Id = 1, Outcome = FileOperationOutcome.Copied });
        _journal.Count = 3;

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        vm.SelectedOutcomeFilter = JournalOutcomeFilter.Failed;
        await vm.JournalLoad;

        await vm.VerifyJournalCommand.ExecuteAsync(null);

        // The two filtered-out copies are not checked, so the sweep matches what the user sees.
        Assert.Equal(new long[] { 3 }, _journal.LastVerifiedIds);
    }

    [Fact]
    public async Task VerifyJournal_is_unavailable_when_the_filter_matches_nothing()
    {
        AddOperations(2, FileOperationOutcome.Copied);
        _journal.Count = 2;

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        Assert.True(vm.VerifyJournalCommand.CanExecute(null));

        vm.SelectedOutcomeFilter = JournalOutcomeFilter.Failed;
        await vm.JournalLoad;

        Assert.False(vm.VerifyJournalCommand.CanExecute(null));
        Assert.Empty(_journal.LastVerifiedIds);
    }

    [Fact]
    public async Task VerifyJournal_checks_only_the_visible_page()
    {
        for (var id = 26; id >= 1; id--)
        {
            _fileOperations.Recent.Add(Operation($"p{id}.jpg") with { Id = id });
        }

        _journal.Count = 26;

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        await vm.NextJournalPageCommand.ExecuteAsync(null);

        await vm.VerifyJournalCommand.ExecuteAsync(null);

        // Page 2 holds one row; the 25 rows on page 1 are not re-checked.
        Assert.Equal(new long[] { 1 }, _journal.LastVerifiedIds);
    }

    [Fact]
    public async Task RevealSelectedOperation_shows_the_destination_of_the_selected_row()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 1;

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.False(vm.RevealSelectedOperationCommand.CanExecute(null));

        vm.SelectedOperation = vm.RecentOperations[0];
        Assert.True(vm.RevealSelectedOperationCommand.CanExecute(null));

        vm.RevealSelectedOperationCommand.Execute(null);

        Assert.Equal(@"C:\out\a.jpg", Assert.Single(_shell.Revealed));
        Assert.Contains("Opened the folder containing 'a.jpg'", vm.StatusMessage);
    }

    [Fact]
    public async Task RevealSelectedOperation_explains_a_destination_that_is_gone()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 1;
        _shell.Outcome = RevealOutcome.FolderOpened;

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        vm.SelectedOperation = vm.RecentOperations[0];

        vm.RevealSelectedOperationCommand.Execute(null);

        Assert.Contains("no longer there; opened its folder instead", vm.StatusMessage);
    }

    [Fact]
    public async Task RevealSelectedOperation_refuses_a_row_that_never_wrote_a_file()
    {
        _fileOperations.Recent.Add(Operation("a.jpg") with
        {
            DestinationPath = null,
            Outcome = FileOperationOutcome.Failed,
        });
        _journal.Count = 1;

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        vm.SelectedOperation = vm.RecentOperations[0];

        vm.RevealSelectedOperationCommand.Execute(null);

        Assert.Empty(_shell.Revealed);
        Assert.Contains("never wrote a file", vm.StatusMessage);
    }

    [Fact]
    public async Task CopySelectedOperationPaths_puts_both_paths_on_the_clipboard()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 1;

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        vm.SelectedOperation = vm.RecentOperations[0];

        vm.CopySelectedOperationPathsCommand.Execute(null);

        Assert.NotNull(_clipboard.LastText);
        Assert.Contains(@"Source: C:\photos\a.jpg", _clipboard.LastText);
        Assert.Contains(@"Destination: C:\out\a.jpg", _clipboard.LastText);
        Assert.Contains("Copied the recorded paths to the clipboard.", vm.StatusMessage);
    }

    [Fact]
    public async Task CopySelectedOperationPaths_reports_a_clipboard_held_by_another_app()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 1;
        _clipboard.Succeeds = false;

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        vm.SelectedOperation = vm.RecentOperations[0];

        vm.CopySelectedOperationPathsCommand.Execute(null);

        Assert.Contains("another application is holding it", vm.StatusMessage);
    }

    [Fact]
    public async Task Refreshing_the_journal_drops_the_row_selection()
    {
        _fileOperations.Recent.Add(Operation("a.jpg"));
        _journal.Count = 1;
        _journal.OnCleared = () => _fileOperations.Recent.Clear();

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        vm.SelectedOperation = vm.RecentOperations[0];

        await vm.ClearJournalAsync();

        Assert.Null(vm.SelectedOperation);
        Assert.False(vm.RevealSelectedOperationCommand.CanExecute(null));
        Assert.False(vm.CopySelectedOperationPathsCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_loads_the_newest_page_and_the_filtered_total()
    {
        AddOperations(60, FileOperationOutcome.Copied);
        _journal.Count = 60;

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.Equal(OrganizeViewModel.JournalPageSize, vm.RecentOperations.Count);
        Assert.Equal(60, vm.FilteredOperationCount);
        Assert.Equal(60, vm.JournalEntryCount);
        Assert.Equal("p60.jpg", Path.GetFileName(vm.RecentOperations[0].SourcePath));
        Assert.Equal("p36.jpg", Path.GetFileName(vm.RecentOperations[^1].SourcePath));
        Assert.Contains("1–25 of 60", vm.JournalPageSummary);
        Assert.Contains("page 1 of 3", vm.JournalPageSummary);
        Assert.False(vm.PreviousJournalPageCommand.CanExecute(null));
        Assert.True(vm.NextJournalPageCommand.CanExecute(null));
    }

    [Fact]
    public async Task NextJournalPage_walks_forward_and_stops_at_the_last_page()
    {
        AddOperations(60, FileOperationOutcome.Copied);

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        await vm.NextJournalPageCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal("p35.jpg", Path.GetFileName(vm.RecentOperations[0].SourcePath));
        Assert.Contains("26–50 of 60", vm.JournalPageSummary);
        Assert.True(vm.PreviousJournalPageCommand.CanExecute(null));

        await vm.NextJournalPageCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal(10, vm.RecentOperations.Count);
        Assert.Equal("p10.jpg", Path.GetFileName(vm.RecentOperations[0].SourcePath));
        Assert.Contains("51–60 of 60", vm.JournalPageSummary);
        Assert.False(vm.NextJournalPageCommand.CanExecute(null));

        await vm.PreviousJournalPageCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.CurrentPage);
        Assert.Contains("26–50 of 60", vm.JournalPageSummary);
    }

    [Fact]
    public async Task Outcome_filter_narrows_the_list_and_restarts_at_the_newest_page()
    {
        AddOperations(30, FileOperationOutcome.Copied);
        AddOperations(5, FileOperationOutcome.Failed, prefix: "failed");

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        await vm.NextJournalPageCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.CurrentPage);

        vm.SelectedOutcomeFilter = JournalOutcomeFilter.Failed;
        await vm.JournalLoad;

        Assert.Equal(0, vm.CurrentPage);
        Assert.Equal(5, vm.FilteredOperationCount);
        Assert.Equal(5, vm.RecentOperations.Count);
        Assert.All(vm.RecentOperations, operation => Assert.Equal(FileOperationOutcome.Failed, operation.Outcome));
        Assert.False(vm.NextJournalPageCommand.CanExecute(null));
        Assert.Equal("failed5.jpg", Path.GetFileName(vm.RecentOperations[0].SourcePath));
    }

    [Fact]
    public async Task Outcome_filter_with_no_matches_explains_the_empty_list()
    {
        AddOperations(2, FileOperationOutcome.Copied);
        _journal.Count = 2;

        var vm = CreateViewModel();
        await vm.InitializeAsync();

        vm.SelectedOutcomeFilter = JournalOutcomeFilter.Failed;
        await vm.JournalLoad;

        Assert.Empty(vm.RecentOperations);
        Assert.False(vm.HasRecentOperations);
        Assert.Equal(0, vm.FilteredOperationCount);
        Assert.Equal("No entries match this filter.", vm.EmptyJournalMessage);
        Assert.Equal(2, vm.JournalEntryCount); // Retention still reflects the whole journal.
    }

    private void AddOperations(int count, FileOperationOutcome outcome, string prefix = "p")
    {
        // Newest first, matching the persisted order the repository returns.
        for (var i = count; i >= 1; i--)
        {
            _fileOperations.Recent.Add(Operation($"{prefix}{i}.jpg") with { Outcome = outcome });
        }
    }

    private static FileOperation Operation(string fileName) => new(
        Id: 0,
        OccurredAtUtc: new DateTimeOffset(2026, 11, 12, 12, 0, 0, TimeSpan.Zero),
        Outcome: FileOperationOutcome.Copied,
        SourcePath: $@"C:\photos\{fileName}",
        DestinationPath: $@"C:\out\{fileName}",
        FileSizeBytes: 4,
        MediaItemId: 1,
        Error: null);

    private sealed class FakeFileOperationRepository : IFileOperationRepository
    {
        /// <summary>Newest first, mirroring the persisted repository order.</summary>
        public List<FileOperation> Recent { get; } = [];

        public Exception? GetRecentError { get; set; }

        public Task<FileOperation> AddAsync(FileOperation operation, CancellationToken cancellationToken = default)
        {
            var stored = operation with { Id = Recent.Count + 1 };
            Recent.Insert(0, stored);
            return Task.FromResult(stored);
        }

        public Task<IReadOnlyList<FileOperation>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default)
        {
            if (GetRecentError is not null)
            {
                return Task.FromException<IReadOnlyList<FileOperation>>(GetRecentError);
            }

            return Task.FromResult<IReadOnlyList<FileOperation>>(Recent.Take(limit).ToList());
        }

        public Task<FileOperationPage> GetPageAsync(
            int offset,
            int limit,
            FileOperationOutcome? outcome = null,
            CancellationToken cancellationToken = default)
        {
            if (GetRecentError is not null)
            {
                return Task.FromException<FileOperationPage>(GetRecentError);
            }

            var filtered = outcome is { } filter
                ? Recent.Where(operation => operation.Outcome == filter).ToList()
                : Recent.ToList();

            var items = limit <= 0
                ? new List<FileOperation>()
                : filtered.Skip(Math.Max(0, offset)).Take(limit).ToList();

            return Task.FromResult(new FileOperationPage(items, filtered.Count));
        }
    }

    private sealed class FakeFolderPicker : IFolderPickerService
    {
        public string? NextResult { get; set; }

        public string? PickFolder(string title) => NextResult;
    }

    private sealed class FakeFileOperationJournalService : IFileOperationJournalService
    {
        public int Count { get; set; }

        public int ExportedRows { get; set; }

        public string ExportedPath { get; set; } = @"C:\exports\file-operations-test.csv";

        public Exception? CountError { get; set; }

        public Exception? ExportError { get; set; }

        public Exception? ClearError { get; set; }

        public Exception? VerifyError { get; set; }

        public JournalVerificationResult VerificationResult { get; set; } = JournalVerificationResult.Empty;

        /// <summary>Lets the test mirror a real clear in the cooperating repository fake.</summary>
        public Action? OnCleared { get; set; }

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            CountError is null ? Task.FromResult(Count) : Task.FromException<int>(CountError);

        public Task<ExportResult> ExportCsvAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default)
        {
            if (ExportError is not null)
            {
                return Task.FromException<ExportResult>(ExportError);
            }

            return Task.FromResult(new ExportResult(true, ExportedPath, ExportedRows, null));
        }

        public Task<int> ClearAsync(CancellationToken cancellationToken = default)
        {
            if (ClearError is not null)
            {
                return Task.FromException<int>(ClearError);
            }

            var removed = Count;
            Count = 0;
            OnCleared?.Invoke();
            return Task.FromResult(removed);
        }

        /// <summary>Ids the view model asked to verify, in the order it passed them.</summary>
        public List<long> LastVerifiedIds { get; private set; } = [];

        public Task<JournalVerificationResult> VerifyAsync(
            IReadOnlyList<long> operationIds,
            CancellationToken cancellationToken = default)
        {
            LastVerifiedIds = operationIds.ToList();
            return VerifyError is null
                ? Task.FromResult(VerificationResult)
                : Task.FromException<JournalVerificationResult>(VerifyError);
        }
    }

    private sealed class FakeShellService : IShellService
    {
        public RevealOutcome Outcome { get; set; } = RevealOutcome.FileSelected;

        /// <summary>Every path the view model asked Explorer to show.</summary>
        public List<string?> Revealed { get; } = [];

        public RevealOutcome RevealFile(string? filePath)
        {
            Revealed.Add(filePath);
            return Outcome;
        }
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public bool Succeeds { get; set; } = true;

        public string? LastText { get; private set; }

        public bool TryCopy(string text)
        {
            LastText = text;
            return Succeeds;
        }
    }

    private sealed class FakeFileOrganizerService : IFileOrganizerService
    {
        public OrganizePlan? NextPlan { get; set; }

        public OrganizeResult? NextResult { get; set; }

        public Func<OrganizeRequest, IProgress<OrganizeProgress>?, CancellationToken, Task<OrganizeResult>>? OnExecuteAsync { get; set; }

        public Task<OrganizePlan> CreatePlanAsync(OrganizeRequest request, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(NextPlan ?? new OrganizePlan(request.DestinationRoot, 0, 0, 0, 0, 0, []));
        }

        public async Task<OrganizeResult> ExecuteAsync(OrganizeRequest request, IProgress<OrganizeProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            if (OnExecuteAsync is not null)
            {
                return await OnExecuteAsync(request, progress, cancellationToken);
            }

            return NextResult ?? new OrganizeResult(true, 0, 0, 0, 0, null);
        }
    }
}
