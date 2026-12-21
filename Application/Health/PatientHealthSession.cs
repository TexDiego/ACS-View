namespace ACS_View.Application.Health;

public enum HealthLoadState { NotLoaded, Loading, Loaded, Error }

/// <summary>One popup, one patient and one login. SQLite work is bounded to one module at a time.</summary>
public sealed class PatientHealthSession : IDisposable
{
    private sealed class Entry
    {
        public Task<object>? Pending;
        public HealthLoadState State;
        public int Generation;
        public CancellationTokenSource? Cancellation;
    }
    private readonly Dictionary<string, Entry> entries = [];
    private readonly HashSet<Task<object>> operations = [];
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly object sync = new();
    private volatile bool disposed;
    private readonly Func<bool> isCurrent;

    public PatientHealthSession(int patientId, int ownerId, Func<bool> isCurrent, string patientName = "")
    {
        this.isCurrent = isCurrent;
        Context = new(patientId, ownerId, patientName);
        Token = lifetime.Token;
    }

    public PatientHealthContext Context { get; private set; }
    public int PatientId => Context.PatientId;
    public int OwnerId => Context.OwnerId;
    public void UpdateContext(PatientHealthContext context)
    {
        EnsureActive();
        if(context.PatientId != PatientId || context.OwnerId != OwnerId) throw new InvalidOperationException("O contexto pertence a outra sessão.");
        Context = context;
    }
    public CancellationToken Token { get; }
    public void EnsureActive()
    {
        if(disposed) throw new OperationCanceledException("Sessão encerrada.");
        Token.ThrowIfCancellationRequested();
        if (!isCurrent()) throw new OperationCanceledException("Sessão alterada.", Token);
    }
    public HealthLoadState State(string key) { lock(sync) return entries.TryGetValue(key, out var e) ? e.State : HealthLoadState.NotLoaded; }
    public Task<T> GetAsync<T>(string key, Func<CancellationToken, Task<T>> load)
    {
        lock(sync)
        {
            EnsureActive();
            if (!entries.TryGetValue(key, out var e)) entries[key] = e = new();
            if(e.Pending is null)
            {
                e.State = HealthLoadState.Loading;
                e.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
                e.Pending = LoadAsync(e, load, e.Generation, e.Cancellation.Token);
                operations.Add(e.Pending);
                _ = ObserveCompletionAsync(e.Pending);
            }
            return Cast<T>(e.Pending);
        }
    }
    private async Task ObserveCompletionAsync(Task<object> task)
    {
        try { await task.ConfigureAwait(false); } catch { /* caller receives the same failure */ }
        lock(sync) operations.Remove(task);
    }
    private static async Task<T> Cast<T>(Task<object> task) => (T)await task.ConfigureAwait(false);
    private async Task<object> LoadAsync<T>(Entry entry, Func<CancellationToken, Task<T>> load, int generation, CancellationToken token)
    {
        await Task.Yield(); // publish the shared Task before any synchronous completion
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            T result;
            try { token.ThrowIfCancellationRequested(); EnsureActive(); result = await load(token).ConfigureAwait(false); token.ThrowIfCancellationRequested(); EnsureActive(); }
            finally { gate.Release(); }
            lock(sync)
            {
                if (disposed || entry.Generation != generation) throw new OperationCanceledException("Dados invalidados.");
                entry.State = HealthLoadState.Loaded;
            }
            return result!;
        }
        catch
        {
            lock(sync) { if(entry.Generation == generation && !disposed) entry.State = HealthLoadState.Error; }
            throw;
        }
    }
    public void Invalidate(string key)
    {
        CancellationTokenSource? cancellation;
        Task<object>? pending;
        lock (sync)
        {
            if (!entries.TryGetValue(key, out var entry)) return;
            entry.Generation++;
            cancellation = entry.Cancellation;
            pending = entry.Pending;
            entry.Cancellation = null;
            entry.Pending = null;
            entry.State = HealthLoadState.NotLoaded;
        }

        if (cancellation is not null)
            _ = CancelAndReleaseEntryAsync(cancellation, pending);
    }

    private static async Task CancelAndReleaseEntryAsync(CancellationTokenSource cancellation, Task<object>? pending)
    {
        using (cancellation)
        {
            try { await cancellation.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException) { /* cancellation is signaled even when a callback throws */ }

            if (pending is not null)
            {
                try { await pending.ConfigureAwait(false); }
                catch { /* failures reach the original caller */ }
            }
        }
    }

    public void Dispose()
    {
        Task<object>[] pending;
        CancellationTokenSource[] sources;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            pending = operations.ToArray();
            sources = entries.Values.Select(entry => entry.Cancellation).OfType<CancellationTokenSource>().ToArray();
            entries.Clear();
        }

        _ = ReleaseAsync(pending, sources);
    }

    private async Task ReleaseAsync(Task<object>[] pending, CancellationTokenSource[] sources)
    {
        try
        {
            try { await lifetime.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException) { /* allow pending operations to drain */ }
            try { await Task.WhenAll(pending).ConfigureAwait(false); }
            catch { /* failures reach the original callers */ }
        }
        finally
        {
            foreach (var source in sources) source.Dispose();
            gate.Dispose();
            lifetime.Dispose();
        }
    }
}
