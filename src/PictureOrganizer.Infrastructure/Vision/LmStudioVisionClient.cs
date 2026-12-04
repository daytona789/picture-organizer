using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ImageMagick;
using PictureOrganizer.Core.Abstractions;

namespace PictureOrganizer.Infrastructure.Vision;

/// <summary>
/// Level-3 AI implementation (docs/local-ai.md): talks to an optional local LM Studio
/// server over loopback-only REST. Fails soft everywhere — every failure mode becomes
/// a result object or an unavailable-info record, never an exception escaping the seam.
/// Sends only stripped in-memory previews (never originals); one image per request;
/// one request at a time by contract of the caller; strict-JSON enforced twice: asked
/// via response_format, verified by defensive parsing; at most one retry.
/// </summary>
public sealed class LmStudioVisionClient : ILocalVisionAssistant
{
    private const int PreviewLongEdge = 1280;
    private const int PreviewQuality = 85;

    /// <summary>Longest edge accepted for analysis previews (docs/local-ai.md).</summary>
    internal static int PreviewEdgeForTests => PreviewLongEdge;

    private LmStudioVisionOptions _options;
    private readonly HttpClient _client;

    public LmStudioVisionClient(LmStudioVisionOptions options)
        : this(options, CreateHttpClient())
    {
    }

    internal LmStudioVisionClient(LmStudioVisionOptions options, HttpClient client)
    {
        _options = options;
        _client = client;
    }

    /// <summary>Current options after any runtime SelectModel; exposed for tests.</summary>
    internal LmStudioVisionOptions CurrentOptionsForTests => _options;

    /// <inheritdoc />
    public void SelectModel(string modelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        _options = _options with { ModelId = modelId.Trim() };
        if (_options.DataDirectory is not null)
        {
            LmStudioVisionOptions.Save(_options.DataDirectory, _options);
        }
    }

