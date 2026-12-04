using System.Windows;
using System.Windows.Controls;
using PictureOrganizer.App.ViewModels;

namespace PictureOrganizer.App.Views;

public partial class OrganizePage : UserControl
{
    public OrganizePage()
    {
        InitializeComponent();
    }

    private OrganizeViewModel? ViewModel => DataContext as OrganizeViewModel;

    /// <summary>
    /// Deleting audit rows is never automatic (ADR 0052): the click must be confirmed, and the
    /// prompt names what disappears and what does not.
    /// </summary>
    private async void OnClearJournalClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var message =
            $"Delete all {viewModel.JournalEntryCount:N0} journal row(s)?\n\n" +
            "This removes the audit record of past copies made by the organizer. " +
            "Copied files, original photos, and the catalog stay exactly as they are. " +
            "Export the journal first if you want to keep it.";

        var owner = Window.GetWindow(this);
        var answer = owner is null
            ? MessageBox.Show(message, "Clear operation journal", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(owner, message, "Clear operation journal", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes)
        {
            await viewModel.ClearJournalAsync();
        }
    }
}
