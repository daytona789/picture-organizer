namespace PictureOrganizer.Core.Entities;

/// <summary>A user-selected picture folder root. Files stay in place; this is catalog metadata only.</summary>
public sealed record Library(
    long Id,
    string Name,
    string RootPath,
    string NormalizedRootPath,
    DateTimeOffset CreatedAtUtc);
