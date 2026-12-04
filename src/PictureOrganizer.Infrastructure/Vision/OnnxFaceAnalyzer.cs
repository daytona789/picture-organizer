using System.IO;
using ImageMagick;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PictureOrganizer.Core.Abstractions;

namespace PictureOrganizer.Infrastructure.Vision;

/// <summary>
/// ONNX-backed face pipeline (ADR 0020): OpenCV Zoo YuNet for detection and SFace for
/// embeddings — both Apache-2.0 (see docs/licensing.md). Expects a model pack laid out
/// as <c>{ModelsDirectory}/face-yunet-sface-onnx/</c> containing <c>yunet.onnx</c> and
/// <c>sface.onnx</c>, installed manually by the user; never downloaded or bundled.
/// Sessions load lazily on first use; missing or broken packs degrade to per-call
/// error results — never exceptions, never crashes, never network access.
///
/// Pipeline: decode original read-only → downscale copy capped to
/// <see cref="MaxDetectEdge"/> → YuNet anchor decode + NMS → 5-point similarity warp
/// of the FULL-RESOLUTION image into the canonical 112×112 ArcFace layout → SFace →
/// L2-normalized 128-d embedding per face.
/// </summary>
public sealed class OnnxFaceAnalyzer : IFaceAnalyzer, IDisposable
{
    /// <summary>Documented model-pack folder name under the application models directory.</summary>
    public const string PackFolderName = "face-yunet-sface-onnx";

    private const int StrideCount = 3;
    private const int AnchorsPerCell = 2;

    private const string DetectorFile = "yunet.onnx";
    private const string EmbedderFile = "sface.onnx";

    /// <summary>SFace output dimension.</summary>
    internal const int EmbeddingDim = 128;

    private const int AlignedSide = 112;

    /// <summary>Detection runs on a downscaled copy; long-edge cap keeps cost bounded.</summary>
    internal static int MaxDetectEdge = 640;

    /// <summary>YuNet confidence threshold before NMS.</summary>
    internal static float DetectionThreshold = 0.6f;

    /// <summary>NMS IoU threshold.</summary>
    internal static float NmsIouThreshold = 0.3f;

    // Canonical ArcFace 112×112 five-point template (eyes, nose tip, mouth corners).
    private static readonly float[][] TargetPoints =
    [
        [38.2946f, 51.6963f],
        [73.5318f, 51.5014f],
        [56.0252f, 71.7366f],
        [41.5493f, 92.3655f],
        [70.7299f, 92.2041f],
    ];

    private readonly string _packDirectory;
    private readonly object _gate = new();

    private InferenceSession? _detectorSession;
    private InferenceSession? _embedderSession;
    private string? _loadError;
    private bool _disposed;

