using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
namespace ACS_View.ViewModels {
    public abstract class BaseViewModel:ObservableObject {
        private bool loading;
        public bool IsLoading {get=>loading;set=>SetProperty(ref loading,value);}
        public string? NavigatedRoute {get;private set;}
        protected Task NavigateToAsync(string route){NavigatedRoute=route;return Task.CompletedTask;}
    }
}
internal sealed class HistoricalStore(List<MonthlySnapshotDto> data):IMonthlySnapshotService {
    public Func<Task<List<MonthlySnapshotDto>>>? OnRead;
    public Func<CancellationToken, Task>? OnCheckpoint;
    public Task<List<MonthlySnapshotDto>> ReadClosedAsync(CancellationToken cancellationToken=default)=>OnRead?.Invoke()??Task.FromResult(data);
    public Task<List<MonthlySnapshotDto>> ReadAvailableAsync(CancellationToken cancellationToken=default, bool includeExternalVisits=false)=>ReadClosedAsync(cancellationToken);
    public async Task<MonthlyClosingResult> CheckpointAsync(bool authenticatedLogin=false,CancellationToken cancellationToken=default)
    {
        if (OnCheckpoint != null) await OnCheckpoint(cancellationToken);
        return new MonthlyClosingResult([]);
    }
    public Task MarkViewedAsync(int snapshotId)=>Task.CompletedTask;
    public Task MarkNotificationShownAsync(int snapshotId)=>Task.CompletedTask;
}
