using CommunityToolkit.Mvvm.ComponentModel;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// View model for a detected face displayed in the details panel, supporting
/// person assignment and removal.
/// </summary>
public sealed partial class FaceTagViewModel : ObservableObject
{
    public long FaceId { get; }

    public long MediaItemId { get; }

    public int X { get; }

    public int Y { get; }

    public int Width { get; }

    public int Height { get; }

    public float DetectionScore { get; }

    [ObservableProperty]
    private int _faceIndex;

    [ObservableProperty]
    private string? _positionHint;

    [ObservableProperty]
    private string? _thumbnailPath;

    [ObservableProperty]
    private long? _personId;

    [ObservableProperty]
    private string? _personName;

    public string DisplayName => string.IsNullOrWhiteSpace(PersonName) ? "Unassigned Face" : PersonName;

    public bool IsAssigned => PersonId.HasValue && !string.IsNullOrWhiteSpace(PersonName);

    public bool HasThumbnail => !string.IsNullOrWhiteSpace(ThumbnailPath);

    public string FaceBadgeText => FaceIndex > 0 ? $"#{FaceIndex}" : "👤";

    public string SubtitleText
    {
        get
        {
            var hint = string.IsNullOrWhiteSpace(PositionHint) ? null : PositionHint;
            var conf = DetectionScore > 0 ? $"{DetectionScore:P0} match" : null;

            if (hint is not null && conf is not null)
            {
                return $"{hint} • {conf}";
            }

            return hint ?? conf ?? string.Empty;
        }
    }

    public FaceTagViewModel(
        PersistedFace face,
        int faceIndex = 0,
        string? positionHint = null,
        string? thumbnailPath = null)
    {
        FaceId = face.Id;
        MediaItemId = face.MediaItemId;
        X = face.X;
        Y = face.Y;
        Width = face.Width;
        Height = face.Height;
        DetectionScore = face.DetectionScore;
        _faceIndex = faceIndex;
        _positionHint = positionHint;
        _thumbnailPath = thumbnailPath;
        _personId = face.PersonId;
        _personName = face.PersonName;
    }

    partial void OnPersonNameChanged(string? value)
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(IsAssigned));
    }

    partial void OnPersonIdChanged(long? value)
    {
        OnPropertyChanged(nameof(IsAssigned));
    }

    partial void OnThumbnailPathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasThumbnail));
    }

    partial void OnFaceIndexChanged(int value)
    {
        OnPropertyChanged(nameof(FaceBadgeText));
    }

    partial void OnPositionHintChanged(string? value)
    {
        OnPropertyChanged(nameof(SubtitleText));
    }
}
