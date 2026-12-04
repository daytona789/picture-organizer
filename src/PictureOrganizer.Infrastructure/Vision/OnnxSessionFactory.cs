using Microsoft.ML.OnnxRuntime;

namespace PictureOrganizer.Infrastructure.Vision;

/// <summary>
/// Central factory for ONNX Runtime <see cref="InferenceSession"/> instances that prefers
/// Windows hardware-accelerated DirectML (DirectX 12 GPU) execution across NVIDIA, AMD, and
/// Intel GPUs and falls back transparently to multi-threaded CPU execution when DirectML is
/// unavailable on the host machine.
/// </summary>
public static class OnnxSessionFactory
{
    public sealed record OnnxSessionCreationResult(
        InferenceSession Session,
        string ExecutionProvider,
        bool IsDirectMl);

    /// <summary>
    /// Creates an <see cref="InferenceSession"/> for <paramref name="modelPath"/>, attempting
    /// DirectML GPU acceleration first (when <paramref name="preferDirectMl"/> is <c>true</c>)
    /// and falling back to multi-threaded CPU execution on any hardware or driver error.
    /// </summary>
    public static OnnxSessionCreationResult Create(string modelPath, bool preferDirectMl = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        if (preferDirectMl)
        {
            try
            {
                using var dmlOptions = CreateDirectMlSessionOptions();
                var dmlSession = new InferenceSession(modelPath, dmlOptions);
                return new OnnxSessionCreationResult(dmlSession, "DirectML (GPU)", IsDirectMl: true);
            }
            catch
            {
                // Fall back to CPU when DirectML is unsupported or fails for this model/adapter.
            }
        }

        using var cpuOptions = CreateCpuSessionOptions();
        var cpuSession = new InferenceSession(modelPath, cpuOptions);
        return new OnnxSessionCreationResult(cpuSession, "CPU", IsDirectMl: false);
    }

    internal static SessionOptions CreateDirectMlSessionOptions(int deviceId = 0)
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            EnableMemoryPattern = false,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        options.AppendExecutionProvider_DML(deviceId);
        return options;
    }

    internal static SessionOptions CreateCpuSessionOptions()
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8),
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        options.AppendExecutionProvider_CPU();
        return options;
    }
}
