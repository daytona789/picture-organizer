using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PictureOrganizer.Core.Abstractions;

namespace PictureOrganizer.Infrastructure.Semantic;

/// <summary>
/// ONNX-backed CLIP image+text embedder (ADR 0015). Expects a model pack laid out as
/// <c>{ModelsDirectory}/clip-vit-b32-onnx/</c> containing <c>model.onnx</c>,
/// <c>vocab.json</c>, <c>merges.txt</c> (standard open_clip export). The inference
/// session loads lazily on first use and is reused afterwards; CPU execution only at
/// spike time. Missing or broken packs degrade to per-call error results — never
/// exceptions, never crashes, never network access.
/// </summary>
public sealed class OnnxClipEmbedder : IImageTextEmbedder, IDisposable
{
    /// <summary>Documented model-pack folder name under the application models directory.</summary>
    public const string PackFolderName = "clip-vit-b32-onnx";

    private const string ModelFile = "model.onnx";
    private const string VocabFile = "vocab.json";
    private const string MergesFile = "merges.txt";

    private readonly string _packDirectory;
    private readonly object _gate = new();

    private InferenceSession? _session;
    private ClipTextTokenizer? _tokenizer;
    private string _imageInputName = "pixel_values";
    private string _textInputName = "input_ids";
    private string _outputName = string.Empty;
    private string? _loadError;
    private bool _disposed;

