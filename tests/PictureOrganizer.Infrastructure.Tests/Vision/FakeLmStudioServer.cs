using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

/// <summary>
/// Minimal in-process stand-in for the LM Studio REST surface, bound to 127.0.0.1 over
/// a raw TCP socket — no HTTP.SYS permissions involved. Records chat request bodies
/// and replays queued responses; enough to exercise the client's wire protocol offline.
/// </summary>
internal sealed class FakeLmStudioServer : IDisposable
{
    private TcpListener? _listener;
    private Task? _loop;
    private readonly CancellationTokenSource _stopping = new();
    private readonly BlockingCollection<string> _queuedResponses = new();

    public string BaseUrl { get; private set; } = "http://127.0.0.1:0";

    public List<byte[]> ChatRequests { get; } = [];

    public void Start()
    {
        var port = ReserveFreePort();
        BaseUrl = $"http://127.0.0.1:{port}";
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _loop = Task.Run(() => ServeAsync(_stopping.Token));
    }

    /// <summary>Queues one assistant reply (raw content text) for the next chat call.</summary>
    public void EnqueueChatResponse(string assistantContent)
    {
        const string wrapper = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":";
        _queuedResponses.Add(wrapper + System.Text.Json.JsonSerializer.Serialize(assistantContent) + "}}]}");
    }

    private async Task ServeAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(stopping).ConfigureAwait(false);
            }
            catch
            {
                return; // Disposed or stopping.
            }

            _ = HandleClientAsync(client, stopping);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken stopping)
    {
        try
        {
            using var stream = client.GetStream();
            var head = await ReadUntilEndOfHeadersAsync(stream, stopping).ConfigureAwait(false);
            var headText = Encoding.ASCII.GetString(head);
            var firstSpace = headText.IndexOf(' ');
            var path = headText[(firstSpace + 1)..headText.IndexOf(' ', firstSpace + 1)];

            int contentLength = 0;
            foreach (var line in headText.Split("\r\n"))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    _ = int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
                }
            }

            // Whatever followed the header separator is already body — never re-read it.
            var separator = headText.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            var bufferedBody = head.Length - separator;
            var body = new byte[Math.Max(contentLength, 0)];
            Array.Copy(head, separator, body, 0, Math.Min(bufferedBody, body.Length));
            var totalRead = Math.Max(bufferedBody, 0);
            while (totalRead < contentLength)
            {
                var read = await stream.ReadAsync(body.AsMemory(totalRead), stopping).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            string payload;
            if (path.EndsWith("/v1/models", StringComparison.Ordinal))
            {
                payload = "{\"data\":[{\"id\":\"qwen2.5-vl-3b-instruct\",\"object\":\"model\"}]}";
            }
            else if (path.EndsWith("/v1/chat/completions", StringComparison.Ordinal))
            {
                lock (ChatRequests)
                {
                    ChatRequests.Add(body);
                }

                payload = _queuedResponses.TryTake(out var queued)
                    ? queued
                    : "{\"choices\":[{\"message\":{\"content\":\"{\\\"caption\\\":\\\"fallback\\\"}\"}}]}";
            }
            else
            {
                await WriteAsync(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", stopping)
                    .ConfigureAwait(false);
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(payload);
            var responseHead =
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await WriteAsync(stream, responseHead, stopping).ConfigureAwait(false);
            await stream.WriteAsync(bytes.AsMemory(0, bytes.Length), stopping).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Client hung up or shutdown raced a response — nothing to do in a test double.
        }
        finally
        {
            client.Close();
        }
    }

    /// <summary>Reads from the socket until the \r\n\r\n header terminator (inclusive).</summary>
    private static async Task<byte[]> ReadUntilEndOfHeadersAsync(NetworkStream stream, CancellationToken stopping)
    {
        var buffer = new MemoryStream();
        var window = new byte[1];
        var matched = 0;
        while (matched < 4)
        {
            var read = await stream.ReadAsync(window.AsMemory(0, 1), stopping).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            buffer.WriteByte(window[0]);
            matched = window[0] == "\r\n\r\n"[matched] ? matched + 1 : (window[0] == '\r' ? 1 : 0);
        }

        return buffer.ToArray();
    }

    private static async Task WriteAsync(NetworkStream stream, string text, CancellationToken stopping) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text).AsMemory(0, text.Length), stopping).ConfigureAwait(false);

    internal HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
    })
    {
        DefaultRequestHeaders = { ExpectContinue = false },
    };

    public void Dispose()
    {
        _stopping.Cancel();
        try
        {
            _listener?.Stop();
        }
        catch
        {
        }

        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }

        _stopping.Dispose();
        _queuedResponses.Dispose();
    }

    private static int ReserveFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        finally
        {
            probe.Stop();
        }
    }
}
