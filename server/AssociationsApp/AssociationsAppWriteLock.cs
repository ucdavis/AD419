namespace Server.AssociationsApp;

/// <summary>
/// Lets one write to the Associations app run at a time. Two writes share the
/// Load_ tables, so a second one is refused rather than queued. Registered as
/// a singleton; it guards one app instance, which is how the app is deployed.
/// </summary>
public sealed class AssociationsAppWriteLock
{
    private int _held;

    /// <summary>False when a write is already running.</summary>
    public bool TryEnter() => Interlocked.CompareExchange(ref _held, 1, 0) == 0;

    public void Exit() => Interlocked.Exchange(ref _held, 0);
}
