using System.IO;
using System.Text.Json;

namespace PictureOrganizer.Infrastructure.Vision;

/// <summary>
/// Configuration for <see cref="LmStudioVisionClient"/>. Loaded from an optional
/// vision.json in the data directory (documented in docs/local-ai.md); absent file
/// means defaults with no model selected, which keeps the assistant unavailable
/// but the application fully functional.
/// </summary>
public sealed record LmStudioVisionOptions(
    string EndpointBase,

    /// <summary>Explicit model selection is required before any analysis runs.</summary>
    string? ModelId,
    int DetectionTimeoutSeconds,
    int RequestTimeoutSeconds,

    /// <summary>Directory vision.json lives in; null for defaults that were never loaded from disk.</summary>
    string? DataDirectory = null)
{
    public const string DefaultEndpointBase = "http://127.0.0.1:1234";
    public const int DefaultDetectionTimeoutSeconds = 3;
    public const int DefaultRequestTimeoutSeconds = 120;

    public static LmStudioVisionOptions Defaults { get; } =
        new(DefaultEndpointBase, null, DefaultDetectionTimeoutSeconds, DefaultRequestTimeoutSeconds);

    /// <summary>Reads vision.json ({ "endpoint": ..., "modelId": ..., ... }); missing or broken files fall back to defaults.</summary>
    public static LmStudioVisionOptions Load(string dataDirectory)
    {
        try
        {
            var path = Path.Combine(dataDirectory, "vision.json");
            if (!File.Exists(path))
            {
                // Carrying DataDirectory lets a runtime model choice create the file.
                return Defaults with { DataDirectory = dataDirectory };
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;

            var endpoint = root.TryGetProperty("endpoint", out var endpointElement)
                && endpointElement.ValueKind == JsonValueKind.String
                ? endpointElement.GetString()
                : null;
            var modelId = root.TryGetProperty("modelId", out var modelElement)
                && modelElement.ValueKind == JsonValueKind.String
                ? modelElement.GetString()
                : null;
            var detectionTimeout = ReadInt(root, "detectionTimeoutSeconds", DefaultDetectionTimeoutSeconds);
            var requestTimeout = ReadInt(root, "requestTimeoutSeconds", DefaultRequestTimeoutSeconds);

            return new LmStudioVisionOptions(
                string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpointBase : endpoint!.Trim(),
                string.IsNullOrWhiteSpace(modelId) ? null : modelId!.Trim(),
                detectionTimeout,
                requestTimeout,
                dataDirectory);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return Defaults with { DataDirectory = dataDirectory };
        }
    }

    /// <summary>
    /// Persists the options to vision.json in the given directory, creating it when
    /// missing. Writes exactly the four managed fields; hand-edited unknown fields are
    /// not preserved (documented in docs/local-ai.md).
    /// </summary>
    public static void Save(string dataDirectory, LmStudioVisionOptions options)
    {
        ArgumentNullException.ThrowIfNull(dataDirectory);
        ArgumentNullException.ThrowIfNull(options);

        Directory.CreateDirectory(dataDirectory);
        var payload = JsonSerializer.Serialize(
            new
            {
                endpoint = options.EndpointBase,
                modelId = options.ModelId,
                detectionTimeoutSeconds = options.DetectionTimeoutSeconds,
                requestTimeoutSeconds = options.RequestTimeoutSeconds,
            });
        File.WriteAllText(Path.Combine(dataDirectory, "vision.json"), payload);
    }

    private static int ReadInt(JsonElement root, string name, int fallback)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt32(out var value) || value <= 0)
        {
            return fallback;
        }

        return value;
    }
}
