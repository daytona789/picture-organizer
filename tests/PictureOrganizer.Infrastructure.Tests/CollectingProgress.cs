using System.Collections.Concurrent;

namespace PictureOrganizer.Infrastructure.Tests;

/// <summary>
/// Synchronous, thread-safe <see cref="IProgress{T}"/> collector for tests.
/// <see cref="Progress{T}"/> posts callbacks to the captured synchronization context, so a test
/// that asserts immediately after an awaited call can observe an empty list when the host is
/// busy (xUnit installs its own async context). Recording inline removes that race without
/// changing what the service under test does (ADR 0048).
/// </summary>
public sealed class CollectingProgress<T> : IProgress<T>
{
    private readonly ConcurrentQueue<T> _items = new();
    private readonly Action<T>? _onReport;

    public CollectingProgress(Action<T>? onReport = null) => _onReport = onReport;

    public IReadOnlyList<T> Items => _items.ToArray();

    public int Count => _items.Count;

    public void Report(T value)
    {
        _items.Enqueue(value);
        _onReport?.Invoke(value);
    }
}
