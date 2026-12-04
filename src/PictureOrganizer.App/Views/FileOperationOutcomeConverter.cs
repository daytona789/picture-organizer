using System.Globalization;
using System.Windows.Data;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.Views;

/// <summary>Renders a <see cref="FileOperationOutcome"/> as user-facing journal text (ADR 0049).</summary>
public sealed class FileOperationOutcomeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is FileOperationOutcome outcome
            ? outcome switch
            {
                FileOperationOutcome.Copied => "Copied",
                FileOperationOutcome.ConflictCopied => "Copied (renamed)",
                FileOperationOutcome.Failed => "Failed",
                _ => outcome.ToString(),
            }
            : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
