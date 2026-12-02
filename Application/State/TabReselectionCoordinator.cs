namespace ACS_View.Application.State;

/// <summary>Serializes explicit invocations and invalidates work after navigation/session changes.</summary>
public sealed class TabReselectionCoordinator<T> where T : class
{
    private int running;
    private int revision;
    public bool IsRunning => Volatile.Read(ref running) != 0;
    public void Invalidate() => Interlocked.Increment(ref revision);
    public async Task<bool> TryRunAsync(T invoked, Func<T?> active, Func<Func<bool>, Task> restore)
    {
        var capturedRevision = Volatile.Read(ref revision);
        bool IsCurrent() => capturedRevision == Volatile.Read(ref revision) && ReferenceEquals(invoked, active());
        if (!IsCurrent() || Interlocked.CompareExchange(ref running, 1, 0) != 0) return false;
        try
        {
            if (!IsCurrent()) return false;
            await restore(IsCurrent);
            return true;
        }
        finally { Volatile.Write(ref running, 0); }
    }
}
