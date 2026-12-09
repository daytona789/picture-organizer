using PictureOrganizer.App.ViewModels;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class VideoPlayerViewModelTests
{
    [Fact]
    public void Initial_state_is_closed_and_stopped()
    {
        var vm = new VideoPlayerViewModel();

        Assert.False(vm.IsOpen);
        Assert.False(vm.IsPlaying);
        Assert.False(vm.IsMuted);
        Assert.Equal(0.85, vm.Volume);
        Assert.Null(vm.FilePath);
        Assert.Null(vm.Title);
        Assert.Equal(TimeSpan.Zero, vm.CurrentPosition);
        Assert.Equal(TimeSpan.Zero, vm.TotalDuration);
        Assert.Equal("00:00", vm.PositionFormatted);
        Assert.Equal("--:--", vm.DurationFormatted);
    }

    [Fact]
    public void OpenVideo_populates_metadata_and_requests_play()
    {
        var vm = new VideoPlayerViewModel();
        var playRequested = false;
        vm.PlayRequested += (_, _) => playRequested = true;

        vm.OpenVideo(@"C:\Photos\vacation.mp4", "vacation.mp4", 125.5);

        Assert.True(vm.IsOpen);
        Assert.True(vm.IsPlaying);
        Assert.True(playRequested);
        Assert.Equal(@"C:\Photos\vacation.mp4", vm.FilePath);
        Assert.Equal("vacation.mp4", vm.Title);
        Assert.Equal(125.5, vm.TotalDuration.TotalSeconds, precision: 1);
        Assert.Equal("02:05", vm.DurationFormatted);
        Assert.Equal("00:00", vm.PositionFormatted);
    }

    [Fact]
    public void CloseVideo_resets_state_and_fires_stop()
    {
        var vm = new VideoPlayerViewModel();
        var stopRequested = false;
        vm.StopRequested += (_, _) => stopRequested = true;

        vm.OpenVideo(@"C:\Photos\clip.mp4", "clip.mp4", 60);
        vm.CloseVideo();

        Assert.False(vm.IsOpen);
        Assert.False(vm.IsPlaying);
        Assert.True(stopRequested);
        Assert.Equal(TimeSpan.Zero, vm.CurrentPosition);
    }

    [Fact]
    public void TogglePlayPause_alternates_playback_state_and_events()
    {
        var vm = new VideoPlayerViewModel();
        var plays = 0;
        var pauses = 0;
        vm.PlayRequested += (_, _) => plays++;
        vm.PauseRequested += (_, _) => pauses++;

        vm.OpenVideo(@"C:\Photos\clip.mp4", "clip.mp4", 60); // plays = 1, IsPlaying = true
        Assert.True(vm.IsPlaying);

        vm.TogglePlayPauseCommand.Execute(null); // pause
        Assert.False(vm.IsPlaying);
        Assert.Equal(1, pauses);

        vm.TogglePlayPauseCommand.Execute(null); // resume
        Assert.True(vm.IsPlaying);
        Assert.Equal(2, plays);
    }

    [Fact]
    public void ToggleMute_toggles_muted_flag()
    {
        var vm = new VideoPlayerViewModel();
        Assert.False(vm.IsMuted);

        vm.ToggleMuteCommand.Execute(null);
        Assert.True(vm.IsMuted);

        vm.ToggleMuteCommand.Execute(null);
        Assert.False(vm.IsMuted);
    }

    [Fact]
    public void SeekRelative_clamps_position_within_bounds_and_fires_event()
    {
        var vm = new VideoPlayerViewModel();
        TimeSpan? requestedSeek = null;
        vm.SeekRequested += (_, target) => requestedSeek = target;

        vm.OpenVideo(@"C:\Photos\clip.mp4", "clip.mp4", 100);

        // Seek forward 15s from 0
        vm.SeekRelativeCommand.Execute(15.0);
        Assert.Equal(TimeSpan.FromSeconds(15), vm.CurrentPosition);
        Assert.Equal(TimeSpan.FromSeconds(15), requestedSeek);

        // Seek backward 30s (should clamp to 0)
        vm.SeekRelativeCommand.Execute(-30.0);
        Assert.Equal(TimeSpan.Zero, vm.CurrentPosition);
        Assert.Equal(TimeSpan.Zero, requestedSeek);

        // Seek forward 150s (should clamp to 100s)
        vm.SeekRelativeCommand.Execute(150.0);
        Assert.Equal(TimeSpan.FromSeconds(100), vm.CurrentPosition);
        Assert.Equal(TimeSpan.FromSeconds(100), requestedSeek);
    }

    [Fact]
    public void PositionSeconds_setter_updates_position_and_fires_seek()
    {
        var vm = new VideoPlayerViewModel();
        TimeSpan? requestedSeek = null;
        vm.SeekRequested += (_, target) => requestedSeek = target;

        vm.OpenVideo(@"C:\Photos\clip.mp4", "clip.mp4", 120);

        vm.PositionSeconds = 42.0;
        Assert.Equal(TimeSpan.FromSeconds(42), vm.CurrentPosition);
        Assert.Equal(TimeSpan.FromSeconds(42), requestedSeek);
        Assert.Equal("00:42", vm.PositionFormatted);
    }

    [Fact]
    public void Volume_clamps_between_0_and_1_and_unmutes_when_raised()
    {
        var vm = new VideoPlayerViewModel();
        vm.IsMuted = true;

        vm.Volume = 0.75;
        Assert.Equal(0.75, vm.Volume);
        Assert.False(vm.IsMuted);

        vm.Volume = 1.5;
        Assert.Equal(1.0, vm.Volume);

        vm.Volume = -0.5;
        Assert.Equal(0.0, vm.Volume);
    }

    [Fact]
    public void Formatting_renders_hours_when_duration_exceeds_one_hour()
    {
        var vm = new VideoPlayerViewModel();
        vm.OpenVideo(@"C:\Photos\movie.mp4", "movie.mp4", 3665); // 1h 1m 5s

        Assert.Equal("01:01:05", vm.DurationFormatted);

        vm.CurrentPosition = TimeSpan.FromSeconds(3605);
        Assert.Equal("01:00:05", vm.PositionFormatted);
    }

    [Fact]
    public void HasError_reflects_ErrorMessage_lifecycle()
    {
        var vm = new VideoPlayerViewModel();
        Assert.False(vm.HasError);

        vm.OnMediaFailed("Codec not found");
        Assert.True(vm.HasError);
        Assert.Contains("Codec not found", vm.ErrorMessage);

        vm.CloseVideo();
        Assert.False(vm.HasError);
        Assert.Null(vm.ErrorMessage);
    }
}
