namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Level-3 AI contract (docs/local-ai.md): an optional local vision-language assistant
/// (LM Studio) that captions and suggests tags for explicitly analyzed pictures.
/// Never a mandatory dependency: implementations must fail soft when the server is
/// absent, model-less, slow, or misconfigured. Suggestions are advisory only — they are
/// never auto-approved into the tag catalog. Images travel strictly to a loopback
/// endpoint; originals are never sent, only stripped previews built by the implementation.
/// </summary>
public interface ILocalVisionAssistant
{
    /// <summary>Server/model facts right now; cheap, safe to call repeatedly.</summary>
    VisionServiceInfo Describe();

    /// <summary>
    /// Selects the active vision model by id, persists the choice to vision.json, and
    /// makes it effective immediately for subsequent analyses. The id should come from
    /// <see cref="VisionServiceInfo.ModelIds"/>.
    /// </summary>
    void SelectModel(string modelId);

    /// <summary>
    /// Analyzes one picture: builds a temporary stripped preview internally (never sends
    /// the original), asks the assistant for a strict-JSON caption + tag suggestions,
    /// and returns a result object — never throws for unavailable/invalid conditions.
    /// </summary>
    Task<VisionAnalysisResult> AnalyzeImageAsync(string imagePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to start the local LM Studio server via the installed CLI (lms.exe) if it is
    /// not already reachable, and auto-selects a loaded vision model when none is configured.
    /// Never throws; returns the resulting <see cref="VisionServiceInfo"/>.
    /// </summary>
    Task<VisionServiceInfo> TryStartServerAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Describe());
}

/// <summary>Facts about the local vision server and selected model.</summary>
public sealed record VisionServiceInfo(
    bool IsAvailable,

    /// <summary>Loopback base URL probed or used (e.g. "http://127.0.0.1:1234").</summary>
    string EndpointBase,

    /// <summary>Model ids reported by the server when reachable; empty otherwise.</summary>
    IReadOnlyList<string> ModelIds,

    /// <summary>Explicitly configured model id; null until the user selects one.</summary>
    string? SelectedModelId,

    /// <summary>Why the assistant is unavailable; null when available.</summary>
    string? UnavailableReason)
{
    public static VisionServiceInfo Missing(string endpointBase, string reason) =>
        new(false, endpointBase, [], null, reason);
}

/// <summary>One analysis attempt: caption + advisory tags, or a plain-language error.</summary>
public sealed record VisionAnalysisResult(
    bool Success,
    string? Caption,
    IReadOnlyList<string> TagSuggestions,

    /// <summary>Wall-clock round trip in milliseconds; 0 when nothing was asked.</summary>
    double LatencyMs,
    string? Error)
{
    public static VisionAnalysisResult Ok(string caption, IReadOnlyList<string> tags, double latencyMs) =>
        new(true, caption, tags, latencyMs, null);

    public static VisionAnalysisResult Fail(string error) => new(false, null, [], 0, error);
}
