using ACS_View.Application.Interfaces;
using ACS_View.Domain.ValueObjects;
namespace ACS_View.UseCases.Services;

internal sealed class MonthlySnapshotCoordinator(IMonthlySnapshotService snapshots, ICurrentUserContext user)
{
    private int started;
    private Timer? pending;
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        pending = new Timer(state => { _ = CheckpointAsync(); }, null, Timeout.Infinite, Timeout.Infinite);
        DataChangeTracker.MetricsChanged += Schedule;
        _ = RunTimerAsync();
    }
    // A new write moves the next capture without canceling one already in SQLite.
    private void Schedule() => pending!.Change(700, Timeout.Infinite);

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