    /// <inheritdoc />
    public VisionServiceInfo Describe()
    {
        var guard = ValidateEndpoint();
        if (guard is not null)
        {
            return VisionServiceInfo.Missing(_options.EndpointBase, guard);
        }

        IReadOnlyList<string> modelIds;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.DetectionTimeoutSeconds));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{_options.EndpointBase.TrimEnd('/')}/v1/models"));
            modelIds = FetchModelIds(request, timeout.Token);
        }
        catch (Exception)
        {
            return VisionServiceInfo.Missing(
                _options.EndpointBase,
                "LM Studio was not detected — start it (Developer mode → Start Server) and load a vision-capable model");
        }

        if (_options.ModelId is null)
        {
            var loaded = modelIds.Count == 0 ? "none" : string.Join(", ", modelIds);
            return new VisionServiceInfo(
                false,
                _options.EndpointBase,
                modelIds,
                null,
                $"server detected; select a model below or in vision.json (loaded: {loaded})");
        }

        return new VisionServiceInfo(true, _options.EndpointBase, modelIds, _options.ModelId, null);
    }

    /// <inheritdoc />
    public async Task<VisionServiceInfo> TryStartServerAsync(CancellationToken cancellationToken = default)
    {
        var current = Describe();
        if (current.IsAvailable)
        {
            return current;
        }

        // If server is already reachable and has loaded models, auto-select a vision model
        if (current.ModelIds.Count > 0 && string.IsNullOrWhiteSpace(current.SelectedModelId))
        {
            var autoModel = PickDefaultVisionModel(current.ModelIds);
            if (!string.IsNullOrWhiteSpace(autoModel))
            {
                SelectModel(autoModel);
                return Describe();
            }
        }

        var lmsPath = FindLmsExecutablePath();
        if (lmsPath is null)
        {
            return VisionServiceInfo.Missing(
                _options.EndpointBase,
                "LM Studio CLI (lms.exe) was not found. Open LM Studio → Developer → Start Server.");
        }

        var port = ExtractPort(_options.EndpointBase) ?? 1234;
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = lmsPath,
                    Arguments = $"server start --port {port}",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };

            process.Start();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Process may stay alive or detach; proceed to endpoint probe
            }
        }
        catch (Exception ex)
        {
            return VisionServiceInfo.Missing(
                _options.EndpointBase,
                $"Could not start LM Studio server automatically: {ex.Message}");
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var probed = Describe();
            if (probed.IsAvailable)
            {
                return probed;
            }

            if (probed.ModelIds.Count > 0 && string.IsNullOrWhiteSpace(probed.SelectedModelId))
            {
                var autoModel = PickDefaultVisionModel(probed.ModelIds);
                if (!string.IsNullOrWhiteSpace(autoModel))
                {
                    SelectModel(autoModel);
                    return Describe();
                }
            }

            if (probed.UnavailableReason is not null
                && probed.UnavailableReason.StartsWith("server detected", StringComparison.OrdinalIgnoreCase))
            {
                return probed;
            }

            await Task.Delay(350, cancellationToken).ConfigureAwait(false);
        }

        return Describe();
    }

    /// <summary>
    /// Selects the most likely vision-capable model from a list of loaded server models,
    /// avoiding text-embedding models.
    /// </summary>
    public static string? PickDefaultVisionModel(IReadOnlyList<string> modelIds)
    {
        if (modelIds.Count == 0)
        {
            return null;
        }

        var visionMatch = modelIds.FirstOrDefault(id =>
            !id.Contains("embed", StringComparison.OrdinalIgnoreCase) &&
            (id.Contains("-vl", StringComparison.OrdinalIgnoreCase) ||
             id.Contains("vision", StringComparison.OrdinalIgnoreCase) ||
             id.Contains("llava", StringComparison.OrdinalIgnoreCase) ||
             id.Contains("qwen", StringComparison.OrdinalIgnoreCase) ||
             id.Contains("pixtral", StringComparison.OrdinalIgnoreCase) ||
             id.Contains("minicpm", StringComparison.OrdinalIgnoreCase) ||
             id.Contains("gemma", StringComparison.OrdinalIgnoreCase)));

        if (visionMatch is not null)
        {
            return visionMatch;
        }

        return modelIds.FirstOrDefault(id => !id.Contains("embed", StringComparison.OrdinalIgnoreCase))
            ?? modelIds[0];
    }

    internal static string? FindLmsExecutablePath()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            var standard = Path.Combine(userProfile, ".lmstudio", "bin", "lms.exe");
            if (File.Exists(standard))
            {
                return standard;
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            var localPath = Path.Combine(localAppData, "LM-Studio", "lms.exe");
            if (File.Exists(localPath))
            {
                return localPath;
            }
        }

        return null;
    }

    private static int? ExtractPort(string endpointBase)
    {
        if (Uri.TryCreate(endpointBase, UriKind.Absolute, out var uri) && uri.Port > 0)
        {
            return uri.Port;
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<VisionAnalysisResult> AnalyzeImageAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        var guard = ValidateEndpoint();
        if (guard is not null)
        {
            return VisionAnalysisResult.Fail(guard);
        }

        if (string.IsNullOrWhiteSpace(_options.ModelId))
        {
            return VisionAnalysisResult.Fail("No vision model selected — add \"modelId\" to vision.json (see docs/local-ai.md).");
        }

        if (!File.Exists(imagePath))
        {
            return VisionAnalysisResult.Fail($"Picture file not found: {imagePath}");
        }

        var preview = BuildPreviewJpeg(imagePath);
        if (preview is null)
        {
            return VisionAnalysisResult.Fail("The picture could not be decoded for analysis.");
        }

        var stopwatch = Stopwatch.StartNew();
        Exception? lastError = null;

        // One retry budget (docs/local-ai.md): covers transient transport faults.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var content = await RequestCompletionAsync(preview, cancellationToken).ConfigureAwait(false);
                stopwatch.Stop();

                if (!VisionResponseParser.TryParse(content, out var caption, out var tags))
                {
                    return VisionAnalysisResult.Fail("The vision model returned a response that is not the required JSON object.");
                }

                return VisionAnalysisResult.Ok(caption, tags, stopwatch.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return VisionAnalysisResult.Fail("Cancelled.");
            }
            catch (OperationCanceledException)
            {
                return VisionAnalysisResult.Fail($"The vision request timed out after {_options.RequestTimeoutSeconds}s.");
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        return VisionAnalysisResult.Fail($"Vision request failed: {Flatten(lastError)}");
    }

    private static string Flatten(Exception? ex)
    {
        var parts = new List<string>();
        for (var current = ex; current is not null && parts.Count < 4; current = current.InnerException)
        {
            parts.Add(current.Message);
        }

        return string.Join(" ← ", parts);
    }

    /// <summary>
    /// Builds the temporary analysis preview fully in memory: orientation corrected,
    /// fitted within the long-edge cap, metadata stripped, JPEG q85. The original file
    /// is opened strictly read-only. Null when the file cannot be decoded.
    /// </summary>
    internal static byte[]? BuildPreviewJpeg(string imagePath)
    {
        try
        {
            using var image = new MagickImage();
            image.Read(imagePath);
            image.AutoOrient();
            image.ColorSpace = ColorSpace.sRGB;
            image.Resize(new MagickGeometry(PreviewLongEdge, PreviewLongEdge)
            {
                Greater = true, // Shrink oversized sources; small ones stay as-is.
            });
            image.Strip(); // EXIF/GPS/XMP never leave the machine.
            image.Quality = PreviewQuality;
            return image.ToByteArray(MagickFormat.Jpeg);
        }
        catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private string? ValidateEndpoint()
    {
        if (!Uri.TryCreate(_options.EndpointBase, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            return $"Invalid vision endpoint: {_options.EndpointBase}";
        }

        return IsLoopbackHost(uri.IdnHost)
            ? null
            : $"Refused non-loopback endpoint '{uri.IdnHost}' — this app only ever talks to this machine.";
    }

    internal static bool IsLoopbackHost(string host) =>
        host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || host.Equals("[::1]", StringComparison.OrdinalIgnoreCase)
        || host.Equals("::1", StringComparison.OrdinalIgnoreCase)
        || host.Equals("localhost", StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<string> FetchModelIds(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"model list returned {(int)response.StatusCode}");
        }

        using var document = JsonDocument.Parse(response.Content.ReadAsStream(cancellationToken));
        var ids = new List<string>();
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in data.EnumerateArray())
            {
                if (entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    && id.GetString() is { Length: > 0 } modelId)
                {
                    ids.Add(modelId);
                }
            }
        }

        return ids;
    }

    /// <summary>Posts one chat completion asking for strict JSON; returns assistant text.</summary>
    private async Task<string> RequestCompletionAsync(byte[] previewJpeg, CancellationToken cancellationToken)
    {
        var dataUri = "data:image/jpeg;base64," + Convert.ToBase64String(previewJpeg);

        var payload = new
        {
            model = _options.ModelId,
            temperature = 0.2,
            max_tokens = 350,
            stream = false,
            response_format = new
            {
                type = "json_schema",
                json_schema = new
                {
                    name = "photo_description",
                    @strict = true,
                    schema = new
                    {
                        type = "object",
                        properties = new
                        {
                            caption = new { type = "string" },
                            tags = new
                            {
                                type = "array",
                                items = new { type = "string" },
                                maxItems = VisionResponseParser.MaxTags,
                            },
                        },
                        required = new[] { "caption" },
                    },
                },
            },
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = "You describe photographs for a personal, offline photo catalog. "
                        + "Reply with ONLY a JSON object like "
                        + "{\"caption\":\"<one plain sentence>\",\"tags\":[<up to 12 short lowercase keywords>]}. "
                        + "No markdown, no extra text.",
                },
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = "Describe this photograph." },
                        new { type = "image_url", image_url = new { url = dataUri } },
                    },
                },
            },
        };

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{_options.EndpointBase.TrimEnd('/')}/v1/chat/completions"))
        {
            // Serialized up-front so the request carries Content-Length instead of chunked
            // encoding — local inference servers are happiest with a definite length.
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };

        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"server returned {(int)response.StatusCode}: {Truncate(body)}");
        }

        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("choices", out var choices)
            || choices.GetArrayLength() == 0
            || !choices[0].TryGetProperty("message", out var message)
            || !message.TryGetProperty("content", out var contentElement)
            || contentElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("response had no assistant message");
        }

        return contentElement.GetString() ?? string.Empty;
    }

    private static string Truncate(string text)
    {
        var compact = text.ReplaceLineEndings(" ").Trim();
        return compact.Length <= 200 ? compact : compact[..200] + "…";
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            // Redirects could bounce a loopback request to any host — never follow them.
            AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.ExpectContinue = false;
        return client;
    }
}
