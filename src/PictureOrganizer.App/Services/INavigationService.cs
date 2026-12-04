using PictureOrganizer.App.ViewModels;

namespace PictureOrganizer.App.Services;

/// <summary>Registry-based navigation between top-level pages.</summary>
public interface INavigationService
{
    /// <summary>All registered navigation targets in display order.</summary>
    IReadOnlyList<NavigationItem> Items { get; }

    /// <summary>Raised after a navigation target produced its view model.</summary>
    event EventHandler<ViewModelBase>? CurrentChanged;

    void Register(string key, Func<ViewModelBase> factory);

    /// <exception cref="KeyNotFoundException">Thrown when <paramref name="key"/> was never registered.</exception>
    void Navigate(string key);
}

/// <summary>A single navigation target.</summary>
public sealed class NavigationItem(string key, string displayName, Func<ViewModelBase> factory)
{
    public string Key { get; } = key;

    public string DisplayName { get; } = displayName;

    public Func<ViewModelBase> Factory { get; } = factory;
}

/// <summary>Well-known navigation keys.</summary>
public static class NavigationKeys
{
    public const string Library = "library";
    public const string Gallery = "gallery";
    public const string Timeline = "timeline";
    public const string Albums = "albums";
    public const string Places = "places";
    public const string People = "people";
    public const string Search = "search";
    public const string Duplicates = "duplicates";
    public const string Similar = "similar";
    public const string Jobs = "jobs";
    public const string Organize = "organize";
    public const string Settings = "settings";
    public const string Diagnostics = "diagnostics";
}