    public OnnxFaceAnalyzer(string modelsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelsDirectory);
        _packDirectory = Path.Combine(modelsDirectory, PackFolderName);
    }

    public FaceModelInfo Describe()
    {
        if (!Directory.Exists(_packDirectory))
        {
            return FaceModelInfo.Missing(
                _packDirectory,
                "model pack folder not found — see docs/decisions/0020-face-grouping.md for setup.");
        }

        var missing = new[] { DetectorFile, EmbedderFile }
            .Where(file => !File.Exists(Path.Combine(_packDirectory, file)))
            .ToList();
        if (missing.Count > 0)
        {
            return FaceModelInfo.Missing(_packDirectory, "missing: " + string.Join(", ", missing));
        }

        return _loadError is not null && (_detectorSession is null || _embedderSession is null)
            ? new FaceModelInfo(false, _packDirectory, null, _loadError)
            : new FaceModelInfo(true, _packDirectory, "YuNet detection · SFace 128-d embeddings", null);
    }

    public Task<FaceAnalysisResult> AnalyzeAsync(
        string imagePath,
        CancellationToken cancellationToken = default) =>
        RunAsync(token => AnalyzeCore(imagePath, token), cancellationToken);

    private async Task<FaceAnalysisResult> RunAsync(
        Func<CancellationToken, FaceAnalysisResult> body,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
        {
            return FaceAnalysisResult.Canceled();
        }

        try
        {
            return await Task.Run(() =>
            {
                EnsureLoaded();
                if (_detectorSession is null || _embedderSession is null)
                {
                    var reason = Describe().UnavailableReason ?? "model pack could not be loaded.";
                    return FaceAnalysisResult.Fail(reason);
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    return FaceAnalysisResult.Canceled();
                }

                try
                {
                    return body(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return FaceAnalysisResult.Canceled();
                }
            }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return FaceAnalysisResult.Canceled();
        }
        catch (Exception ex)
        {
            return FaceAnalysisResult.Fail(FlattenMessage(ex));
        }
    }

    private FaceAnalysisResult AnalyzeCore(string imagePath, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return FaceAnalysisResult.Canceled();
        }

        if (!File.Exists(imagePath))
        {
            return FaceAnalysisResult.Fail($"file not found: {imagePath}");
        }

        var started = System.Diagnostics.Stopwatch.StartNew();

        // Decode once; AutoOrient normalizes EXIF rotation. Strip removes all metadata.
        using var image = new MagickImage();
        image.Read(imagePath);
        image.AutoOrient();
        image.Strip(); // EXIF/GPS/XMP never leave the machine.

        var fullWidth = (int)image.Width;
        var fullHeight = (int)image.Height;

        // Detection works on a bounded copy.
        var scale = Math.Min(1.0, MaxDetectEdge / (double)Math.Max(fullWidth, fullHeight));
        var dw = Math.Max(32, (int)(fullWidth * scale));
        var dh = Math.Max(32, (int)(fullHeight * scale));
        using var small = new MagickImage(image);
        small.Resize(new MagickGeometry((uint)dw, (uint)dh));
        var actualWidth = (int)small.Width;
        var actualHeight = (int)small.Height;
        var smallPixels = GetRgb(small);

        if (cancellationToken.IsCancellationRequested)
        {
            return FaceAnalysisResult.Canceled();
        }

        var detections = Detect(smallPixels, actualWidth, actualHeight);
        if (detections.Count == 0)
        {
            started.Stop();
            return FaceAnalysisResult.Ok([], started.Elapsed.TotalMilliseconds);
        }

        // Only decode full-resolution pixels when at least one face was detected.
        var fullPixels = GetRgb(image);

        var scaleX = (double)actualWidth / fullWidth;
        var scaleY = (double)actualHeight / fullHeight;

        var faces = new List<DetectedFace>(detections.Count);
        foreach (var detection in detections)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return FaceAnalysisResult.Canceled();
            }

            // Landmarks were found on the small copy: lift them back to full resolution.
            var sourcePoints = new float[10];
            for (var i = 0; i < 5; i++)
            {
                sourcePoints[i * 2] = (float)(detection.Landmarks[i * 2] / scaleX);
                sourcePoints[(i * 2) + 1] = (float)(detection.Landmarks[(i * 2) + 1] / scaleY);
            }

            float[] aligned;
            try
            {
                aligned = AlignFace(fullPixels, fullWidth, fullHeight, sourcePoints);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            var embedding = Embed(aligned);
            var x = Math.Clamp((int)(detection.X / scaleX), 0, Math.Max(0, fullWidth - 1));
            var y = Math.Clamp((int)(detection.Y / scaleY), 0, Math.Max(0, fullHeight - 1));
            var w = Math.Clamp((int)(detection.Width / scaleX), 1, fullWidth - x);
            var h = Math.Clamp((int)(detection.Height / scaleY), 1, fullHeight - y);

            faces.Add(new DetectedFace(
                x,
                y,
                w,
                h,
                detection.Score,
                embedding));
        }

        started.Stop();
        return FaceAnalysisResult.Ok(faces, started.Elapsed.TotalMilliseconds);
    }

    private static float[] GetRgb(MagickImage image)
    {
        var pixels = image.GetPixels();
        var raw = pixels.ToArray() ?? [];
        var channels = Math.Max(1, checked((int)pixels.Channels));
        var width = (int)image.Width;
        var height = (int)image.Height;
        var rgb = new float[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var source = ((y * width) + x) * channels;
                var target = ((y * width) + x) * 3;
                if (source < raw.Length && target + 2 < rgb.Length)
                {
                    rgb[target] = raw[source];
                    rgb[target + 1] = (channels > 1 && source + 1 < raw.Length) ? raw[source + 1] : raw[source];
                    rgb[target + 2] = (channels > 2 && source + 2 < raw.Length) ? raw[source + 2] : raw[source];
                }
            }
        }

        return rgb;
    }

    // ---------------------------------------------------------------- detection

    internal readonly record struct RawDetection(
        float X, float Y, float Width, float Height, float Score, float[] Landmarks);

    internal List<RawDetection> Detect(float[] smallRgb, int width, int height)
    {
        var session = _detectorSession!;

        // Pad to multiples of 32 (YuNet strides).
        var pw = (width + 31) / 32 * 32;
        var ph = (height + 31) / 32 * 32;

        var blob = new DenseTensor<float>([1, 3, ph, pw]);
        const float meanB = 104f, meanG = 117f, meanR = 123f;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var src = ((y * width) + x) * 3;
                if (src + 2 < smallRgb.Length)
                {
                    blob[0, 0, y, x] = smallRgb[src + 2] - meanB; // B
                    blob[0, 1, y, x] = smallRgb[src + 1] - meanG; // G
                    blob[0, 2, y, x] = smallRgb[src] - meanR;     // R
                }
            }
        }

        var inputName = session.InputMetadata.Keys.First();
        using var results = Run(session, blob, inputName, [.. session.OutputMetadata.Keys]);

        var candidates = new List<(RawDetection Detection, float Score)>();
        var resultMap = results.ToDictionary(r => r.Name, r => r.AsTensor<float>());

        // Case A: Modern multi-head YuNet (cls_8, cls_16, cls_32, obj_*, bbox_*, kps_*)
        if (resultMap.ContainsKey("cls_8") && resultMap.ContainsKey("bbox_8") && resultMap.ContainsKey("kps_8"))
        {
            foreach (var stride in new[] { 8, 16, 32 })
            {
                var clsKey = $"cls_{stride}";
                var objKey = $"obj_{stride}";
                var bboxKey = $"bbox_{stride}";
                var kpsKey = $"kps_{stride}";

                if (!resultMap.TryGetValue(clsKey, out var clsTensor) ||
                    !resultMap.TryGetValue(bboxKey, out var bboxTensor) ||
                    !resultMap.TryGetValue(kpsKey, out var kpsTensor))
                {
                    continue;
                }

                resultMap.TryGetValue(objKey, out var objTensor);

                var cols = pw / stride;
                var rows = ph / stride;

                var clsArr = clsTensor.ToArray();
                var objArr = objTensor?.ToArray();
                var bboxArr = bboxTensor.ToArray();
                var kpsArr = kpsTensor.ToArray();

                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < cols; c++)
                    {
                        var idx = (r * cols) + c;
                        if (idx >= clsArr.Length || (idx * 4) + 3 >= bboxArr.Length || (idx * 10) + 9 >= kpsArr.Length)
                        {
                            continue;
                        }

                        var clsScore = Math.Clamp(clsArr[idx], 0f, 1f);
                        var score = clsScore;
                        if (objArr is not null && idx < objArr.Length)
                        {
                            var objScore = Math.Clamp(objArr[idx], 0f, 1f);
                            score = MathF.Sqrt(clsScore * objScore);
                        }

                        if (score < DetectionThreshold)
                        {
                            continue;
                        }

                        // Bounding box regression (OpenCV face_detect.cpp reference)
                        var cx = (c + bboxArr[(idx * 4) + 0]) * stride;
                        var cy = (r + bboxArr[(idx * 4) + 1]) * stride;
                        var w = MathF.Exp(bboxArr[(idx * 4) + 2]) * stride;
                        var h = MathF.Exp(bboxArr[(idx * 4) + 3]) * stride;

                        var x1 = cx - (w / 2f);
                        var y1 = cy - (h / 2f);

                        // 5 facial landmarks: right eye, left eye, nose tip, right mouth corner, left mouth corner
                        var lm = new float[10];
                        for (var n = 0; n < 5; n++)
                        {
                            lm[n * 2] = (kpsArr[(idx * 10) + (2 * n)] + c) * stride;
                            lm[(n * 2) + 1] = (kpsArr[(idx * 10) + (2 * n) + 1] + r) * stride;
                        }

                        candidates.Add((new RawDetection(x1, y1, w, h, score, lm), score));
                    }
                }
            }
        }
        else
        {
            // Case B: Legacy concatenated outputs (e.g. loc [1, N, 14], conf [1, N, 1], etc.)
            float[] scores = [], boxes = [], landmarkData = [];
            foreach (var result in results)
            {
                var tensor = result.AsTensor<float>();
                var lastDim = tensor.Dimensions[tensor.Dimensions.Length - 1];
                switch (lastDim)
                {
                    case 1:
                        scores = tensor.ToArray();
                        break;
                    case 14:
                        boxes = tensor.ToArray();
                        break;
                    case 10:
                        landmarkData = tensor.ToArray();
                        break;
                }
            }

            if (scores.Length == 0 || boxes.Length == 0)
            {
                throw new InvalidOperationException($"Unexpected YuNet output shapes: {string.Join(", ", results.Select(r => $"{r.Name}: [{string.Join("x", r.AsTensor<float>().Dimensions.ToArray())}]"))}");
            }

            var priors = BuildPriors(pw, ph, AnchorsPerCell);
            var count = Math.Min(scores.Length, priors.Count);

            for (var i = 0; i < count; i++)
            {
                var score = Sigmoid(scores[i]);
                if (score < DetectionThreshold)
                {
                    continue;
                }

                if ((i * 14) + 3 >= boxes.Length)
                {
                    break;
                }

                var prior = priors[i];
                var cx = prior.X + (boxes[(i * 14) + 0] * prior.Stride);
                var cy = prior.Y + (boxes[(i * 14) + 1] * prior.Stride);
                var w = boxes[(i * 14) + 2] * prior.Stride;
                var h = boxes[(i * 14) + 3] * prior.Stride;

                var lm = new float[10];
                for (var p = 0; p < 5; p++)
                {
                    if (landmarkData.Length >= (i * 10) + (p * 2) + 2)
                    {
                        lm[p * 2] = prior.X + (landmarkData[(i * 10) + (p * 2)] * prior.Stride);
                        lm[(p * 2) + 1] = prior.Y + (landmarkData[(i * 10) + (p * 2) + 1] * prior.Stride);
                    }
                    else if (boxes.Length >= (i * 14) + 4 + (p * 2) + 2)
                    {
                        lm[p * 2] = prior.X + (boxes[(i * 14) + 4 + (p * 2)] * prior.Stride);
                        lm[(p * 2) + 1] = prior.Y + (boxes[(i * 14) + 4 + (p * 2) + 1] * prior.Stride);
                    }
                }

                candidates.Add((new RawDetection(cx - (w / 2), cy - (h / 2), w, h, score, lm), score));
            }
        }

        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<RawDetection>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (kept.All(k => IoU(k, candidate.Detection) <= NmsIouThreshold))
            {
                kept.Add(candidate.Detection);
            }
        }

        return kept;
    }

    private readonly record struct Prior(float X, float Y, float Stride);

    private static List<Prior> BuildPriors(int pw, int ph, int anchorsPerCell = AnchorsPerCell)
    {
        var priors = new List<Prior>();
        for (var strideIndex = 0; strideIndex < StrideCount; strideIndex++)
        {
            var stride = 8 << strideIndex;
            var cellsX = pw / stride;
            var cellsY = ph / stride;
            for (var y = 0; y < cellsY; y++)
            {
                for (var x = 0; x < cellsX; x++)
                {
                    var cx = (x + 0.5f) * stride;
                    var cy = (y + 0.5f) * stride;
                    for (var anchor = 0; anchor < anchorsPerCell; anchor++)
                    {
                        priors.Add(new Prior(cx, cy, stride));
                    }
                }
            }
        }

        return priors;
    }

    private static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(
        InferenceSession session,
        DenseTensor<float> tensor,
        string inputName,
        string[] outputNames)
    {
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(inputName, tensor) };
        return session.Run(inputs, outputNames);
    }

    private static float Sigmoid(float value) => 1f / (1f + MathF.Exp(-value));

    internal static float IoU(RawDetection a, RawDetection b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        var y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        var inter = Math.Max(0f, x2 - x1) * Math.Max(0f, y2 - y1);
        var union = (a.Width * a.Height) + (b.Width * b.Height) - inter;
        return union <= 0 ? 0 : inter / union;
    }

    // --------------------------------------------------------------- alignment

    /// <summary>
    /// Warps the full-resolution image so the five landmarks land on the canonical
    /// ArcFace template. Least-squares similarity transform; every destination pixel is
    /// inverse-mapped with bilinear sampling — deterministic and dependency-free.
    /// </summary>
    internal static float[] AlignFace(float[] rgb, int width, int height, float[] sourcePoints)
    {
        double sx = 0, sy = 0, dx = 0, dy = 0;
        for (var i = 0; i < 5; i++)
        {
            sx += sourcePoints[i * 2];
            sy += sourcePoints[(i * 2) + 1];
            dx += TargetPoints[i][0];
            dy += TargetPoints[i][1];
        }

        sx /= 5; sy /= 5; dx /= 5; dy /= 5;

        double numeratorA = 0, numeratorB = 0, denominator = 0;
        for (var i = 0; i < 5; i++)
        {
            var px = sourcePoints[i * 2] - sx;
            var py = sourcePoints[(i * 2) + 1] - sy;
            var qx = TargetPoints[i][0] - dx;
            var qy = TargetPoints[i][1] - dy;
            numeratorA += (px * qx) + (py * qy);
            numeratorB += (px * qy) - (py * qx);
            denominator += (px * px) + (py * py);
        }

        if (denominator <= 0)
        {
            throw new InvalidOperationException("Degenerate landmarks: cannot align face.");
        }

        var a = numeratorA / denominator;
        var b = numeratorB / denominator;
        var determinant = (a * a) + (b * b);
        if (determinant < 1e-12)
        {
            throw new InvalidOperationException("Degenerate transform: cannot align face.");
        }

        // Forward mapping: dst = M·src, M = [[a, -b, tx], [b, a, ty]].
        var tx = dx - ((a * sx) - (b * sy));
        var ty = dy - ((b * sx) + (a * sy));

        // Inverse of [[a,-b],[b,a]] is (1/det)·[[a,b],[-b,a]].
        var ia = a / determinant;
        var ib = b / determinant;

        var output = new float[AlignedSide * AlignedSide * 3];
        for (var row = 0; row < AlignedSide; row++)
        {
            for (var column = 0; column < AlignedSide; column++)
            {
                var ux = column - tx;
                var uy = row - ty;
                var sampleX = (float)((ia * ux) + (ib * uy));
                var sampleY = (float)(((-ib) * ux) + (ia * uy));
                SampleBilinear(rgb, width, height, sampleX, sampleY, output, ((row * AlignedSide) + column) * 3);
            }
        }

        return output;
    }

    private static void SampleBilinear(
        float[] rgb, int width, int height, float x, float y, float[] output, int outOffset)
    {
        if (x < 0 || y < 0 || x >= width - 1 || y >= height - 1)
        {
            if (outOffset + 2 < output.Length)
            {
                output[outOffset] = output[outOffset + 1] = output[outOffset + 2] = 0;
            }
            return;
        }

        var x0 = (int)x;
        var y0 = (int)y;
        var fx = x - x0;
        var fy = y - y0;

        var idx00 = ((y0 * width) + x0) * 3;
        var idx10 = idx00 + 3;
        var idx01 = idx00 + (width * 3);
        var idx11 = idx01 + 3;

        if (idx11 + 2 >= rgb.Length || outOffset + 2 >= output.Length)
        {
            return;
        }

        for (var c = 0; c < 3; c++)
        {
            var top = rgb[idx00 + c] + ((rgb[idx10 + c] - rgb[idx00 + c]) * fx);
            var bottom = rgb[idx01 + c] + ((rgb[idx11 + c] - rgb[idx01 + c]) * fy);
            output[outOffset + c] = top + ((bottom - top) * fy);
        }
    }

    // --------------------------------------------------------------- embedding

    private float[] Embed(float[] alignedRgb)
    {
        var session = _embedderSession!;
        var blob = new DenseTensor<float>([1, 3, AlignedSide, AlignedSide]);
        const float scale = 1f / 127.5f;
        for (var pixelIndex = 0; pixelIndex < AlignedSide * AlignedSide; pixelIndex++)
        {
            var y = pixelIndex / AlignedSide;
            var x = pixelIndex % AlignedSide;
            var src = pixelIndex * 3;
            if (src + 2 < alignedRgb.Length)
            {
                blob[0, 0, y, x] = (alignedRgb[src] * scale) - 1f;     // R first (SFace reference preprocessing).
                blob[0, 1, y, x] = (alignedRgb[src + 1] * scale) - 1f;
                blob[0, 2, y, x] = (alignedRgb[src + 2] * scale) - 1f;
            }
        }

        var inputName = session.InputMetadata.Keys.First();
        using var results = Run(session, blob, inputName, [.. session.OutputMetadata.Keys]);
        var output = results[0].AsTensor<float>().ToArray();

        var embedding = new float[EmbeddingDim];
        var length = Math.Min(EmbeddingDim, output.Length);
        Array.Copy(output, embedding, length);
        L2Normalize(embedding);
        return embedding;
    }

    internal static void L2Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector)
        {
            sum += (double)value * value;
        }

        var norm = Math.Sqrt(sum);
        if (norm < 1e-9)
        {
            return;
        }

        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }
    }

    // ------------------------------------------------------------------ loading

    public string ActiveExecutionProvider { get; private set; } = "DirectML (GPU)";

    private void EnsureLoaded()
    {
        lock (_gate)
        {
            if (_detectorSession is not null && _embedderSession is not null)
            {
                return;
            }

            try
            {
                var detectorPath = Path.Combine(_packDirectory, DetectorFile);
                var embedderPath = Path.Combine(_packDirectory, EmbedderFile);
                if (!File.Exists(detectorPath) || !File.Exists(embedderPath))
                {
                    _loadError = "model pack incomplete.";
                    return;
                }

                _detectorSession?.Dispose();
                _embedderSession?.Dispose();
                var detectorResult = OnnxSessionFactory.Create(detectorPath);
                var embedderResult = OnnxSessionFactory.Create(embedderPath);
                _detectorSession = detectorResult.Session;
                _embedderSession = embedderResult.Session;
                ActiveExecutionProvider = detectorResult.IsDirectMl && embedderResult.IsDirectMl
                    ? "DirectML (GPU)"
                    : "CPU";
                _loadError = null;
            }
            catch (Exception ex)
            {
                _detectorSession?.Dispose();
                _embedderSession?.Dispose();
                _detectorSession = null;
                _embedderSession = null;
                _loadError = FlattenMessage(ex);
            }
        }
    }

    private static string FlattenMessage(Exception ex)
    {
        var message = ex.Message;
        var inner = ex.InnerException;
        while (inner is not null)
        {
            message += $" → {inner.Message}";
            inner = inner.InnerException;
        }

        return message;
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
            _detectorSession?.Dispose();
            _embedderSession?.Dispose();
            _detectorSession = null;
            _embedderSession = null;
        }
    }
}
