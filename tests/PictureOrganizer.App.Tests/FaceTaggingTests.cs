using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class FaceTaggingTests
{
    private readonly InMemoryLibraryRepository _libraries = new();
    private readonly InMemoryMediaItemRepository _mediaItems = new();
    private readonly InMemoryTagRepository _tags = new();
    private readonly InMemoryAlbumRepository _albums = new();
    private readonly InMemoryPersonRepository _persons = new();
    private readonly FakeFaceAnalyzer _faceAnalyzer = new();
    private readonly FakeGalleryQuery _gallery = new();
    private readonly FakeApplicationPaths _paths = new();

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
    public async Task Opening_picture_loads_persisted_faces_with_assigned_person_names()
    {
        var person = await _persons.CreateAsync("Alice");
        _persons.SeedFace(10, 1);
        await _persons.AssignFaceAsync(person.Id, 10);
        _persons.SeedFace(11, 1); // unassigned

        var vm = CreateGalleryViewModel();
        _gallery.Seed(1, EntryFor(1));

        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadFacesForTestsAsync(1);

        Assert.Equal(2, vm.DetectedFaces.Count);
        Assert.Equal("Alice", vm.DetectedFaces[0].PersonName);
        Assert.True(vm.DetectedFaces[0].IsAssigned);
        Assert.Null(vm.DetectedFaces[1].PersonName);
        Assert.False(vm.DetectedFaces[1].IsAssigned);
        Assert.Equal("Unassigned Face", vm.DetectedFaces[1].DisplayName);
    }

    [Fact]
    public async Task Assigning_face_to_person_updates_view_model_and_persists()
    {
        var person = await _persons.CreateAsync("Bob");
        _persons.SeedFace(20, 1);

        var vm = CreateGalleryViewModel();
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadFacesForTestsAsync(1);

        var faceVm = vm.DetectedFaces[0];
        await vm.AssignFaceAsync(faceVm, new PersonSummary(person.Id, person.Name, 0, 0, null, null));

        Assert.Equal(person.Id, faceVm.PersonId);
        Assert.Equal("Bob", faceVm.PersonName);
        Assert.Contains("Assigned face to 'Bob'", vm.StatusMessage);

        // Verify repository state.
        var faces = await _persons.GetFacesForMediaItemAsync(1);
        Assert.Equal(person.Id, faces[0].PersonId);
    }

    [Fact]
    public async Task Unassigning_face_clears_person_association()
    {
        var person = await _persons.CreateAsync("Charlie");
        _persons.SeedFace(30, 1);
        await _persons.AssignFaceAsync(person.Id, 30);

        var vm = CreateGalleryViewModel();
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadFacesForTestsAsync(1);

        var faceVm = vm.DetectedFaces[0];
        await vm.UnassignFaceAsync(faceVm);

        Assert.Null(faceVm.PersonId);
        Assert.Null(faceVm.PersonName);
        Assert.Contains("Unassigned face", vm.StatusMessage);
    }

    [Fact]
    public async Task Removing_face_deletes_detection_from_view_model_and_repository()
    {
        _persons.SeedFace(40, 1);

        var vm = CreateGalleryViewModel();
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadFacesForTestsAsync(1);

        var faceVm = vm.DetectedFaces[0];
        await vm.RemoveFaceCommand.ExecuteAsync(faceVm);

        Assert.Empty(vm.DetectedFaces);
        Assert.Empty(await _persons.GetFacesForMediaItemAsync(1));
    }

    [Fact]
    public async Task Creating_person_and_assigning_face_creates_person_and_links_face()
    {
        _persons.SeedFace(50, 1);

        var vm = CreateGalleryViewModel();
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadFacesForTestsAsync(1);

        var faceVm = vm.DetectedFaces[0];
        await vm.CreatePersonAndAssignFaceAsync(faceVm, "Diana");

        Assert.Equal("Diana", faceVm.PersonName);
        Assert.NotNull(faceVm.PersonId);
        Assert.Contains("Created person 'Diana'", vm.StatusMessage);
    }

    [Fact]
    public async Task Detecting_faces_in_selected_photo_calls_analyzer_and_stores_results()
    {
        _faceAnalyzer.InfoToReturn = new FaceModelInfo(true, @"C:\models", "ready", null);
        var detected = new[]
        {
            new DetectedFace(15, 20, 80, 90, 0.95f, new float[128]),
        };
        _faceAnalyzer.AnalyzeResult = FaceAnalysisResult.Ok(detected, 50);

        var vm = CreateGalleryViewModel();
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));

        await vm.DetectFacesCommand.ExecuteAsync(null);

        Assert.Equal(1, _faceAnalyzer.AnalyzeCalls);
        Assert.Single(vm.DetectedFaces);
        Assert.Equal(15, vm.DetectedFaces[0].X);
        Assert.Equal(20, vm.DetectedFaces[0].Y);
        Assert.Contains("Found 1 face", vm.StatusMessage);
    }

    [Fact]
    public async Task Missing_model_pack_reports_guidance_message()
    {
        _faceAnalyzer.InfoToReturn = FaceModelInfo.Missing(@"C:\models", "model pack not found");

        var vm = CreateGalleryViewModel();
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));

        await vm.DetectFacesCommand.ExecuteAsync(null);

        Assert.NotNull(vm.FaceGuidance);
        Assert.Contains("Face model pack not found", vm.FaceGuidance);
    }

    [Fact]
    public async Task Faces_are_sorted_left_to_right_with_numbered_badges_and_spatial_hints()
    {
        _persons.SeedFace(1, 1, x: 500); // Right
        _persons.SeedFace(2, 1, x: 50);  // Left
        _persons.SeedFace(3, 1, x: 250); // Center

        var vm = CreateGalleryViewModel();
        _gallery.Seed(1, EntryFor(1));

        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadFacesForTestsAsync(1);

        Assert.Equal(3, vm.DetectedFaces.Count);

        Assert.Equal(2, vm.DetectedFaces[0].FaceId);
        Assert.Equal(1, vm.DetectedFaces[0].FaceIndex);
        Assert.Equal("#1", vm.DetectedFaces[0].FaceBadgeText);
        Assert.Equal("Left", vm.DetectedFaces[0].PositionHint);
        Assert.Contains("Left", vm.DetectedFaces[0].SubtitleText);

        Assert.Equal(3, vm.DetectedFaces[1].FaceId);
        Assert.Equal(2, vm.DetectedFaces[1].FaceIndex);
        Assert.Equal("#2", vm.DetectedFaces[1].FaceBadgeText);
        Assert.Equal("Center", vm.DetectedFaces[1].PositionHint);
        Assert.Contains("Center", vm.DetectedFaces[1].SubtitleText);

        Assert.Equal(1, vm.DetectedFaces[2].FaceId);
        Assert.Equal(3, vm.DetectedFaces[2].FaceIndex);
        Assert.Equal("#3", vm.DetectedFaces[2].FaceBadgeText);
        Assert.Equal("Right", vm.DetectedFaces[2].PositionHint);
        Assert.Contains("Right", vm.DetectedFaces[2].SubtitleText);
    }

    [Fact]
    public async Task Single_face_has_badge_and_no_redundant_spatial_hint()
    {
        _persons.SeedFace(1, 1, x: 100);

        var vm = CreateGalleryViewModel();
        _gallery.Seed(1, EntryFor(1));

        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadFacesForTestsAsync(1);

        Assert.Single(vm.DetectedFaces);
        Assert.Equal(1, vm.DetectedFaces[0].FaceIndex);
        Assert.True(string.IsNullOrEmpty(vm.DetectedFaces[0].PositionHint));
    }

    private GalleryViewModel CreateGalleryViewModel() => new(
        _gallery,
        _libraries,
        _mediaItems,
        _tags,
        _albums,
        _paths,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<GalleryViewModel>.Instance,
        uiMarshal: null,
        visionAssistant: null,
        visionSuggestions: null,
        personRepository: _persons,
        faceAnalyzer: _faceAnalyzer);
}
