using ACS_View.Application.Interfaces;
using ACS_View.Domain.ValueObjects;
namespace ACS_View.UseCases.Services;

internal sealed class MonthlySnapshotCoordinator(IMonthlySnapshotService snapshots, ICurrentUserContext user)
{
    private int started;
    private CancellationTokenSource? pending;
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        DataChangeTracker.MetricsChanged += Schedule;
        _ = RunTimerAsync();
    }
    private void Schedule()
    {
        var next = new CancellationTokenSource(); var previous = Interlocked.Exchange(ref pending, next); try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        _ = RunDelayedAsync(next);
    }
    private async Task RunDelayedAsync(CancellationTokenSource token)
    {
        try { await Task.Delay(700, token.Token); await CheckpointAsync(token.Token); } catch (OperationCanceledException) { } finally { Interlocked.CompareExchange(ref pending, null, token); token.Dispose(); }
    }
    private async Task RunTimerAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync()) await CheckpointAsync();
    }
    public async Task CheckpointAsync(CancellationToken token = default)
    {
        if (!user.HasCurrentUser) return;
        try { await snapshots.CheckpointAsync(false, token); }
        catch (OperationCanceledException) { }
        catch { System.Diagnostics.Debug.WriteLine("Captura mensal pendente; será repetida no próximo checkpoint."); }
    }
}
