namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Deterministic IProgress&lt;T&gt; implementation: every report is delivered through the
/// view model's marshal queue, preserving report order relative to other marshaled work
/// (like terminal status writes) regardless of whether an ambient SynchronizationContext
/// exists. System.Progress&lt;T&gt; silently switches to thread-pool delivery when no context
/// is captured, which made status text racy under fast scans.
/// </summary>
internal sealed class MarshaledProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;

    private readonly Action<Action> _marshal;

    public MarshaledProgress(Action<T> handler, Action<Action> marshal)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _marshal = marshal ?? throw new ArgumentNullException(nameof(marshal));
    }

    public void Report(T value)
    {
        // The closure captures the immutable snapshot; late reports are simply dropped
        // by callers that guard with their own run-active flags.
        _marshal(() => _handler(value));
    }
}
