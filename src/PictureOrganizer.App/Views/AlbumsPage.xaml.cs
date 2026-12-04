using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PictureOrganizer.App.ViewModels;

namespace PictureOrganizer.App.Views;

/// <summary>Code-behind for albums: viewport events and Enter-key handling only.</summary>
public partial class AlbumsPage : UserControl
{
    public AlbumsPage()
    {
        InitializeComponent();
    }

    private AlbumsViewModel? ViewModel => DataContext as AlbumsViewModel;

    private void OnAlbumListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is not null && sender is ListBox listBox)
        {
            ViewModel.Columns = Math.Max(1, (int)(listBox.ActualWidth / AlbumsViewModel.TileSizePixels));
        }
    }

    private void OnAlbumListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var threshold = 2 * AlbumsViewModel.TileSizePixels;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - threshold)
        {
            ViewModel.OnScrolledNearBottom();
        }
    }

    private void OnNewAlbumNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.CreateAlbumCommand.CanExecute(null) == true)
        {
            ViewModel.CreateAlbumCommand.Execute(null);
            e.Handled = true;
        }
    }
}