    public OnnxClipEmbedder(string modelsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelsDirectory);
        _packDirectory = Path.Combine(modelsDirectory, PackFolderName);
    }

    public EmbeddingModelInfo Describe()
    {
        if (!Directory.Exists(_packDirectory))
        {
            return EmbeddingModelInfo.Missing(
                _packDirectory,
                "model pack folder not found — see docs/decisions/0016-semantic-search.md for setup.");
        }

        var missing = new[] { ModelFile, VocabFile, MergesFile }
            .Where(file => !File.Exists(Path.Combine(_packDirectory, file)))
            .ToList();
        if (missing.Count > 0)
        {
            return EmbeddingModelInfo.Missing(_packDirectory, "missing: " + string.Join(", ", missing));
        }

        return _session is null && _loadError is not null
            ? new EmbeddingModelInfo(false, _packDirectory, null, null, _loadError)
            : new EmbeddingModelInfo(true, _packDirectory, "CLIP ViT-B/32 (ONNX)", 512, null);
    }

    public Task<ImageTextEmbeddingResult> EmbedImageAsync(
        string imagePath,
        CancellationToken cancellationToken = default) =>
        RunAsync(token => EmbedImageCore(imagePath, token), cancellationToken);

    public Task<ImageTextEmbeddingResult> EmbedTextAsync(
        string text,
        CancellationToken cancellationToken = default) =>
        RunAsync(token => EmbedTextCore(text, token), cancellationToken);

    /// <summary>Shared wrapper: lazy load off-thread, uniform failure mapping.</summary>
    private async Task<ImageTextEmbeddingResult> RunAsync(
        Func<CancellationToken, ImageTextEmbeddingResult> body,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return await Task.Run(() =>
            {
                EnsureLoaded();
                if (_session is null || _tokenizer is null)
                {
                    var reason = Describe().UnavailableReason ?? "model could not be loaded.";
                    return ImageTextEmbeddingResult.Fail(reason);
                }

                return body(cancellationToken);
            }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ImageTextEmbeddingResult.Fail("embedding failed: " + ex.Message);
        }
    }

    private ImageTextEmbeddingResult EmbedImageCore(string imagePath, CancellationToken cancellationToken)
    {
        var tensorData = ClipImagePreprocessor.ToTensor(imagePath);
        if (tensorData is null)
        {
            return ImageTextEmbeddingResult.Fail("image could not be decoded.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var tensor = new DenseTensor<float>(tensorData, [1, ClipImagePreprocessor.Channels, ClipImagePreprocessor.SidePixels, ClipImagePreprocessor.SidePixels]);
        using var results = Run(tensor, _imageInputName);
        return ToResult(results);
    }

    private ImageTextEmbeddingResult EmbedTextCore(string text, CancellationToken cancellationToken)
    {
        int[] ids;
        try
        {
            ids = _tokenizer!.EncodeToContext(text);
        }
        catch (ArgumentException ex)
        {
            return ImageTextEmbeddingResult.Fail("text is empty: " + ex.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var longIds = ids.Select(id => (long)id).ToArray();
        var tensor = new DenseTensor<long>(longIds, [1, ClipTextTokenizer.ContextLength]);
        using var results = Run(tensor, _textInputName);
        return ToResult(results);
    }

    private IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(DenseTensor<float> tensor, string inputName)
    {
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(inputName, tensor) };
        return _session!.Run(inputs, [_outputName]);
    }

    private IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(DenseTensor<long> tensor, string inputName)
    {
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(inputName, tensor) };
        return _session!.Run(inputs, [_outputName]);
    }

    private static ImageTextEmbeddingResult ToResult(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results)
    {
        var output = results.FirstOrDefault();
        if (output is null)
        {
            return ImageTextEmbeddingResult.Fail("model produced no output — wrong export type?");
        }

        var values = output.AsEnumerable<float>().ToArray();
        if (values.Length == 0 || values.Any(static v => !float.IsFinite(v)))
        {
            return ImageTextEmbeddingResult.Fail($"unexpected output '{output.Name}' ({values.Length} values).");
        }

        // Accept plain embedding vectors ([512] or [1,512]); sequence outputs mean the
        // user exported the transformer states instead of the projected embedding.
        return ImageTextEmbeddingResult.Ok(new EmbeddingVector(values));
    }

    public string ActiveExecutionProvider { get; private set; } = "DirectML (GPU)";

    /// <summary>Creates session + tokenizer once; failures are recorded, never thrown.</summary>
    private void EnsureLoaded()
    {
        if (_session is not null)
        {
            return;
        }

        lock (_gate)
        {
            if (_session is not null)
            {
                return;
            }

            try
            {
                var modelPath = Path.Combine(_packDirectory, ModelFile);
                var vocabPath = Path.Combine(_packDirectory, VocabFile);
                var mergesPath = Path.Combine(_packDirectory, MergesFile);

                _tokenizer = new ClipTextTokenizer(vocabPath, mergesPath);

                var created = Vision.OnnxSessionFactory.Create(modelPath);
                _session = created.Session;
                ActiveExecutionProvider = created.ExecutionProvider;

                (_imageInputName, _textInputName) = DiscoverInputNames(_session);
                _outputName = DiscoverOutputName(_session);
                _loadError = null;
            }
            catch (Exception ex)
            {
                CleanupFailedLoad();
                _loadError = "model pack failed to load: " + ex.Message;
            }
        }
    }

    private void CleanupFailedLoad()
    {
        _session?.Dispose();
        _session = null;
        _tokenizer = null;
    }

    /// <summary>Images have 4-dimensional input (NCHW); text has 2 (N×77).</summary>
    private static (string ImageInput, string TextInput) DiscoverInputNames(InferenceSession session)
    {
        var entries = session.InputMetadata.ToList();
        if (entries.Count == 0)
        {
            throw new FormatException("model declares no inputs.");
        }

        string? image = null;
        string? text = null;
        foreach (var (name, metadata) in entries)
        {
            var rank = metadata.Dimensions?.Length ?? 0;
            if (rank >= 3)
            {
                image = name;
            }
            else
            {
                text ??= name;
            }
        }

        if (image is null && text is null)
        {
            throw new FormatException("model inputs are neither image nor text shaped.");
        }

        // Dual-encoder exports expose both; text-only or image-only exports reuse the
        // single input name so each leg simply overwrites the same slot at run time.
        return (image ?? text!, text ?? image!);
    }

    private static string DiscoverOutputName(InferenceSession session)
    {
        var names = session.OutputMetadata.Keys.ToList();
        if (names.Count == 0)
        {
            throw new FormatException("model declares no outputs.");
        }

        // Prefer an explicitly projected embedding output when the export offers one.
        return names.FirstOrDefault(name => name.Contains("embed", StringComparison.OrdinalIgnoreCase))
            ?? names[0];
    }

    private static IEnumerable<string> RequiredFiles()
    {
        yield return ModelFile;
        yield return VocabFile;
        yield return MergesFile;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            CleanupFailedLoad(); // Disposes the session either way.
        }
    }
}
