using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Scanning;

/// <summary>Outcome of one scanner run over one library.</summary>
public sealed record ScanResult(
    ScanGeneration Generation,
    IReadOnlyList<FileScanWarning> Warnings,
    bool ReconciliationSkipped,
    string? FailureReason)
{
    public bool Succeeded => Generation.Outcome == ScanOutcome.Completed;

    public static ScanResult Failed(ScanGeneration generation, string reason) =>
        new(generation, [], ReconciliationSkipped: true, FailureReason: reason);
}
