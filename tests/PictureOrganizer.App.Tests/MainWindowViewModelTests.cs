using PictureOrganizer.App.Services;
using PictureOrganizer.App.ViewModels;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class MainWindowViewModelTests
{
    [Fact]
    public void Initial_state_has_no_selection_and_no_page()
    {
        var viewModel = CreateViewModel();

        Assert.Null(viewModel.SelectedItem);
        Assert.Null(viewModel.CurrentPage);
        Assert.Equal(4, viewModel.NavigationItems.Count);
    }

    [Fact]
    public void Initialize_selects_the_first_navigation_target()
    {
        var viewModel = CreateViewModel();

        viewModel.Initialize();

        Assert.Equal("library", viewModel.SelectedItem?.Key);
        Assert.IsType<StubViewModel>(viewModel.CurrentPage);
        Assert.Equal("Library", viewModel.CurrentPage?.DisplayName);
    }

    [Fact]
    public void Selecting_another_item_navigates_to_its_view_model()
    {
        var viewModel = CreateViewModel();
        viewModel.Initialize();

        viewModel.SelectedItem = viewModel.NavigationItems[2];

        Assert.Equal("search", viewModel.SelectedItem.Key);
        var page = Assert.IsType<StubViewModel>(viewModel.CurrentPage);
        Assert.Equal("Search", page.DisplayName);
    }

    [Fact]
    public void Navigation_service_rejects_unknown_keys()
    {
        var navigation = new NavigationService();

        Assert.Throws<KeyNotFoundException>(() => navigation.Navigate("does-not-exist"));
    }

    [Fact]
    public void Navigation_service_rejects_duplicate_keys()
    {
        var navigation = new NavigationService();
        navigation.Register("library", () => new StubViewModel("Library"));

        Assert.Throws<InvalidOperationException>(
            () => navigation.Register("library", () => new StubViewModel("Again")));
    }

    private static MainWindowViewModel CreateViewModel()
    {
        INavigationService navigation = new NavigationService();
        navigation.Register(NavigationKeys.Library, () => new StubViewModel("Library"));
        navigation.Register(NavigationKeys.Timeline, () => new StubViewModel("Timeline"));
        navigation.Register(NavigationKeys.Search, () => new StubViewModel("Search"));
        navigation.Register(NavigationKeys.Settings, () => new StubViewModel("Settings"));

        return new MainWindowViewModel(navigation, new StubLogger());
    }

    private sealed class StubViewModel(string displayName) : ViewModelBase(displayName);

    private sealed class StubLogger : Microsoft.Extensions.Logging.ILogger<MainWindowViewModel>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => false;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
        }
    }
}
