using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.Views;

/// <summary>
/// Code-behind for the gallery: translates viewport events (resize, scroll position)
/// and small input gestures into view-model commands. All logic lives in the VM.
/// </summary>
public partial class GalleryPage : UserControl
{
    public GalleryPage()
    {
        InitializeComponent();
    }

    private GalleryViewModel? ViewModel => DataContext as GalleryViewModel;

    /// <summary>Re-chunks rows when the viewport width changes so tiles fill each row.</summary>
    private void OnGalleryListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is null || sender is not ListBox listBox)
        {
            return;
        }

        var columns = Math.Max(1, (int)(listBox.ActualWidth / GalleryViewModel.TileSizePixels));
        ViewModel.Columns = columns;
    }

    /// <summary>Loads the next page when the user scrolls near the bottom.</summary>
    private void OnGalleryListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        // Trigger two rows early so the next page is usually ready before the edge.
        var threshold = 2 * GalleryViewModel.TileSizePixels;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - threshold)
        {
            ViewModel.OnScrolledNearBottom();
        }
    }

    /// <summary>Enter in the tag box applies the tag without needing a button click.</summary>
    private void OnTagInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.AddTagCommand.CanExecute(ViewModel.NewTagName) == true)
        {
            ViewModel.AddTagCommand.Execute(ViewModel.NewTagName);
            e.Handled = true;
        }
    }

    /// <summary>Picking an album adds the picture; the picker resets so it can be reused.</summary>
    private void OnAlbumPicked(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox picker || ViewModel is null)
        {
            return;
        }

        var album = (e.AddedItems.Count > 0 ? e.AddedItems[0] as AlbumSummary : null)
            ?? picker.SelectedItem as AlbumSummary;

        if (album is null)
        {
            return;
        }

        picker.SelectedIndex = -1;

        if (ViewModel.AddToAlbumCommand.CanExecute(album))
        {
            ViewModel.AddToAlbumCommand.Execute(album);
        }
    }

    /// <summary>Assigns a face to the selected person from the combo box.</summary>
    private void OnFacePersonSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox comboBox || comboBox.DataContext is not FaceTagViewModel faceTag || ViewModel is null)
        {
            return;
        }

        if (comboBox.SelectedItem is PictureOrganizer.Core.Entities.PersonSummary person)
        {
            if (faceTag.PersonId != person.Id)
            {
                _ = ViewModel.AssignFaceAsync(faceTag, person);
            }
        }
    }

    private void OnBatchTagInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.BatchAddTagCommand.CanExecute(null) == true)
        {
            ViewModel.BatchAddTagCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnBatchAlbumPicked(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox picker || ViewModel is null)
        {
            return;
        }

        var album = (e.AddedItems.Count > 0 ? e.AddedItems[0] as AlbumSummary : null)
            ?? picker.SelectedItem as AlbumSummary;

        if (album is null)
        {
            return;
        }

        picker.SelectedIndex = -1;

        if (ViewModel.BatchAddToAlbumCommand.CanExecute(album))
        {
            ViewModel.BatchAddToAlbumCommand.Execute(album);
        }
    }
}
