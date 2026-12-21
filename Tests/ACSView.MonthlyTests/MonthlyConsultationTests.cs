using ACS_View.Application.DTOs;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.Infrastructure.Services;
using ACS_View.UseCases.Services;
using ACS_View.ViewModels;
using SQLite;
using System.Globalization;

internal static class MonthlyConsultationTests
{
    public static async Task Run(Action<bool,string> check, string folder)
    {
        var c = new SQLiteAsyncConnection(Path.Combine(folder,"monthly-import-consultation.db"));
        try
        {
            var db = new DatabaseService(c); await db.InitializeAsync();
            var account = new User {Username="Synthetic consultation"}; await c.InsertAsync(account);
            var context = new CurrentUserContext(); context.SetCurrentUser(account.Id);
            var today = DateTime.Today;
            var current = new DateTime(today.Year,today.Month,1);
            var previous = current.AddMonths(-1).AddDays(3);
            var clock = new Clock(previous);
            var p = new Patient {UserId=account.Id,Name="Synthetic Import",Sexo="Feminino",BirthDate=new(1980,1,1)};
            await c.InsertAsync(p);
            var snapshots = new MonthlySnapshotService(db,context,new DashboardMetricsService(db,context),new Config(),clock);
            await snapshots.CheckpointAsync(true);
            clock.Now = DateTime.Now.AddSeconds(-1);
            await snapshots.CheckpointAsync(true);
            var archived = (await snapshots.ReadClosedAsync()).Single();
            check(archived.Visits.Single(v=>v.CategoryKey=="total").Value==0,"import consultation: original monthly archive starts at zero");
            var importer = new VisitImportService(db,context);
            VisitImportFile File(params VisitImportRow[] rows) => new("synthetic.xlsx","",account.Id,DataChangeTracker.SessionVersion,
                rows.Length,rows.Sum(r=>r.Quantity),rows,[],[]);
            VisitImportRow Row(int line,DateTime date,VisitStatus status,int quantity) => new(line,date,status,quantity,p.Name,"",p.BirthDate,p.Sexo,"");
            var imported = await importer.EvaluateAsync(File(Row(1,previous,VisitStatus.Completed,2),Row(2,previous,VisitStatus.Absent,1),
                Row(3,today,VisitStatus.Completed,3),Row(4,today,VisitStatus.Refused,1)),new Dictionary<int,int>(),true,default);
            check(imported.Report.Added==7,"import consultation: actual importer persists seven individual events");
            var available = await snapshots.ReadAvailableAsync();
            var old = available.Single(x=>x.Snapshot.Month==previous.Month&&x.Snapshot.Year==previous.Year);
            var live = available.Single(x=>x.Snapshot.Month==current.Month&&x.Snapshot.Year==current.Year);
            check(old.Visits.Single(v=>v.CategoryKey=="total").Value==3&&old.VisitsUpdatedAfterClosing,
                "import consultation: late imports appear explicitly in closed-month consultation");
            check(old.Visits.Single(v=>v.CategoryKey=="Completed").Value==2&&old.Visits.Single(v=>v.CategoryKey=="Absent").Value==1,
                "import consultation: outcomes keep individual event semantics");
            check(live.Snapshot.Status==SnapshotStatus.Provisional&&live.Visits.Single(v=>v.CategoryKey=="total").Value==4,
                "import consultation: current provisional month includes imported events");
            check(live.Visits.Single(v=>v.CategoryKey=="line:NoVulnerability").Value==3,
                "import consultation: only completed visits count in care lines");
            check((await snapshots.ReadClosedAsync()).Single().Visits.Single(v=>v.CategoryKey=="total").Value==0,
                "import consultation: archived snapshot is never overwritten");
            check(old.Metrics.Select(x=>(x.MetricKey,x.Value)).SequenceEqual(archived.Metrics.Select(x=>(x.MetricKey,x.Value))),
                "import consultation: closed population metrics remain unchanged");
            var vm = new MonthlyConsolidationViewModel(snapshots,clock); await vm.InitializeAsync();
            check(vm.StatusText.Contains("provisório")&&vm.VisitResults.Single(x=>x.Name=="Total de registros").Value=="4",
                "import consultation: page defaults to fresh current partial result");
            var statistics = new StatisticsViewModel(snapshots,new StatisticsService(),clock); await statistics.InitializeAsync(); statistics.Category="Visitas";
            check(statistics.ReferenceMonth==current.ToString("yyyy-MM",CultureInfo.InvariantCulture)&&statistics.Summary.Contains("parciais"),
                "import consultation: statistics defaults to current month with partial warning");
            double? Completed() => statistics.Charts.Single(x=>x.Title=="Resultados mensais").Series.Single(x=>x.Name=="Realizadas").Points[^1].Value;
            check(Completed()==3,"import consultation: chart displays imported current completed total");
            statistics.Metric=statistics.MetricOptions.Single(x=>x.Key=="Completed");
            await importer.EvaluateAsync(File(Row(5,today,VisitStatus.Completed,5)),new Dictionary<int,int>(),true,default);
            await statistics.RefreshAsync(); await vm.RefreshAsync();
            check(statistics.Metric?.Key=="Completed","import consultation: refresh preserves selected metric");
            check(Completed()==5&&vm.VisitResults.Single(x=>x.Name=="Total de registros").Value=="6",
                "import consultation: returning/reloading discards stale chart and page data");
            check(statistics.Charts.Single(x=>x.Title=="Regularidade das visitas realizadas").Series[1].Points[^1].Value==2,
                "import consultation: incomplete current month does not distort closed-month average");
            var missing = current.AddMonths(-2).AddDays(1);
            await importer.EvaluateAsync(File(Row(6,missing,VisitStatus.Completed,1)),new Dictionary<int,int>(),true,default);
            var recovered = (await snapshots.ReadAvailableAsync()).Single(x=>x.Snapshot.Year==missing.Year&&x.Snapshot.Month==missing.Month);
            check(recovered.Snapshot.Id==0&&!recovered.Snapshot.HasPopulation&&recovered.Visits.Single(x=>x.CategoryKey=="total").Value==1,
                "import consultation: missing archived month exposes only reliably imported visits");
            check(await c.Table<MonthlySnapshot>().Where(x=>x.Year==missing.Year&&x.Month==missing.Month).CountAsync()==0,
                "import consultation: viewing missing month invents no persisted historical snapshot");
            var other = new User {Username="Other consultation"};await c.InsertAsync(other);context.SetCurrentUser(other.Id);
            check((await snapshots.ReadAvailableAsync()).All(x=>x.Visits.All(v=>v.Value==0)),
                "import consultation: profile isolation includes live visit reconciliation");
            // A synthetic closed aggregate with deleted original records must survive consultation.
            var frozen = new MonthlySnapshot { UserId=other.Id,Year=previous.Year,Month=previous.Month,
                Status=SnapshotStatus.Provisional,HasVisits=true,CapturedAt=previous,ClosedAt=DateTime.Now.AddMinutes(-5) };
            await c.InsertAsync(frozen);
            foreach(var (key,value) in new Dictionary<string,int>{{"total",5},{"Completed",5},{"Absent",0},{"Refused",0},{"other",0},{"unclassified",5}})
                await c.InsertAsync(new MonthlyVisitSnapshot {UserId=other.Id,SnapshotId=frozen.Id,CategoryKey=key,Value=value});
            frozen.Status=SnapshotStatus.Closed; await c.UpdateAsync(frozen);
            var preserved=(await snapshots.ReadAvailableAsync()).Single(x=>x.Snapshot.Id==frozen.Id);
            check(preserved.Visits.Single(v=>v.CategoryKey=="total").Value==5,
                "import consultation: deleting original records never erases archived totals");
            var externalFile = new VisitImportFile("external.xlsx", "", other.Id, DataChangeTracker.SessionVersion, 1, 1,
                [Row(7, previous, VisitStatus.Completed, 1) with { Name = "Sem vínculo territorial" }], [], []);
            var external = await importer.EvaluateAsync(externalFile, new Dictionary<int,int>(), true, default);
            preserved = (await snapshots.ReadAvailableAsync()).Single(x => x.Snapshot.Id == frozen.Id);
            check(external.Report.ExternalVisits == 1 && preserved.Visits.Single(v => v.CategoryKey == "total").Value == 5 &&
                !preserved.VisitsUpdatedAfterClosing, "import consultation: external visits do not supplement archived productivity");
            await c.InsertAsync(new ExternalVisit { UserId = other.Id, VisitDate = previous, Outcome = VisitStatus.Absent });
            await c.InsertAsync(new Visits { UserId = other.Id, PatientId = 0, ExternalIdentityKey = "legacy-test",
                Date = previous, VisitDate = previous, Status = nameof(VisitStatus.Refused) });
            await c.InsertAsync(new ExternalVisit { UserId = account.Id, VisitDate = previous, Outcome = VisitStatus.Completed });
            var externalOnlyMonth = current.AddMonths(-4);
            await c.InsertAsync(new ExternalVisit { UserId = other.Id, VisitDate = externalOnlyMonth, Outcome = VisitStatus.Completed });
            var cutoff = clock.Now.Date.AddYears(-1);
            await c.InsertAsync(new ExternalVisit { UserId = other.Id, VisitDate = cutoff.AddDays(-1), Outcome = VisitStatus.Completed });
            await c.InsertAsync(new ExternalVisit { UserId = other.Id, VisitDate = cutoff, Outcome = VisitStatus.Absent });
            var withExternal = await snapshots.ReadAvailableAsync(includeExternalVisits: true);
            var externalOnly = withExternal.Single(x => x.Snapshot.Year == externalOnlyMonth.Year && x.Snapshot.Month == externalOnlyMonth.Month);
            check(externalOnly.ExternalVisits == new ExternalVisitTotalsDto(1, 0, 0) && !externalOnly.Snapshot.HasVisits,
                "external statistics: a month with only external visits has no territorial productivity");
            var boundary = withExternal.Single(x => x.Snapshot.Year == cutoff.Year && x.Snapshot.Month == cutoff.Month);
            check(boundary.ExternalVisits == new ExternalVisitTotalsDto(0, 1, 0),
                "external statistics: keeps the date at the one-year cutoff and ignores older records");
            var externalStatistics = new StatisticsViewModel(snapshots, new StatisticsService(), clock);
            await externalStatistics.InitializeAsync(previous);
            externalStatistics.Category = "Visitas";
            externalStatistics.Period = 3;
            var chart = externalStatistics.Charts.Single(x => x.Title == "Visitas externas por mês");
            check(chart.Series.All(series => series.Points[^1].Value == 1) && externalStatistics.Summary.Contains("3 no total"),
                "external statistics: filters and chart count imported, manual and legacy outcomes in the active profile");
            check(externalStatistics.Charts.Single(x => x.Title == "Resultados mensais").Series[0].Points[^1].Value == 5 &&
                (await snapshots.ReadClosedAsync()).Single(x => x.Snapshot.Id == frozen.Id).ExternalVisits == null,
                "external statistics: leaves territorial counts and archived snapshots unchanged");
            await c.InsertAsync(new Patient { UserId = other.Id, Name = p.Name, BirthDate = p.BirthDate, Sexo = p.Sexo });
            var newFile=new VisitImportFile("other.xlsx","",other.Id,DataChangeTracker.SessionVersion,1,2,
                [Row(7,previous,VisitStatus.Completed,2)],[],[]);
            await importer.EvaluateAsync(newFile,new Dictionary<int,int>(),true,default);
            preserved=(await snapshots.ReadAvailableAsync()).Single(x=>x.Snapshot.Id==frozen.Id);
            check(preserved.Visits.Single(v=>v.CategoryKey=="total").Value==7&&preserved.VisitsUpdatedAfterClosing,
                "import consultation: late imports supplement immutable totals without subtracting deleted originals");
            check((await snapshots.ReadClosedAsync()).Single(x=>x.Snapshot.Id==frozen.Id).Visits.Single(v=>v.CategoryKey=="total").Value==5,
                "import consultation: supplementation never edits the archived total");
            await c.ExecuteAsync("UPDATE Visits SET Source='Manual' WHERE UserId=? AND ImportHistoryId>0",other.Id);
            preserved=(await snapshots.ReadAvailableAsync()).Single(x=>x.Snapshot.Id==frozen.Id);
            check(preserved.Visits.Single(v=>v.CategoryKey=="total").Value==7,
                "import consultation: later manual editing preserves import provenance for reconciliation");
        }
        finally { await c.CloseAsync(); }
    }
}
