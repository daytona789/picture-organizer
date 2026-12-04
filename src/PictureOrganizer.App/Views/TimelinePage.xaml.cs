using System.Windows;
using System.Windows.Controls;
using PictureOrganizer.App.ViewModels;

namespace PictureOrganizer.App.Views;

/// <summary>Code-behind for the timeline: viewport events only; logic lives in the VM.</summary>
public partial class TimelinePage : UserControl
{
    public TimelinePage()
    {
        InitializeComponent();
    }

    private TimelineViewModel? ViewModel => DataContext as TimelineViewModel;

    private void OnTimelineSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is not null && sender is ListBox listBox)
        {
            ViewModel.Columns = Math.Max(1, (int)(listBox.ActualWidth / TimelineViewModel.TileSizePixels));
        }
    }

    private void OnTimelineScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var threshold = 2 * TimelineViewModel.TileSizePixels;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - threshold)
        {
            ViewModel.OnScrolledNearBottom();
        }
    }
}
