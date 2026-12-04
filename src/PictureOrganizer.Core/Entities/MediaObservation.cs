namespace PictureOrganizer.Core.Entities;

/// <summary>
/// A fresh on-disk observation for an already-cataloged item, recorded by the scanner.
/// Batching these keeps one transaction per chunk instead of per file (ADR 0046).
/// </summary>
public sealed record MediaObservation(
    long MediaItemId,
    long FileSizeBytes,
    DateTimeOffset LastWriteTimeUtc,
    MediaItemStatus Status);
