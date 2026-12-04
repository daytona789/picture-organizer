using PictureOrganizer.App.ViewModels;

namespace PictureOrganizer.App.Services;

public sealed class NavigationService : INavigationService
{
    private readonly List<NavigationItem> _items = [];

    public IReadOnlyList<NavigationItem> Items => _items;

    public event EventHandler<ViewModelBase>? CurrentChanged;

    public void Register(string key, Func<ViewModelBase> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        if (_items.Any(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Navigation key '{key}' is already registered.");
        }

        var displayName = char.ToUpperInvariant(key[0]) + key[1..];
        _items.Add(new NavigationItem(key, displayName, factory));
    }

    public void Navigate(string key)
    {
        var item = _items.FirstOrDefault(candidate =>
            string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Navigation key '{key}' is not registered.");

        var viewModel = item.Factory();
        CurrentChanged?.Invoke(this, viewModel);
    }
}
