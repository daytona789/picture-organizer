using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PictureOrganizer.App.ViewModels;

namespace PictureOrganizer.App.Views;

public partial class VideoPlayerModal : UserControl
{
    private readonly DispatcherTimer _positionTimer;
    private bool _isDraggingScrubber;
    private VideoPlayerViewModel? _viewModel;

    public VideoPlayerModal()
    {
        InitializeComponent();

        _positionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _positionTimer.Tick += PositionTimer_Tick;

        DataContextChanged += VideoPlayerModal_DataContextChanged;
        Loaded += (_, _) => Focus();
        IsVisibleChanged += VideoPlayerModal_IsVisibleChanged;
    }

    private void VideoPlayerModal_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Visibility == Visibility.Visible)
        {
            Focus();
            if (_viewModel?.FilePath is not null)
            {
                PlayerMediaElement.Source = new Uri(_viewModel.FilePath);
                PlayerMediaElement.Play();
                _positionTimer.Start();
            }
        }
        else
        {
            _positionTimer.Stop();
            PlayerMediaElement.Stop();
            PlayerMediaElement.Close();
        }
    }

    private void VideoPlayerModal_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PlayRequested -= ViewModel_PlayRequested;
            _viewModel.PauseRequested -= ViewModel_PauseRequested;
            _viewModel.SeekRequested -= ViewModel_SeekRequested;
            _viewModel.StopRequested -= ViewModel_StopRequested;
        }

        _viewModel = DataContext as VideoPlayerViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PlayRequested += ViewModel_PlayRequested;
            _viewModel.PauseRequested += ViewModel_PauseRequested;
            _viewModel.SeekRequested += ViewModel_SeekRequested;
            _viewModel.StopRequested += ViewModel_StopRequested;
        }
    }

    private void ViewModel_PlayRequested(object? sender, EventArgs e)
    {
        PlayerMediaElement.Play();
        _positionTimer.Start();
    }

    private void ViewModel_PauseRequested(object? sender, EventArgs e)
    {
        PlayerMediaElement.Pause();
        _positionTimer.Stop();
    }

    private void ViewModel_SeekRequested(object? sender, TimeSpan target)
    {
        PlayerMediaElement.Position = target;
    }

    private void ViewModel_StopRequested(object? sender, EventArgs e)
    {
        _positionTimer.Stop();
        PlayerMediaElement.Stop();
        PlayerMediaElement.Close();
    }

    private void PositionTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isDraggingScrubber && _viewModel is not null && _viewModel.IsPlaying)
        {
            _viewModel.UpdatePlaybackPosition(PlayerMediaElement.Position);
        }
    }

    private void PlayerMediaElement_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (PlayerMediaElement.NaturalDuration.HasTimeSpan)
        {
            _viewModel.OnMediaOpened(PlayerMediaElement.NaturalDuration.TimeSpan);
        }

        PlayerMediaElement.Play();
        _positionTimer.Start();
    }

    private void PlayerMediaElement_MediaEnded(object sender, RoutedEventArgs e)
    {
        _positionTimer.Stop();
        _viewModel?.OnMediaEnded();
    }

    private void PlayerMediaElement_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        _positionTimer.Stop();
        _viewModel?.OnMediaFailed(e.ErrorException?.Message ?? "Video decoder error");
    }

    private void PlayerMediaElement_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _viewModel?.TogglePlayPause();
    }

    private void TimelineSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingScrubber = true;
    }

    private void TimelineSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _isDraggingScrubber = false;
        if (_viewModel is not null)
        {
            PlayerMediaElement.Position = TimeSpan.FromSeconds(TimelineSlider.Value);
        }
    }

    private void UserControl_KeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsOpen)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Space:
                _viewModel.TogglePlayPause();
                e.Handled = true;
                break;
            case Key.Escape:
                _viewModel.CloseVideo();
                e.Handled = true;
                break;
            case Key.Left:
                _viewModel.SeekRelative(-5.0);
                e.Handled = true;
                break;
            case Key.Right:
                _viewModel.SeekRelative(5.0);
                e.Handled = true;
                break;
            case Key.M:
                _viewModel.ToggleMute();
                e.Handled = true;
                break;
        }
    }
}
