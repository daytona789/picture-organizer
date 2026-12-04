using System.Net.Http;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

/// <summary>
/// Runtime skip when no LM Studio server answers on the default loopback endpoint —
/// mirrors OnnxModelFact. Probe result is cached per test run (one 2s attempt max).
/// </summary>
public sealed class LocalVlmFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> ProbeResult = new(ProbeServer);

    public LocalVlmFactAttribute()
    {
        var reason = ProbeResult.Value;
        if (reason is not null)
        {
            Skip = reason;
        }
    }

    private static string? ProbeServer()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var response = client.GetAsync("http://127.0.0.1:1234/v1/models").GetAwaiter().GetResult();
            return null; // Server answered.
        }
        catch (Exception ex)
        {
            return "LM Studio not reachable at http://127.0.0.1:1234 (" + ex.GetType().Name
                + ") — start LM Studio's server and load a vision model to run this test";
        }
    }
}
