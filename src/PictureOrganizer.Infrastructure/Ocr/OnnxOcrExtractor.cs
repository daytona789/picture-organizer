using System.Diagnostics;
using System.IO;
using ImageMagick;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Ocr;

namespace PictureOrganizer.Infrastructure.Ocr;

/// <summary>
/// Offline ONNX-backed OCR extractor (ADR 0023):
/// Uses DBNet text detection and SVTR/CRNN text recognition with pure C# CTC decoding.
/// Expects models laid out in <c>{ModelsDirectory}/ocr-ppocr-onnx/</c> containing
/// <c>det.onnx</c>, <c>rec.onnx</c>, and <c>keys.txt</c>, installed manually by the user.
/// Sessions load lazily on first use; missing or broken packs degrade to per-call
/// error results without throwing exceptions or making network calls.
/// </summary>
public sealed class OnnxOcrExtractor : IOcrExtractor, IDisposable
{
    /// <summary>Documented model pack folder name under the application models directory.</summary>
    public const string PackFolderName = "ocr-ppocr-onnx";

    private const string DetectorFile = "det.onnx";
    private const string RecognizerFile = "rec.onnx";
    private const string VocabularyFile = "keys.txt";

    /// <summary>Maximum detection edge in pixels (multiple of 32).</summary>
    internal static int MaxDetectEdge = 960;

    /// <summary>DBNet binary probability threshold.</summary>
    internal static float DetectionThreshold = 0.3f;

    /// <summary>Minimum confidence threshold for recognized text lines.</summary>
    internal static float RecognitionThreshold = 0.4f;

    private const int RecHeight = 48;
    private const int MaxRecWidth = 320;

