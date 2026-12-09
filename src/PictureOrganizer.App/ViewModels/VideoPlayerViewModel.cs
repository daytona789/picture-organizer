using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.App.ViewModels;

public sealed partial class VideoPlayerViewModel : ObservableObject, IVideoPlayerService
{
    private readonly ILogger<VideoPlayerViewModel> _logger;

    public VideoPlayerViewModel(ILogger<VideoPlayerViewModel>? logger = null)
    {
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<VideoPlayerViewModel>.Instance;

        TogglePlayPauseCommand = new RelayCommand(TogglePlayPause);
        ToggleMuteCommand = new RelayCommand(ToggleMute);
        SeekRelativeCommand = new RelayCommand<double>(SeekRelative);
        CloseCommand = new RelayCommand(CloseVideo);
        OpenInExternalPlayerCommand = new RelayCommand(OpenInExternalPlayer, () => !string.IsNullOrWhiteSpace(FilePath));
        RevealInExplorerCommand = new RelayCommand(RevealInExplorer, () => !string.IsNullOrWhiteSpace(FilePath));
    }

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenInExternalPlayerCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevealInExplorerCommand))]
    private string? _filePath;

    [ObservableProperty]
    private string? _title;

    [ObservableProperty]
    private TimeSpan _totalDuration;

    [ObservableProperty]
    private TimeSpan _currentPosition;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private double _volume = 0.85;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string PositionFormatted => FormatTime(CurrentPosition);

    public string DurationFormatted => TotalDuration > TimeSpan.Zero ? FormatTime(TotalDuration) : "--:--";

    partial void OnVolumeChanged(double value)
    {
        var clamped = Math.Clamp(value, 0.0, 1.0);
        if (Math.Abs(clamped - value) > 0.001)
        {
            Volume = clamped;
            return;
        }

        if (clamped > 0 && IsMuted)
        {
            IsMuted = false;
        }
    }

    public double PositionSeconds
    {
        get => CurrentPosition.TotalSeconds;
        set
        {
            if (Math.Abs(CurrentPosition.TotalSeconds - value) > 0.1)
            {
                SeekTo(TimeSpan.FromSeconds(Math.Clamp(value, 0, Math.Max(0, TotalDuration.TotalSeconds))));
            }
        }
    }

    public double TotalDurationSeconds => Math.Max(0, TotalDuration.TotalSeconds);

    public IRelayCommand TogglePlayPauseCommand { get; }
    public IRelayCommand ToggleMuteCommand { get; }
    public IRelayCommand<double> SeekRelativeCommand { get; }
    public IRelayCommand CloseCommand { get; }
    public IRelayCommand OpenInExternalPlayerCommand { get; }
    public IRelayCommand RevealInExplorerCommand { get; }

    public event EventHandler? PlayRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler<TimeSpan>? SeekRequested;
    public event EventHandler? StopRequested;

    public void OpenVideo(string filePath, string title, double? durationSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            ErrorMessage = "Video file path is invalid.";
            IsOpen = false;
            return;
        }

        FilePath = filePath;
        Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(filePath) : title;
        ErrorMessage = null;
        CurrentPosition = TimeSpan.Zero;
        TotalDuration = durationSeconds.HasValue && durationSeconds.Value > 0
            ? TimeSpan.FromSeconds(durationSeconds.Value)
            : TimeSpan.Zero;

        IsOpen = true;
        IsPlaying = true;
        NotifyTimeProperties();

        PlayRequested?.Invoke(this, EventArgs.Empty);
    }

    public void CloseVideo()
    {
        IsOpen = false;
        IsPlaying = false;
        StopRequested?.Invoke(this, EventArgs.Empty);
        FilePath = null;
        Title = null;
        ErrorMessage = null;
    }

    public void TogglePlayPause()
    {
        if (!IsOpen)
        {
            return;
        }

        if (IsPlaying)
        {
            IsPlaying = false;
            PauseRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            IsPlaying = true;
            PlayRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ToggleMute()
    {
        IsMuted = !IsMuted;
    }

    public void SeekRelative(double deltaSeconds)
    {
        if (!IsOpen || TotalDuration == TimeSpan.Zero)
        {
            return;
        }

        var target = CurrentPosition + TimeSpan.FromSeconds(deltaSeconds);
        SeekTo(target);
    }

    public void SeekTo(TimeSpan target)
    {
        var clamped = TimeSpan.FromSeconds(Math.Clamp(target.TotalSeconds, 0, Math.Max(0, TotalDuration.TotalSeconds)));
        CurrentPosition = clamped;
        NotifyTimeProperties();
        SeekRequested?.Invoke(this, clamped);
    }

    public void UpdatePlaybackPosition(TimeSpan position)
    {
        CurrentPosition = position;
        NotifyTimeProperties();
    }

    public void OnMediaOpened(TimeSpan naturalDuration)
    {
        if (naturalDuration > TimeSpan.Zero)
        {
            TotalDuration = naturalDuration;
            NotifyTimeProperties();
        }
    }

    public void OnMediaEnded()
    {
        IsPlaying = false;
        CurrentPosition = TotalDuration;
        NotifyTimeProperties();
    }

    public void OnMediaFailed(string error)
    {
        ErrorMessage = $"Playback error: {error}";
        IsPlaying = false;
        _logger.LogWarning("Playback failed for {FilePath}: {Error}", FilePath, error);
    }

    private void NotifyTimeProperties()
    {
        OnPropertyChanged(nameof(CurrentPosition));
        OnPropertyChanged(nameof(TotalDuration));
        OnPropertyChanged(nameof(PositionFormatted));
        OnPropertyChanged(nameof(DurationFormatted));
        OnPropertyChanged(nameof(PositionSeconds));
        OnPropertyChanged(nameof(TotalDurationSeconds));
    }

    private void OpenInExternalPlayer()
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(FilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to launch external player for {FilePath}", FilePath);
        }
    }

    private void RevealInExplorer()
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            return;
        }

        try
        {
            Process.Start("explorer.exe", $"/select,\"{FilePath}\"");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reveal file in Explorer {FilePath}", FilePath);
        }
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time.TotalHours >= 1.0)
        {
            return time.ToString(@"hh\:mm\:ss");
        }

        return time.ToString(@"mm\:ss");
    }
}
