using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.ViewModels;

/// <summary>Displays runtime and environment facts about the running application.</summary>
public sealed partial class DiagnosticsViewModel : ViewModelBase
{
    private readonly IApplicationPaths _paths;

    private readonly IImageTextEmbedder _embedder;

    private readonly ILocalVisionAssistant _vision;

    private readonly IFaceAnalyzer _faces;

    private readonly IOcrExtractor _ocr;

    private readonly Services.BitmapLruCache _textureCache;

    public DiagnosticsViewModel(
        IApplicationPaths paths,
        IImageTextEmbedder embedder,
        ILocalVisionAssistant vision,
        IFaceAnalyzer faces,
        IOcrExtractor ocr,
        Services.BitmapLruCache? textureCache = null)
        : base("Diagnostics")
    {
        _paths = paths;
        _embedder = embedder;
        _vision = vision;
        _faces = faces;
        _ocr = ocr;
        _textureCache = textureCache ?? Services.BitmapLruCache.Default;
        Refresh();
    }

    public ObservableCollection<DiagnosticsEntry> Entries { get; } = [];

    /// <summary>Re-reads all diagnostic values. Bound to the Refresh button.</summary>
    [RelayCommand]
    private void Refresh()
    {
        Entries.Clear();

        Add("Application", "Picture Organizer");
        Add("Version", GetVersion());
        Add("Target framework", RuntimeInformation.FrameworkDescription);
        Add("Runtime version", Environment.Version.ToString());
        Add("Operating system", RuntimeInformation.OSDescription);
        Add("Process architecture", RuntimeInformation.ProcessArchitecture.ToString());
        Add("64-bit process", Environment.Is64BitProcess ? "Yes" : "No");
        Add("Data directory", _paths.DataDirectory);
        Add("Catalog database", _paths.CatalogDatabasePath);
        Add("Cache directory", _paths.CacheDirectory);
        Add("Logs directory", _paths.LogsDirectory);
        AddTextureCacheEntries();
        AddSemanticModelEntries();
        AddVisionEntries();
        AddFacePackEntry();
        AddOcrPackEntry();
    }

    private void AddTextureCacheEntries()
    {
        Add("Texture cache items", $"{_textureCache.Count:N0} / {_textureCache.MaxCapacity:N0} capacity");
        Add("Texture cache memory", $"{_textureCache.EstimatedSizeMb:F1} MB (Limit: {_textureCache.MaxSizeBytes / (1024.0 * 1024.0):F0} MB)");
        Add("Texture cache performance", $"{_textureCache.Hits:N0} hits, {_textureCache.Misses:N0} misses ({_textureCache.HitRatio:P1} hit ratio)");
    }

    /// <summary>Level-2 AI status: installed model pack facts, or why it is absent.</summary>
    private void AddSemanticModelEntries()
    {
        Add("Models directory", _paths.ModelsDirectory);

        EmbeddingModelInfo info;
        try
        {
            info = _embedder.Describe();
        }
        catch (Exception ex)
        {
            Add("AI model", $"Status check failed: {ex.Message}");
            return;
        }

        if (info.IsAvailable)
        {
            Add("AI model", $"{info.Description} · {info.Dimensions}-dimensional embeddings");
        }
        else if (info.UnavailableReason is not null)
        {
            Add("AI model", $"Not available — {info.UnavailableReason}");
        }
        else
        {
            Add("AI model", "Not installed");
        }
    }

    /// <summary>Level-3 AI status: local LM Studio server and selected model facts.</summary>
    private void AddVisionEntries()
    {
        VisionServiceInfo info;
        try
        {
            info = _vision.Describe();
        }
        catch (Exception ex)
        {
            Add("Vision assistant", $"Status check failed: {ex.Message}");
            return;
        }

        if (info.IsAvailable)
        {
            Add("Vision assistant", $"{info.SelectedModelId} · {info.EndpointBase} · {info.ModelIds.Count} model(s) loaded");
        }
        else if (info.UnavailableReason is not null)
        {
            Add("Vision assistant", $"Not available — {info.UnavailableReason}");
        }
        else
        {
            Add("Vision assistant", "Not configured");
        }
    }

    /// <summary>Level-3 AI status: local face model pack facts (ADR 0020).</summary>
    private void AddFacePackEntry()
    {
        FaceModelInfo info;
        try
        {
            info = _faces.Describe();
        }
        catch (Exception ex)
        {
            Add("Face models", $"Status check failed: {ex.Message}");
            return;
        }

        if (info.IsAvailable)
        {
            Add("Face models", info.Detail ?? "Available");
        }
        else if (info.UnavailableReason is not null)
        {
            Add("Face models", $"Not available — {info.UnavailableReason}");
        }
        else
        {
            Add("Face models", "Not installed");
        }
    }

    /// <summary>OCR engine status: local PP-OCR model pack facts (ADR 0023).</summary>
    private void AddOcrPackEntry()
    {
        OcrModelInfo info;
        try
        {
            info = _ocr.Describe();
        }
        catch (Exception ex)
        {
            Add("OCR model", $"Status check failed: {ex.Message}");
            return;
        }

        if (info.IsAvailable)
        {
            Add("OCR model", info.Description ?? "Available");
        }
        else if (info.UnavailableReason is not null)
        {
            Add("OCR model", $"Not available — {info.UnavailableReason}");
        }
        else
        {
            Add("OCR model", "Not installed");
        }
    }

    private void Add(string name, string value) =>
        Entries.Add(new DiagnosticsEntry(name, value));

    private static string GetVersion()
    {
        var assembly = typeof(DiagnosticsViewModel).Assembly;
        var version = assembly.GetName().Version?.ToString() ?? "unknown";

        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        return string.IsNullOrEmpty(informational) || informational == version
            ? version
            : $"{version} ({informational})";
    }
}

public sealed record DiagnosticsEntry(string Name, string Value);
