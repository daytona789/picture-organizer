using CommunityToolkit.Mvvm.ComponentModel;

namespace PictureOrganizer.App.ViewModels;

/// <summary>Base class for all view models.</summary>
public abstract class ViewModelBase : ObservableObject
{
    protected ViewModelBase(string displayName)
    {
        DisplayName = displayName;
    }

    /// <summary>Human-readable page name shown in the shell.</summary>
    public string DisplayName { get; }
}
