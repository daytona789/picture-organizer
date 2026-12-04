using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class PeopleViewModelTests
{
    private readonly InMemoryPersonRepository _personRepo = new();
    private readonly FakeFaceIndexer _faceIndexer = new();
    private readonly FakeFaceAnalyzer _faceAnalyzer = new();
    private readonly FakeGalleryQuery _gallery = new();

    private static GalleryEntry EntryFor(long id) => new(
        MediaItemId: id,
        LibraryId: 1,
        FileName: $"img{id}.jpg",
        DisplayPath: $@"C:\anywhere\img{id}.jpg",
        DirectoryPath: @"C:\anywhere",
        Extension: ".jpg",
        DateTakenUtc: null,
        WidthPx: null,
        HeightPx: null,
        Orientation: 1,
        CameraMake: null,
        CameraModel: null,
        GridThumbnailRelativePath: null);

    [Fact]
    public async Task Creating_person_persists_and_refreshes_list()
    {
        var vm = CreateViewModel();
        await vm.LoadPeopleAsync();

        vm.NewPersonName = "Alice";
        await vm.CreatePersonCommand.ExecuteAsync(null);

        Assert.Single(vm.People);
        Assert.Equal("Alice", vm.People[0].Name);
        Assert.Equal(string.Empty, vm.NewPersonName);
    }

    [Fact]
    public async Task Duplicate_person_name_reports_instead_of_throwing()
    {
        var vm = CreateViewModel();
        await _personRepo.CreateAsync("Bob");
        await vm.LoadPeopleAsync();

        vm.NewPersonName = "bob"; // Case-insensitive duplicate.
        await vm.CreatePersonCommand.ExecuteAsync(null);

        Assert.Single(vm.People);
        Assert.Contains("already exists", vm.StatusMessage);
    }

    [Fact]
    public async Task Renaming_person_updates_name_and_refreshes()
    {
        var person = await _personRepo.CreateAsync("Charlie");
        var vm = CreateViewModel();
        await vm.LoadPeopleAsync();

        vm.SelectedPerson = vm.People[0];
        vm.StartRenameCommand.Execute(null);
        Assert.True(vm.IsRenaming);
        Assert.Equal("Charlie", vm.RenamePersonName);

        vm.RenamePersonName = "Charles";
        await vm.SaveRenameCommand.ExecuteAsync(null);

        Assert.False(vm.IsRenaming);
        Assert.Equal("Charles", vm.People[0].Name);
    }

    [Fact]
    public async Task Deleting_person_clears_selection_and_rows()
    {
        var person = await _personRepo.CreateAsync("Temp");
        _gallery.SeedPerson(person.Id, EntryFor(101));

        var vm = CreateViewModel();
        await vm.LoadPeopleAsync();
        vm.SelectedPerson = vm.People[0];
        await Task.Yield();

        Assert.Single(vm.Rows);

        await vm.DeletePersonCommand.ExecuteAsync(null);

        Assert.Null(vm.SelectedPerson);
        Assert.Empty(vm.Rows);
        Assert.Empty(vm.People);
        Assert.Contains("Photos were not touched", vm.StatusMessage);
    }

    [Fact]
    public async Task Selecting_person_loads_their_photos_as_tiles()
    {
        var person = await _personRepo.CreateAsync("Diana");
        _gallery.SeedPerson(person.Id, EntryFor(11), EntryFor(12), EntryFor(13));

        var vm = CreateViewModel();
        await vm.LoadPeopleAsync();
        vm.SelectedPerson = vm.People[0];
        await Task.Yield();

        Assert.Equal(3, vm.TotalCount);
        Assert.Equal([3], vm.Rows.Select(row => row.Tiles.Count));
    }

    [Fact]
    public async Task Scanning_faces_invokes_indexer_and_updates_people_list()
    {
        _faceAnalyzer.InfoToReturn = new FaceModelInfo(true, @"C:\models", "ready", null);

        var vm = CreateViewModel();
        await vm.LoadPeopleAsync();

        await vm.ScanFacesCommand.ExecuteAsync(null);

        Assert.Equal(1, _faceIndexer.IndexCalls);
        Assert.Contains("Scan complete", vm.StatusMessage);
    }

    [Fact]
    public async Task Scanning_faces_reports_live_progress_with_filename_and_percentage()
    {
        _faceAnalyzer.InfoToReturn = new FaceModelInfo(true, @"C:\models", "ready", null);

        var reportedFiles = new List<string>();
        var reportedPercentages = new List<double>();

        _faceIndexer.OnIndex = progress =>
        {
            progress?.Report(new FaceIndexProgress(1, 10, 2, "photo1.jpg"));
            progress?.Report(new FaceIndexProgress(5, 10, 7, "photo5.jpg"));
        };

        var vm = CreateViewModel();

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PeopleViewModel.CurrentScanningFileName))
            {
                reportedFiles.Add(vm.CurrentScanningFileName);
            }
            if (e.PropertyName == nameof(PeopleViewModel.ProgressPercentage))
            {
                reportedPercentages.Add(vm.ProgressPercentage);
            }
        };

        await vm.ScanFacesCommand.ExecuteAsync(null);

        Assert.Contains("photo1.jpg", reportedFiles);
        Assert.Contains("photo5.jpg", reportedFiles);
        Assert.Contains(10.0, reportedPercentages);
        Assert.Contains(50.0, reportedPercentages);
    }

    [Fact]
    public async Task Canceling_scan_updates_status_message_and_resets_state()
    {
        _faceAnalyzer.InfoToReturn = new FaceModelInfo(true, @"C:\models", "ready", null);
        _faceIndexer.ResultToReturn = new FaceIndexResult(2, 0, 3, 1, null, IsCanceled: true);

        var vm = CreateViewModel();
        await vm.LoadPeopleAsync();

        await vm.ScanFacesCommand.ExecuteAsync(null);

        Assert.False(vm.IsScanning);
        Assert.Contains("Face scanning cancelled", vm.StatusMessage);
    }

    [Fact]
    public void Missing_model_pack_shows_guidance_message()
    {
        _faceAnalyzer.InfoToReturn = FaceModelInfo.Missing(@"C:\models", "missing pack");

        var vm = CreateViewModel();

        Assert.NotNull(vm.ModelGuidance);
        Assert.Contains("Face models not found", vm.ModelGuidance);
    }

    private PeopleViewModel CreateViewModel() => new(
        _personRepo,
        _faceIndexer,
        _faceAnalyzer,
        _gallery,
        new FakeApplicationPaths(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<PeopleViewModel>.Instance);
}
