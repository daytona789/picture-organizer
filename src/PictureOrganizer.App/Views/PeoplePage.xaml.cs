using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PictureOrganizer.App.ViewModels;

namespace PictureOrganizer.App.Views;

public partial class PeoplePage : UserControl
{
    public PeoplePage()
    {
        InitializeComponent();
    }

    private PeopleViewModel? ViewModel => DataContext as PeopleViewModel;

    private void OnPersonPhotoListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is not null && sender is ListBox listBox)
        {
            ViewModel.Columns = Math.Max(1, (int)(listBox.ActualWidth / AlbumsViewModel.TileSizePixels));
        }
    }

    private void OnPersonPhotoListScrollChanged(object sender, ScrollChangedEventArgs e)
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

    private void OnNewPersonNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.CreatePersonCommand.CanExecute(null) == true)
        {
            ViewModel.CreatePersonCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.SaveRenameCommand.CanExecute(null) == true)
        {
            ViewModel.SaveRenameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ViewModel?.CancelRenameCommand.CanExecute(null) == true)
        {
            ViewModel.CancelRenameCommand.Execute(null);
            e.Handled = true;
        }
    }
}
