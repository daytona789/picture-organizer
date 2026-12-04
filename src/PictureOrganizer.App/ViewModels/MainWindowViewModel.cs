using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;

namespace PictureOrganizer.App.ViewModels;

/// <summary>Shell view model: owns navigation state and the currently displayed page.</summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly INavigationService _navigation;
    private readonly ILogger<MainWindowViewModel> _logger;

    public MainWindowViewModel(
        INavigationService navigation,
        ILogger<MainWindowViewModel> logger,
        VideoPlayerViewModel? videoPlayer = null)
        : base("Picture Organizer")
    {
        _navigation = navigation;
        _logger = logger;
        VideoPlayer = videoPlayer ?? new VideoPlayerViewModel();

        foreach (var item in navigation.Items)
        {
            NavigationItems.Add(new NavigationItemViewModel(item.Key, item.DisplayName));
        }

        _navigation.CurrentChanged += (_, viewModel) =>
        {
            CurrentPage = viewModel;
            _logger.LogInformation("Navigated to {Page}", viewModel.DisplayName);
        };
    }

    public ObservableCollection<NavigationItemViewModel> NavigationItems { get; } = [];

    public VideoPlayerViewModel VideoPlayer { get; }

    [ObservableProperty]
    private NavigationItemViewModel? _selectedItem;

    [ObservableProperty]
    private ViewModelBase? _currentPage;

    /// <summary>Selects the first navigation target. Called once at startup.</summary>
    public void Initialize()
    {
        SelectedItem ??= NavigationItems.FirstOrDefault();
    }

    partial void OnSelectedItemChanged(NavigationItemViewModel? value)
    {
        if (value is not null)
        {
            _navigation.Navigate(value.Key);
        }
    }
}

/// <summary>Bindable wrapper for a navigation entry in the sidebar.</summary>
public sealed class NavigationItemViewModel
{
    public string Key { get; }

    public string DisplayName { get; }

    public string Icon { get; }

    public string Category { get; }

    public string? Badge { get; }

    public NavigationItemViewModel(
        string key,
        string displayName,
        string? icon = null,
        string? category = null,
        string? badge = null)
    {
        Key = key;
        DisplayName = displayName;
        Icon = icon ?? ResolveDefaultIcon(key);
        Category = category ?? ResolveDefaultCategory(key);
        Badge = badge;
    }

    private static string ResolveDefaultIcon(string key) => key.ToLowerInvariant() switch
    {
        "gallery" => "🖼️",
        "timeline" => "📅",
        "library" => "📁",
        "albums" => "✨",
        "places" => "📍",
        "people" => "👥",
        "search" => "🔍",
        "duplicates" => "👯",
        "similar" => "🔭",
        "organize" => "📂",
        "jobs" => "⚙️",
        "settings" => "🔧",
        "diagnostics" => "🩺",
        _ => "📄"
    };

    private static string ResolveDefaultCategory(string key) => key.ToLowerInvariant() switch
    {
        "gallery" or "timeline" or "library" => "LIBRARY",
        "albums" or "places" or "people" or "search" => "COLLECTIONS",
        "duplicates" or "similar" or "organize" => "CURATION",
        "jobs" or "settings" or "diagnostics" => "SYSTEM",
        _ => "OTHER"
    };
}
