using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.Infrastructure.Data.Migrations;
using SQLite;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace ACS_View.UseCases.Services;

internal sealed class MonthlySnapshotService(IDatabaseService database, ICurrentUserContext user, IDashboardMetricsService metrics, IDashboardMetricPreferencesService preferences, TimeProvider clock) : IMonthlySnapshotService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();
    private SQLiteAsyncConnection Db => database.Connection;
    private SemaphoreSlim Gate => Locks.GetOrAdd(Path.GetFullPath(Db.DatabasePath), _ => new(1, 1));
    private static DateTime Month(DateTime d) => new(d.Year, d.Month, 1);
    private static string Fingerprint(DashboardMetricPreferencesDto p) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(p))));
    private void Verify(int owner, int session, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (user.CurrentUserId != owner || DataChangeTracker.SessionVersion != session) throw new OperationCanceledException("A sessão mudou.");
    }
    public async Task<MonthlyClosingResult> CheckpointAsync(bool authenticatedLogin = false, CancellationToken cancellationToken = default)
    {
        var owner = user.RequireCurrentUserId(); var session = DataChangeTracker.SessionVersion;
        await Gate.WaitAsync(cancellationToken);
        try
        {
            await database.InitializeAsync();
            Verify(owner, session, cancellationToken);
            var now = clock.GetLocalNow().DateTime; var month = Month(now);
            await Db.RunInTransactionAsync(c =>
            {
                Verify(owner, session, cancellationToken);
                ExternalVisitRetention.Purge(c, owner, now);
                var all = c.Table<MonthlySnapshot>().Where(x => x.UserId == owner).ToList();
                // A backwards clock must never revise or close a future photograph.
                if (all.Any(x => new DateTime(x.Year, x.Month, 1) > month)) throw new InvalidOperationException("O relógio está anterior ao histórico. Confira a data do dispositivo.");
                var latest = all.OrderByDescending(x => x.Year * 12 + x.Month).FirstOrDefault();
                var blocked = latest?.RetentionBlocked == true || (latest != null && now - latest.CapturedAt > TimeSpan.FromDays(45));
                if (authenticatedLogin)
                {
                    foreach (var old in all.Where(x => x.Status == SnapshotStatus.Provisional && new DateTime(x.Year, x.Month, 1) < month))
                    {
                        StoreVisits(c, old);
                        old.Status = SnapshotStatus.Closed; old.ClosedAt = clock.GetLocalNow().DateTime;
                        old.IsPartial = true; // Last observed state, never a reconstructed month-end population.
                        c.Update(old);
                    }
                    for (var i = 12; i >= 1; i--)
                    {
                        var date = month.AddMonths(-i);
                        if (all.Any(x => x.Year == date.Year && x.Month == date.Month)) continue;
                        var visits = VisitMonthlyAggregation.Read(c, owner, date);
                        if (visits.TotalVisits == 0) continue;
                        var recovered = new MonthlySnapshot { UserId = owner, Year = date.Year, Month = date.Month, CapturedAt = now, ClosedAt = now, Status = SnapshotStatus.Provisional, HasVisits = true, IsPartial = true, Origin = "visits-only", RetentionBlocked = blocked };
                        c.Insert(recovered); StoreVisits(c, recovered); recovered.ClosedAt=clock.GetLocalNow().DateTime; recovered.Status = SnapshotStatus.Closed; c.Update(recovered);
                    }
                    if (!blocked) c.Execute("DELETE FROM MonthlySnapshot WHERE UserId=? AND (Year*12+Month)<?", owner, month.AddMonths(-12).Year * 12 + month.AddMonths(-12).Month);
                }
                if (!all.Any(x => x.Year == month.Year && x.Month == month.Month))
                    c.Insert(new MonthlySnapshot { UserId = owner, Year = month.Year, Month = month.Month, CapturedAt = now, RetentionBlocked = blocked });
            });
            var completed=false;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                Verify(owner, session, cancellationToken);
                var header = await Db.Table<MonthlySnapshot>().Where(x => x.UserId == owner && x.Year == month.Year && x.Month == month.Month).FirstAsync();
                if (header.Status == SnapshotStatus.Closed) {completed=true;break;}
                var config = await preferences.GetAsync(); var hash = Fingerprint(config);
                if (header.HasPopulation && header.DirtyVersion == header.CapturedVersion && header.PreferencesFingerprint == hash && header.CapturedAt.Date == now.Date) {completed=true;break;}
                var resolved = await new DashboardMetricResolver(metrics).ResolveAsync(config, now.Date);
                var captured = new List<MonthlyMetricSnapshot>();
                foreach (var (group, items) in new[] { ("general", resolved.General), ("health", resolved.Health) })
                    for (var i = 0; i < items.Count; i++)
                    {
                        var item = items[i]; int? denominator = null;
                        if (group == "health")
                        {
                            var mod = DashboardFilterKeys.GetModifiers(item.FilterKey);
                            var roots = DashboardFilterKeys.IsCombination(item.FilterKey) ? DashboardFilterKeys.GetCombinationParts(item.FilterKey) : [DashboardFilterKeys.GetBaseFilterKey(item.FilterKey)];
                            var general = roots.Where(k => !DashboardMetricCombinationRules.IsHealthMetric(k)).ToList();
                            var baseKey = general.Count switch { 0 => DashboardFilterKeys.All, 1 => general[0], _ => DashboardFilterKeys.CreateCombination(general) };
                            // Overdue child vaccination has an implicit under-ten scope in
                            // the shared filter. Intersect it with explicit age modifiers.
                            if(roots.Contains(DashboardFilterKeys.ChildrenOverdueVaccines))
                                mod=mod with {MinimumAge=Math.Max(0,mod.MinimumAge??0),MaximumAge=Math.Min(9,mod.MaximumAge??9)};
                            denominator = await metrics.CountPatientsByFilterAsync(DashboardFilterKeys.CreateModified(baseKey, mod.Sex, mod.MinimumAge, mod.MaximumAge), now.Date);
                        }
                        captured.Add(new() { UserId = owner, SnapshotId = header.Id, MetricGroup = group, MetricKey = Canonical(item.FilterKey), MetricName = item.Name, MetricSummary=item.Summary, DisplayOrder = i, Value = item.Total, Denominator = denominator });
                    }
                var totals = await metrics.GetMetricsAsync(now.Date);
                if (hash != Fingerprint(await preferences.GetAsync()) || clock.GetLocalNow().Date != now.Date) continue;
                var saved = false;
                await Db.RunInTransactionAsync(c =>
                {
                    Verify(owner, session, cancellationToken);
                    var current = c.Find<MonthlySnapshot>(header.Id);
                    if (current.Status != SnapshotStatus.Provisional || current.DirtyVersion != header.DirtyVersion) return;
                    var demographics = MonthlyDemographicAggregation.Read(c, owner, now);
                    foreach (var (key, value) in new[] { ("no-house", totals.TotalSemResidencia), ("families", totals.TotalFamilias), ("residences", totals.TotalResidencias) })
                        demographics.Add(new() { UserId = owner, DimensionKey = "Territory", CategoryKey = key, Value = value });
                    c.Execute("DELETE FROM MonthlyMetricSnapshot WHERE SnapshotId=? AND UserId=?", header.Id, owner);
                    c.Execute("DELETE FROM MonthlyDemographicSnapshot WHERE SnapshotId=? AND UserId=?", header.Id, owner);
                    foreach (var item in captured.GroupBy(x => (x.MetricGroup, x.MetricKey)).Select(x => x.First())) c.Insert(item);
                    foreach (var item in demographics) { item.SnapshotId = header.Id; c.Insert(item); }
                    StoreVisits(c, current);
                    current.HasPopulation = true; current.CapturedAt = now; current.CapturedVersion = header.DirtyVersion; current.PreferencesFingerprint = hash;
                    c.Update(current); saved = true;
                });
                if (saved) {completed=true;break;}
            }
            Verify(owner, session, cancellationToken);
            if (!completed)
                System.Diagnostics.Debug.WriteLine("Captura mensal adiada por alterações em andamento.");
            var pending = await Db.Table<MonthlySnapshot>().Where(x => x.UserId == owner && x.Status == SnapshotStatus.Closed && x.NotificationShownAt == null).ToListAsync();
            return new(pending.OrderByDescending(x => x.Year * 12 + x.Month).ToList());
        }
        finally { Gate.Release(); }
    }
    internal static string Canonical(string key)
    {
        var mod = DashboardFilterKeys.GetModifiers(key);
        var root = DashboardFilterKeys.GetBaseFilterKey(key);
        if (DashboardFilterKeys.IsCombination(root)) root = DashboardFilterKeys.CreateCombination(DashboardFilterKeys.GetCombinationParts(root));
        return DashboardFilterKeys.CreateModified(root, mod.Sex, mod.MinimumAge, mod.MaximumAge).ToUpperInvariant();
    }
    private static void StoreVisits(SQLiteConnection c, MonthlySnapshot snapshot)
    {
        c.Execute("DELETE FROM MonthlyVisitSnapshot WHERE SnapshotId=? AND UserId=?", snapshot.Id, snapshot.UserId);
        foreach (var (key, value) in VisitMonthlyAggregation.Values(VisitMonthlyAggregation.Read(c, snapshot.UserId, new(snapshot.Year, snapshot.Month, 1))))
            c.Insert(new MonthlyVisitSnapshot { UserId = snapshot.UserId, SnapshotId = snapshot.Id, CategoryKey = key, Value = value });
        snapshot.HasVisits = true;
    }
    public Task<List<MonthlySnapshotDto>> ReadClosedAsync(CancellationToken cancellationToken = default)
        => ReadAsync(false, cancellationToken);

    public async Task<List<MonthlySnapshotDto>> ReadAvailableAsync(CancellationToken cancellationToken = default, bool includeExternalVisits = false)
    {
        var owner = user.RequireCurrentUserId();
        var session = DataChangeTracker.SessionVersion;
        await CheckpointAsync(false, cancellationToken);
        Verify(owner, session, cancellationToken);
        var result = await ReadAsync(true, cancellationToken, includeExternalVisits);
        Verify(owner, session, cancellationToken);
        return result;
    }

    private async Task<List<MonthlySnapshotDto>> ReadAsync(bool consultation, CancellationToken cancellationToken, bool includeExternalVisits = false)
    {
        var owner = user.RequireCurrentUserId();
        var session = DataChangeTracker.SessionVersion;
        var result = new List<MonthlySnapshotDto>();
        var readAt = clock.GetLocalNow().DateTime;
        var currentMonth = Month(readAt);
        await Db.RunInTransactionAsync(c =>
        {
            Verify(owner, session, cancellationToken);
            var headers = c.Table<MonthlySnapshot>().Where(x => x.UserId == owner).ToList()
                .Where(h => new DateTime(h.Year,h.Month,1) >= currentMonth.AddMonths(-12)
                    && new DateTime(h.Year,h.Month,1) <= currentMonth
                    && (consultation || h.Status == SnapshotStatus.Closed && new DateTime(h.Year,h.Month,1) < currentMonth))
                .ToList();
            var metrics = c.Table<MonthlyMetricSnapshot>().Where(x => x.UserId == owner).ToList().ToLookup(x => x.SnapshotId);
            var visits = c.Table<MonthlyVisitSnapshot>().Where(x => x.UserId == owner).ToList().ToLookup(x => x.SnapshotId);
            var demos = c.Table<MonthlyDemographicSnapshot>().Where(x => x.UserId == owner).ToList().ToLookup(x => x.SnapshotId);
            for (var offset = 12; offset >= 0; offset--)
            {
                Verify(owner, session, cancellationToken);
                var date = currentMonth.AddMonths(-offset);
                var header = headers.FirstOrDefault(h => h.Year == date.Year && h.Month == date.Month);
                var displayedVisits = header == null ? [] : visits[header.Id].ToList();
                var changed = false;
                var external = includeExternalVisits ? VisitMonthlyAggregation.ReadExternal(c, owner, date, readAt.Date) : null;
                if (consultation)
                {
                    Dictionary<string,int> values;
                    if(header is {Status:SnapshotStatus.Closed,HasVisits:true,ClosedAt:not null} && displayedVisits.Any(v=>v.CategoryKey=="total"))
                    {
                        // Preserve the archived base even if original patients/visits are deleted.
                        // Only imports committed after closing supplement this consultation.
                        values=displayedVisits.ToDictionary(v=>v.CategoryKey,v=>v.Value);
                        var late=VisitMonthlyAggregation.Values(VisitMonthlyAggregation.Read(c,owner,date,header.ClosedAt));
                        changed=late["total"]>0;
                        if(!values.ContainsKey("sex:unknown"))
                            values["sex:unknown"]=Math.Max(0,values["total"]-values.Where(v=>v.Key.StartsWith("sex:")).Sum(v=>v.Value));
                        foreach(var (key,value) in late) values[key]=values.GetValueOrDefault(key)+value;
                    }
                    else values=VisitMonthlyAggregation.Values(VisitMonthlyAggregation.Read(c,owner,date));
                    var hasRegularVisits = header != null || values["total"] > 0;
                    if (!hasRegularVisits && external == null) continue;
                    if (header == null)
                        header = new MonthlySnapshot { UserId=owner, Year=date.Year, Month=date.Month,
                            CapturedAt=readAt, HasPopulation=false, IsPartial=true,
                            Status=date == currentMonth ? SnapshotStatus.Provisional : SnapshotStatus.Closed, Origin="visit-history" };
                    if (hasRegularVisits)
                    {
                        displayedVisits = values.Select(v => new MonthlyVisitSnapshot {
                            UserId=owner, SnapshotId=header.Id, CategoryKey=v.Key, Value=v.Value }).ToList();
                        // This header is a detached read model. The archived rows are never updated.
                        header.HasVisits = true;
                    }
                }
                if (header == null) continue;
                result.Add(new(header, metrics[header.Id].OrderBy(x=>x.DisplayOrder).ToList(), displayedVisits, demos[header.Id].ToList()) {
                    ExternalVisits=external, VisitsFromHistory=consultation && header.HasVisits,
                    VisitsUpdatedAfterClosing=changed, VisitsReadAt=consultation?readAt:null });
            }
        });
        Verify(owner, session, cancellationToken);
        return result;
    }
    public Task MarkNotificationShownAsync(int snapshotId) => MarkAsync(snapshotId, "NotificationShownAt");
    public Task MarkViewedAsync(int snapshotId) => MarkAsync(snapshotId, "ViewedAt");
    private Task MarkAsync(int id, string column) => Db.ExecuteAsync($"UPDATE MonthlySnapshot SET {column}=COALESCE({column},?) WHERE Id=? AND UserId=? AND Status=1", clock.GetLocalNow().DateTime, id, user.RequireCurrentUserId());
}