    // ImageNet normalization constants for detector
    private static readonly float[] DetMean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] DetStd = [0.229f, 0.224f, 0.225f];

    private readonly string _packDirectory;
    private readonly object _gate = new();

    private InferenceSession? _detectorSession;
    private InferenceSession? _recognizerSession;
    private IReadOnlyList<string>? _vocabulary;
    private string? _loadError;
    private bool _disposed;

    public OnnxOcrExtractor(string modelsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelsDirectory);
        _packDirectory = Path.Combine(modelsDirectory, PackFolderName);
    }

    public OcrModelInfo Describe()
    {
        if (!Directory.Exists(_packDirectory))
        {
            return OcrModelInfo.Missing(
                _packDirectory,
                "model pack folder not found — see docs/decisions/0023-ocr-technical-spike.md for setup.");
        }

        var missing = new[] { DetectorFile, RecognizerFile, VocabularyFile }
            .Where(file => !File.Exists(Path.Combine(_packDirectory, file)))
            .ToList();
        if (missing.Count > 0)
        {
            return OcrModelInfo.Missing(_packDirectory, "missing: " + string.Join(", ", missing));
        }

        return _loadError is not null && (_detectorSession is null || _recognizerSession is null)
            ? new OcrModelInfo(false, _packDirectory, null, _loadError)
            : new OcrModelInfo(true, _packDirectory, "PP-OCR detection & recognition (ONNX)", null);
    }

    public Task<OcrResult> ExtractTextAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return Task.Run(() => ExtractCore(imagePath, cancellationToken), cancellationToken);
    }

    private OcrResult ExtractCore(string imagePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(imagePath))
        {
            return OcrResult.Fail($"File not found: '{imagePath}'.");
        }

        var ensureError = EnsureSessionsLoaded();
        if (ensureError is not null)
        {
            return OcrResult.Fail(ensureError);
        }

        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var image = new MagickImage();
            image.Read(imagePath);
            image.AutoOrient();
            image.ColorSpace = ColorSpace.sRGB;

            var origW = (int)image.Width;
            var origH = (int)image.Height;

            cancellationToken.ThrowIfCancellationRequested();

            // 1. Detect text regions
            var boxes = DetectBoxes(image, cancellationToken);
            if (boxes.Count == 0)
            {
                return OcrResult.Ok([], stopwatch.ElapsedMilliseconds);
            }

            // 2. Recognize text in each region
            var lines = new List<OcrLine>();
            foreach (var box in boxes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using var crop = image.Clone();
                crop.Crop(new MagickGeometry(box.X, box.Y, (uint)box.Width, (uint)box.Height));
                crop.Page = new MagickGeometry(0, 0, (uint)box.Width, (uint)box.Height);

                var (text, confidence) = RecognizeText(crop, cancellationToken);
                if (!string.IsNullOrWhiteSpace(text) && confidence >= RecognitionThreshold)
                {
                    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(w => new OcrWord(w, confidence, box))
                        .ToList();

                    lines.Add(new OcrLine(text, confidence, words, box));
                }
            }

            // Sort lines top-to-bottom, left-to-right
            var sortedLines = lines
                .OrderBy(l => l.Box.Y)
                .ThenBy(l => l.Box.X)
                .ToList();

            return OcrResult.Ok(sortedLines, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OcrResult.Fail($"OCR extraction failed: {ex.Message}");
        }
    }

    internal IReadOnlyList<OcrBox> DetectBoxes(IMagickImage<byte> image, CancellationToken cancellationToken)
    {
        var origW = (int)image.Width;
        var origH = (int)image.Height;

        // DBNet requires dimensions to be multiples of 32
        var (targetW, targetH) = ComputeDetectionDimensions(origW, origH, MaxDetectEdge);

        using var resized = image.Clone();
        resized.Resize(new MagickGeometry((uint)targetW, (uint)targetH) { IgnoreAspectRatio = true });

        var inputTensor = BuildDetectionTensor(resized, targetW, targetH);
        cancellationToken.ThrowIfCancellationRequested();

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor(_detectorSession!.InputNames[0], inputTensor)
        };

        using var outputs = _detectorSession.Run(inputs);
        var outputTensor = outputs[0].AsTensor<float>();

        // Find connected components in probability map
        var boxes = ExtractBoxesFromProbabilityMap(outputTensor, targetW, targetH, origW, origH);
        return boxes;
    }

    internal (string Text, float Confidence) RecognizeText(IMagickImage<byte> crop, CancellationToken cancellationToken)
    {
        var cropW = (int)crop.Width;
        var cropH = (int)crop.Height;
        if (cropW <= 0 || cropH <= 0)
        {
            return (string.Empty, 0f);
        }

        // Scale height to RecHeight (48), calculate aspect-ratio width
        var targetW = (int)Math.Round((float)cropW * RecHeight / cropH);
        targetW = Math.Clamp(targetW, 8, MaxRecWidth);

        using var resizedCrop = crop.Clone();
        resizedCrop.Resize(new MagickGeometry((uint)targetW, (uint)RecHeight) { IgnoreAspectRatio = true });

        var inputTensor = BuildRecognitionTensor(resizedCrop, targetW, RecHeight);
        cancellationToken.ThrowIfCancellationRequested();

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor(_recognizerSession!.InputNames[0], inputTensor)
        };

        using var outputs = _recognizerSession.Run(inputs);
        var outputTensor = outputs[0].AsTensor<float>();

        // Output shape: [1, timeSteps, vocabSize] or [timeSteps, vocabSize]
        var dims = outputTensor.Dimensions;
        int timeSteps;
        int vocabSize;

        if (dims.Length == 3)
        {
            timeSteps = dims[1];
            vocabSize = dims[2];
        }
        else if (dims.Length == 2)
        {
            timeSteps = dims[0];
            vocabSize = dims[1];
        }
        else
        {
            return (string.Empty, 0f);
        }

        var probabilities = outputTensor.ToArray();
        return CtcDecoder.Decode(probabilities, timeSteps, vocabSize, _vocabulary!);
    }

    internal static (int Width, int Height) ComputeDetectionDimensions(int origW, int origH, int maxEdge)
    {
        var scale = Math.Min(1.0f, (float)maxEdge / Math.Max(origW, origH));
        var targetW = (int)Math.Round(origW * scale / 32.0f) * 32;
        var targetH = (int)Math.Round(origH * scale / 32.0f) * 32;
        return (Math.Max(32, targetW), Math.Max(32, targetH));
    }

    private static DenseTensor<float> BuildDetectionTensor(IMagickImage<byte> image, int width, int height)
    {
        var tensor = new DenseTensor<float>(new[] { 1, 3, height, width });
        using var pixels = image.GetPixels();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = pixels[x, y];
                if (pixel is null)
                {
                    continue;
                }

                var channels = pixel.ToColor();
                if (channels is null)
                {
                    continue;
                }

                var r = (channels.R / 255.0f - DetMean[0]) / DetStd[0];
                var g = (channels.G / 255.0f - DetMean[1]) / DetStd[1];
                var b = (channels.B / 255.0f - DetMean[2]) / DetStd[2];

                tensor[0, 0, y, x] = r;
                tensor[0, 1, y, x] = g;
                tensor[0, 2, y, x] = b;
            }
        }

        return tensor;
    }

    private static DenseTensor<float> BuildRecognitionTensor(IMagickImage<byte> image, int width, int height)
    {
        var tensor = new DenseTensor<float>(new[] { 1, 3, height, width });
        using var pixels = image.GetPixels();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = pixels[x, y];
                if (pixel is null)
                {
                    continue;
                }

                var channels = pixel.ToColor();
                if (channels is null)
                {
                    continue;
                }

                var r = (channels.R / 255.0f - 0.5f) / 0.5f;
                var g = (channels.G / 255.0f - 0.5f) / 0.5f;
                var b = (channels.B / 255.0f - 0.5f) / 0.5f;

                tensor[0, 0, y, x] = r;
                tensor[0, 1, y, x] = g;
                tensor[0, 2, y, x] = b;
            }
        }

        return tensor;
    }

    internal static IReadOnlyList<OcrBox> ExtractBoxesFromProbabilityMap(
        Tensor<float> map,
        int mapW,
        int mapH,
        int origW,
        int origH)
    {
        var visited = new bool[mapH, mapW];
        var boxes = new List<OcrBox>();

        var scaleX = (float)origW / mapW;
        var scaleY = (float)origH / mapH;

        for (var y = 0; y < mapH; y++)
        {
            for (var x = 0; x < mapW; x++)
            {
                var prob = map.Dimensions.Length == 4 ? map[0, 0, y, x] : (map.Dimensions.Length == 3 ? map[0, y, x] : map[y, x]);
                if (prob < DetectionThreshold || visited[y, x])
                {
                    continue;
                }

                // BFS flood-fill connected component
                var minX = x;
                var maxX = x;
                var minY = y;
                var maxY = y;
                var pointCount = 0;

                var queue = new Queue<(int X, int Y)>();
                queue.Enqueue((x, y));
                visited[y, x] = true;

                while (queue.Count > 0)
                {
                    var (currX, currY) = queue.Dequeue();
                    pointCount++;

                    if (currX < minX)
                    {
                        minX = currX;
                    }

                    if (currX > maxX)
                    {
                        maxX = currX;
                    }

                    if (currY < minY)
                    {
                        minY = currY;
                    }

                    if (currY > maxY)
                    {
                        maxY = currY;
                    }

                    // 4-neighborhood
                    int[] dx = [0, 0, -1, 1];
                    int[] dy = [-1, 1, 0, 0];

                    for (var i = 0; i < 4; i++)
                    {
                        var nx = currX + dx[i];
                        var ny = currY + dy[i];

                        if (nx >= 0 && nx < mapW && ny >= 0 && ny < mapH && !visited[ny, nx])
                        {
                            var nProb = map.Dimensions.Length == 4 ? map[0, 0, ny, nx] : (map.Dimensions.Length == 3 ? map[0, ny, nx] : map[ny, nx]);
                            if (nProb >= DetectionThreshold)
                            {
                                visited[ny, nx] = true;
                                queue.Enqueue((nx, ny));
                            }
                        }
                    }
                }

                var compW = maxX - minX + 1;
                var compH = maxY - minY + 1;

                if (compW >= 3 && compH >= 3 && pointCount >= 8)
                {
                    // Expand box by 1.2x to cover full characters
                    var padX = (int)Math.Round(compW * 0.1f);
                    var padY = (int)Math.Round(compH * 0.1f);

                    var boxX = Math.Max(0, (int)Math.Round((minX - padX) * scaleX));
                    var boxY = Math.Max(0, (int)Math.Round((minY - padY) * scaleY));
                    var boxW = Math.Min(origW - boxX, (int)Math.Round((compW + 2 * padX) * scaleX));
                    var boxH = Math.Min(origH - boxY, (int)Math.Round((compH + 2 * padY) * scaleY));

                    if (boxW > 5 && boxH > 5)
                    {
                        boxes.Add(new OcrBox(boxX, boxY, boxW, boxH));
                    }
                }
            }
        }

        return boxes;
    }

    public string ActiveExecutionProvider { get; private set; } = "DirectML (GPU)";

    private string? EnsureSessionsLoaded()
    {
        if (_detectorSession is not null && _recognizerSession is not null && _vocabulary is not null)
        {
            return null;
        }

        lock (_gate)
        {
            if (_detectorSession is not null && _recognizerSession is not null && _vocabulary is not null)
            {
                return null;
            }

            if (!Directory.Exists(_packDirectory))
            {
                return $"OCR model pack not found at '{_packDirectory}'.";
            }

            var detPath = Path.Combine(_packDirectory, DetectorFile);
            var recPath = Path.Combine(_packDirectory, RecognizerFile);
            var keysPath = Path.Combine(_packDirectory, VocabularyFile);

            if (!File.Exists(detPath) || !File.Exists(recPath) || !File.Exists(keysPath))
            {
                return $"OCR model pack incomplete in '{_packDirectory}'.";
            }

            try
            {
                var detCreated = Vision.OnnxSessionFactory.Create(detPath);
                var recCreated = Vision.OnnxSessionFactory.Create(recPath);
                _detectorSession = detCreated.Session;
                _recognizerSession = recCreated.Session;
                ActiveExecutionProvider = detCreated.IsDirectMl && recCreated.IsDirectMl
                    ? "DirectML (GPU)"
                    : "CPU";

                var lines = File.ReadAllLines(keysPath);
                _vocabulary = lines;
                _loadError = null;
                return null;
            }
            catch (Exception ex)
            {
                _loadError = ex.Message;
                _detectorSession?.Dispose();
                _recognizerSession?.Dispose();
                _detectorSession = null;
                _recognizerSession = null;
                _vocabulary = null;
                return $"Failed to load OCR models: {ex.Message}";
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            _detectorSession?.Dispose();
            _recognizerSession?.Dispose();
            _detectorSession = null;
            _recognizerSession = null;
            _disposed = true;
        }
    }
}
