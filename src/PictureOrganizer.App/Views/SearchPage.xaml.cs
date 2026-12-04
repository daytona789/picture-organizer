using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.Views;

/// <summary>
/// Code-behind for the search page: viewport events, Enter-to-search, and filter-picker
/// gestures. All query state and logic live in <see cref="SearchViewModel"/>.
/// </summary>
public partial class SearchPage : UserControl
{
    public SearchPage()
    {
        InitializeComponent();
    }

    private SearchViewModel? ViewModel => DataContext as SearchViewModel;

    /// <summary>Enter in the search box runs the search without needing the button.</summary>
    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.RunSearchCommand.CanExecute(null) == true)
        {
            ViewModel.RunSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Enter in the AI box runs the meaning-based search (ADR 0017).</summary>
    private void OnSemanticBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.RunSearchCommand.CanExecute(null) == true)
        {
            ViewModel.RunSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Re-chunks rows when the viewport width changes so tiles fill each row.</summary>
    private void OnResultListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is null || sender is not ListBox listBox)
        {
            return;
        }

        var columns = Math.Max(1, (int)(listBox.ActualWidth / PagedTileBrowserViewModelBase.TileSizePixels));
        ViewModel.Columns = columns;
    }

    /// <summary>Loads the next page when the user scrolls near the bottom.</summary>
    private void OnResultListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        // Trigger two rows early so the next page is usually ready before the edge.
        var threshold = 2 * PagedTileBrowserViewModelBase.TileSizePixels;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - threshold)
        {
            ViewModel.OnScrolledNearBottom();
        }
    }

    /// <summary>Rating picker maps "Any" to null; the VM re-runs on every change.</summary>
    private void OnMinRatingPicked(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null || sender is not ComboBox picker)
        {
            return;
        }

        var tag = (picker.SelectedItem as ComboBoxItem)?.Tag;
        ViewModel.MinRatingChoice = tag is string text && int.TryParse(text, out var rating) ? rating : null;
    }

    /// <summary>Tag picker maps "no selection" to null; the VM re-runs on every change.</summary>
    private void OnTagFilterPicked(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null && sender is ComboBox picker)
        {
            ViewModel.SelectedTagFilter = picker.SelectedItem as Tag;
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
