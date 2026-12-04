namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Per-id outcome of one atomic bulk write (ADR 0051). <see cref="ChangedIds"/> are the rows the
/// transaction actually modified; <see cref="SkippedIds"/> were requested but left alone because
/// they were already in the requested state or no longer exist. Both lists preserve request
/// order, and together they always contain exactly the requested ids (duplicates included).
/// </summary>
public sealed record BulkWriteResult(IReadOnlyList<long> ChangedIds, IReadOnlyList<long> SkippedIds)
{
    /// <summary>Result for an empty request.</summary>
    public static BulkWriteResult Empty { get; } = new([], []);

    public int ChangedCount => ChangedIds.Count;

    public int SkippedCount => SkippedIds.Count;

    public int RequestedCount => ChangedIds.Count + SkippedIds.Count;
}
