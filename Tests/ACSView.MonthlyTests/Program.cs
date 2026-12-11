using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.Infrastructure.Services;
using ACS_View.Infrastructure.Data.Migrations;
using ACS_View.UseCases.Services;
using SQLite;
using System.Text.Json;
using ACS_View.Application.Security;

SQLitePCL.Batteries_V2.Init();
int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject(Func<Task> action,string name){try{await action();}catch{Check(true,name);return;}throw new Exception(name);}
var folder=Path.Combine(Path.GetTempPath(),"acs-monthly-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
var c=new SQLiteAsyncConnection(Path.Combine(folder,"synthetic.db"));
var db=new DatabaseService(c);await db.InitializeAsync();
var owner=new CurrentUserContext();
var account=new User{Username="Synthetic",Password=""};AccountSecurity.SetPassword(account,"Synthetic123!");await c.InsertAsync(account);owner.SetCurrentUser(account.Id);
var other=new User{Username="Other",Password=""};AccountSecurity.SetPassword(other,"Synthetic123!");await c.InsertAsync(other);
var clock=new Clock(new DateTime(2025,12,20,12,0,0));
var prefs=new Config();var metrics=new DashboardMetricsService(db,owner);
var service=new MonthlySnapshotService(db,owner,metrics,prefs,clock);
Check(await c.ExecuteScalarAsync<int>("PRAGMA user_version")==SchemaMigrator.CurrentVersion,"current incremental schema includes monthly snapshots");
await service.CheckpointAsync(true);
Check(await c.Table<MonthlySnapshot>().CountAsync()==1,"first use creates current provisional only");
Check((await service.ReadClosedAsync()).Count==0,"current month excluded from history");
var p=new Patient{Name="Synthetic",UserId=account.Id,Sexo="Feminino",BirthDate=new DateTime(2000,1,15),IsActive=true,HouseId=-1,FamilyId=-1};await c.InsertAsync(p);
var q=new Patient{Name="Unknown",UserId=account.Id,Sexo="invalid",BirthDate=clock.Now.AddYears(1),IsActive=true,HouseId=-1,FamilyId=-1};await c.InsertAsync(q);
Check((await c.Table<MonthlySnapshot>().FirstAsync()).DirtyVersion>0,"SQL invalidation is durable without event");
var before=(await c.Table<MonthlySnapshot>().FirstAsync()).CapturedAt;
await service.CheckpointAsync();
var current=await c.Table<MonthlySnapshot>().FirstAsync();
Check(current.DirtyVersion==current.CapturedVersion,"checkpoint persists revision");
var demos=await c.Table<MonthlyDemographicSnapshot>().ToListAsync();
Check(demos.Single(d=>d.DimensionKey=="Population").Value==2,"population total");
Check(demos.Where(d=>d.DimensionKey=="Sex").Sum(d=>d.Value)==2&&demos.Where(d=>d.DimensionKey=="AgeGroup").Sum(d=>d.Value)==2&&demos.Where(d=>d.DimensionKey=="AgeGroupBySex").Sum(d=>d.Value)==2,"demographic marginals reconcile");
Check(demos.Single(d=>d.DimensionKey=="AgeGroup"&&d.CategoryKey=="unknown").Value==1,"future date is unknown age");
Check(demos.Single(d=>d.DimensionKey=="AgeGroupBySex"&&d.CategoryKey=="20-29:female").Value==1,"joint age and sex");
var a=DashboardFilterKeys.CreateModified(DashboardFilterKeys.CreateCombination("ELDERLY","COND:Diabetes"),"Feminino",25,64);
var b=DashboardFilterKeys.CreateModified(DashboardFilterKeys.CreateCombination("COND:Diabetes","ELDERLY"),"feminino",25,64);
Check(MonthlySnapshotService.Canonical(a)==MonthlySnapshotService.Canonical(b),"semantic identity ignores order and case");
Check(MonthlySnapshotService.Canonical(a)!=MonthlySnapshotService.Canonical(DashboardFilterKeys.CreateModified(DashboardFilterKeys.CreateCombination("ELDERLY","COND:Diabetes"),"Feminino",26,64)),"filter change changes identity");
prefs.Value.RemovedGeneralRootFilterKeys.Add(DashboardFilterKeys.All);
prefs.Value.Combinations.Add(new(){IsHealth=false,FilterKeys=[DashboardFilterKeys.Elderly],SexModifier="Feminino",MinimumAgeModifier=60});
var resolved=await new DashboardMetricResolver(metrics).ResolveAsync(prefs.Value);
Check(!resolved.General.Any(m=>m.FilterKey=="ALL"),"removed metrics hidden");
Check(resolved.General.Any(m=>m.IsCombination&&m.Total==0),"modified zero-valued metric preserved");
await service.CheckpointAsync();
var stored=await c.Table<MonthlyMetricSnapshot>().ToListAsync();
Check(resolved.General.All(m=>stored.Any(v=>v.MetricKey==MonthlySnapshotService.Canonical(m.FilterKey)&&v.Value==m.Total)),"dashboard and snapshot share resolution");
// Event-time visits; duplicate care links and overlapping categories never multiply totals.
var v=new Visits{UserId=account.Id,PatientId=p.Id,VisitDate=new DateTime(2025,12,31,23,59,59),Date=new DateTime(2025,12,31),Status="Completed"};await c.InsertAsync(v);
await c.InsertAsync(new VisitCareLine{UserId=account.Id,VisitId=v.Id,CareLineType="Diabetes"});
await c.InsertAsync(new VisitCareLine{UserId=account.Id,VisitId=v.Id,CareLineType="Hypertension"});
await c.InsertAsync(new VisitCareLine{UserId=account.Id,VisitId=v.Id,CareLineType="Diabetes"});
await c.InsertAsync(new Visits{UserId=account.Id,PatientId=p.Id,VisitDate=new DateTime(2025,12,1),Status="Absent"});
await c.InsertAsync(new Visits{UserId=account.Id,PatientId=p.Id,VisitDate=new DateTime(2026,1,1),Status="Refused"});
VisitMonthlyOverviewDto overview=new();await c.RunInTransactionAsync(x=>overview=VisitMonthlyAggregation.Read(x,account.Id,new(2025,12,1)));
Check(overview.TotalVisits==2&&overview.CompletedVisits==1&&overview.AbsentVisits==1&&overview.RefusedVisits==0,"half-open event month and individual totals");
Check(overview.CareLines["Diabetes"]==1&&overview.CareLines["Hypertension"]==1,"overlapping care lines count separately");
clock.Now=new(2026,1,1,10,0,0);await service.CheckpointAsync(false);
Check((await service.ReadClosedAsync()).Count==0,"active session rollover defers definitive closure");
Check(await c.Table<MonthlySnapshot>().CountAsync()==2,"active rollover has separate month");
var closing=await service.CheckpointAsync(true);
Check(closing.PendingNotifications.Count==1,"year rollover closes prior month with pending notification");
var closed=(await service.ReadClosedAsync()).Single();
Check(closed.Snapshot.CapturedAt.Month==12&&closed.Snapshot.ClosedAt?.Month==1,"capture and closure dates separate");
Check(closed.Visits.Single(x=>x.CategoryKey=="Completed").Value==1,"closing consolidates event evidence");
var closedMetrics=closed.Metrics.Select(x=>(x.MetricKey,x.Value)).ToArray();
p.IsActive=false;await c.UpdateAsync(p);await service.CheckpointAsync();
Check((await service.ReadClosedAsync()).Single().Metrics.Select(x=>(x.MetricKey,x.Value)).SequenceEqual(closedMetrics),"closed population immutable after patient change");
await Reject(()=>c.ExecuteAsync("UPDATE MonthlyMetricSnapshot SET Value=999 WHERE SnapshotId=?",closed.Snapshot.Id),"database rejects closed metric edits");
await service.CheckpointAsync(true);Check(await c.Table<MonthlySnapshot>().CountAsync()==2,"closing idempotent");
await service.MarkNotificationShownAsync(closed.Snapshot.Id);await service.MarkViewedAsync(closed.Snapshot.Id);
Check((await service.CheckpointAsync(true)).PendingNotifications.Count==0,"notice shown once");
Check((await service.ReadClosedAsync()).Single().Snapshot.ViewedAt!=null,"viewed state persists");
owner.SetCurrentUser(other.Id);Check((await service.ReadClosedAsync()).Count==0,"profile isolation");
await service.MarkViewedAsync(closed.Snapshot.Id);owner.SetCurrentUser(account.Id);
await Reject(()=>c.InsertAsync(new MonthlyVisitSnapshot{UserId=other.Id,SnapshotId=closed.Snapshot.Id,CategoryKey="test"}),"dependent owner validation");
// Failed transaction retains the previous valid photograph.
await Reject(()=>c.RunInTransactionAsync(x=>{x.Execute("DELETE FROM MonthlySnapshot WHERE Id=?",closed.Snapshot.Id);throw new InvalidOperationException();}),"transaction failure");
Check((await service.ReadClosedAsync()).Count==1,"rollback preserves aggregates and children");
var stats=new StatisticsService();
Check(StatisticsService.Percent(1,0)==null&&StatisticsService.Variation(1,0)==null,"undefined rates not zero");
var moments=StatisticsService.Moments([0,10]);Check(moments.Mean==5&&moments.Deviation==5&&moments.Cv==100,"population standard deviation");
Check(StatisticsService.Moments([0,0]).Cv==null&&StatisticsService.Moments([1]).Deviation==null,"zero mean and insufficient months");
var result=stats.Calculate(await service.ReadClosedAsync(),new(new(2025,12,1),3,"Visitas"));
Check(result.AvailableMonths==1,"missing months excluded from averages");
Check(result.Charts[0].Series[0].Points[0].Value==null,"historical gap is null");
Check(result.Charts[0].Series.Single(x=>x.Name=="Recusadas").Points[^1].Value==0,"known zero remains zero");
// Export/remap includes all historical values and notice metadata.
ACS_View.Application.Backups.BackupDocument? document=null;
await c.RunInTransactionAsync(x=>document=UserBackupData.Extract(x,account.Id,"test",""));
Check(document!.Tables["MonthlySnapshot"].Count==2,"profile export includes snapshots");
Check(document.Tables["MonthlyMetricSnapshot"].Count>0,"profile export includes dependent values");
var old=JsonSerializer.Deserialize<ACS_View.Application.Backups.BackupDocument>(JsonSerializer.Serialize(document))!;
old.SchemaVersion=9;foreach(var table in new[]{"MonthlySnapshot","MonthlyMetricSnapshot","MonthlyVisitSnapshot","MonthlyDemographicSnapshot"})old.Tables.Remove(table);
UserBackupData.Validate(old);Check(old.Tables["MonthlySnapshot"].Count==0,"legacy backup accepts absent snapshot tables");
// Authenticated encrypted backup roundtrip and remapping on a database with colliding IDs.
using(var encrypted=new MemoryStream()) {
    await ACS_View.Application.Backups.BackupEncryptionService.EncryptAsync(document,encrypted,"SyntheticPass123!");encrypted.Position=0;
    var restored=await ACS_View.Application.Backups.BackupEncryptionService.DecryptAsync(encrypted,"SyntheticPass123!");
    var dest=new SQLiteAsyncConnection(Path.Combine(folder,"destination.db"));await new DatabaseService(dest).InitializeAsync();
    await dest.InsertAsync(new User{Username="Existing"});
    await dest.InsertAsync(new MonthlySnapshot{UserId=1,Year=2020,Month=1});
    int restoredOwner=0;await dest.RunInTransactionAsync(x=>restoredOwner=UserBackupData.Merge(x,restored,null,default));
    Check(restoredOwner!=account.Id,"restore remaps owner");
    var headers=await dest.Table<MonthlySnapshot>().Where(x=>x.UserId==restoredOwner).ToListAsync();
    var children=await dest.Table<MonthlyMetricSnapshot>().Where(x=>x.UserId==restoredOwner).ToListAsync();
    Check(headers.Count==2&&children.Count>0&&children.All(x=>headers.Any(h=>h.Id==x.SnapshotId)),"restore remaps SnapshotId and retains all children");
    Check(headers.Single(x=>x.Status==SnapshotStatus.Closed).NotificationShownAt!=null,"restore preserves notice state");
    Check(headers.Single(x=>x.Status==SnapshotStatus.Closed).ViewedAt!=null,"restore preserves viewed state");
    Check(await dest.Table<MonthlySnapshot>().Where(x=>x.UserId==1).CountAsync()==1,"restore preserves another profile");
    await dest.ExecuteAsync("DELETE FROM MonthlySnapshot WHERE UserId=?",restoredOwner);
    Check(await dest.Table<MonthlyMetricSnapshot>().Where(x=>x.UserId==restoredOwner).CountAsync()==0,"parent deletion cascades safely to closed children");
    await dest.CloseAsync();
}
// Genuine sequential use enforces the calendar window without deleting original events.
var retentionDb=new SQLiteAsyncConnection(Path.Combine(folder,"retention.db"));var retentionDatabase=new DatabaseService(retentionDb);await retentionDatabase.InitializeAsync();
var retentionUser=new User{Username="Retention"};await retentionDb.InsertAsync(retentionUser);var context=new CurrentUserContext();context.SetCurrentUser(retentionUser.Id);
var retentionClock=new Clock(new(2025,1,1));var retentionMetrics=new DashboardMetricsService(retentionDatabase,context);
var retentionService=new MonthlySnapshotService(retentionDatabase,context,retentionMetrics,new Config(),retentionClock);
for(var i=0;i<15;i++){retentionClock.Now=new DateTime(2025,1,1).AddMonths(i);await retentionService.CheckpointAsync(true);}
var retained=await retentionService.ReadClosedAsync();
Check(retained.Count==12,"twelve calendar months retained after continuous use");
Check(retained.Min(x=>new DateTime(x.Snapshot.Year,x.Snapshot.Month,1))==new DateTime(2025,3,1),"calendar floor follows current month");
Check(await retentionDb.Table<MonthlySnapshot>().CountAsync()==13,"twelve closed plus current provisional");
await retentionDb.CloseAsync();
// Forced mutation between count and persistence retries without mixing database revisions.
var oneShot=new MutatingMetrics(metrics,async()=>{await c.InsertAsync(new Patient{UserId=account.Id,Name="Concurrent",IsActive=true,Sexo="Masculino",BirthDate=new(1990,1,1)});});
var raceService=new MonthlySnapshotService(db,owner,oneShot,prefs,clock);
await c.ExecuteAsync("UPDATE MonthlySnapshot SET DirtyVersion=DirtyVersion+1 WHERE Status=0");
await raceService.CheckpointAsync();
var raceHeader=await c.Table<MonthlySnapshot>().Where(x=>x.Status==SnapshotStatus.Provisional).FirstAsync();
Check(raceHeader.DirtyVersion==raceHeader.CapturedVersion,"concurrent mutation is retried to consistent revision");
// An import can finish another write on every capture attempt.
var importWrites = 0;
var importingMetrics = new MutatingMetrics(metrics, async () =>
{
    await c.InsertAsync(new Patient { UserId = account.Id, Name = $"Import row {++importWrites}" });
}, repeat: true);
await c.ExecuteAsync("UPDATE MonthlySnapshot SET DirtyVersion=DirtyVersion+1 WHERE Id=?", raceHeader.Id);
await new MonthlySnapshotService(db, owner, importingMetrics, prefs, clock).CheckpointAsync();
var deferred = await c.FindAsync<MonthlySnapshot>(raceHeader.Id);
Check(importWrites >= 3 && deferred.CapturedVersion == raceHeader.CapturedVersion &&
    deferred.DirtyVersion != deferred.CapturedVersion, "continuous import defers capture without discarding the last revision");
await service.CheckpointAsync();
var refreshed = await c.FindAsync<MonthlySnapshot>(raceHeader.Id);
Check(refreshed.DirtyVersion == refreshed.CapturedVersion, "next checkpoint captures the finished import");
var switched=new MutatingMetrics(metrics,()=>{owner.SetCurrentUser(other.Id);DataChangeTracker.MarkSessionChanged();return Task.CompletedTask;});
await c.ExecuteAsync("UPDATE MonthlySnapshot SET DirtyVersion=DirtyVersion+1 WHERE Status=0");
await Reject(()=>new MonthlySnapshotService(db,owner,switched,prefs,clock).CheckpointAsync(),"profile switch cancels pending persistence");
owner.SetCurrentUser(account.Id);
// Transaction fault injection at the final write keeps a valid retry checkpoint.
var oldCurrent=await c.Table<MonthlySnapshot>().Where(x=>x.Status==SnapshotStatus.Provisional).FirstAsync();
await c.ExecuteAsync("UPDATE MonthlySnapshot SET DirtyVersion=DirtyVersion+1 WHERE Id=?",oldCurrent.Id);
await c.ExecuteAsync("CREATE TRIGGER SyntheticFailure BEFORE INSERT ON MonthlyDemographicSnapshot BEGIN SELECT RAISE(ABORT,'Synthetic failure'); END");
await Reject(()=>service.CheckpointAsync(),"failure during capture transaction");
var interruptedHeader=await c.FindAsync<MonthlySnapshot>(oldCurrent.Id);
Check(interruptedHeader.CapturedVersion==oldCurrent.CapturedVersion&&interruptedHeader.CapturedVersion!=interruptedHeader.DirtyVersion,"interruption retains last capture and durable pending revision");
await c.ExecuteAsync("DROP TRIGGER SyntheticFailure");await service.CheckpointAsync();
Check((await c.FindAsync<MonthlySnapshot>(oldCurrent.Id)).CapturedVersion==interruptedHeader.DirtyVersion,"restart retries pending capture");
var population=stats.Calculate(await service.ReadClosedAsync(),new(new(2025,12,1),3,"População"));
Check(population.Charts.Any(x=>x.Kind=="pyramid")&&population.Charts.Any(x=>x.Kind=="donut"),"population category creates demographic charts");
var health=stats.Calculate(await service.ReadClosedAsync(),new(new(2025,12,1),3,"Saúde"));
Check(health.Charts.Any(x=>x.Title=="Condições de saúde"),"dynamic health charts use historical metrics");
var invalid=JsonSerializer.Deserialize<ACS_View.Application.Backups.BackupDocument>(JsonSerializer.Serialize(document))!;
invalid.Tables["MonthlySnapshot"][0]["Month"]=JsonSerializer.SerializeToElement(13);
await Reject(()=>Task.Run(()=>UserBackupData.Validate(invalid)),"backup rejects invalid competence");
var duplicate=JsonSerializer.Deserialize<ACS_View.Application.Backups.BackupDocument>(JsonSerializer.Serialize(document))!;
duplicate.Tables["MonthlySnapshot"][1]["Year"]=duplicate.Tables["MonthlySnapshot"][0]["Year"];
duplicate.Tables["MonthlySnapshot"][1]["Month"]=duplicate.Tables["MonthlySnapshot"][0]["Month"];
await Reject(()=>Task.Run(()=>UserBackupData.Validate(duplicate)),"backup rejects duplicate competence");
// Calendar/reference-date calculations are independent of the date of consultation.
Check(await metrics.CountPatientsByFilterAsync(DashboardFilterKeys.Elderly,new DateTime(2050,1,1))>=await metrics.CountPatientsByFilterAsync(DashboardFilterKeys.Elderly,new DateTime(2020,1,1)),"filter accepts explicit temporal reference");
var leapDb=new SQLiteAsyncConnection(Path.Combine(folder,"leap.db"));var leapDatabase=new DatabaseService(leapDb);await leapDatabase.InitializeAsync();
var leapOwner=new User{Username="Leap"};await leapDb.InsertAsync(leapOwner);var leapContext=new CurrentUserContext();leapContext.SetCurrentUser(leapOwner.Id);
var leapClock=new Clock(new(2028,2,29,23,59,0));var leapService=new MonthlySnapshotService(leapDatabase,leapContext,new DashboardMetricsService(leapDatabase,leapContext),new Config(),leapClock);
await leapService.CheckpointAsync(true);leapClock.Now=new(2028,3,1);await leapService.CheckpointAsync(true);
Check((await leapService.ReadClosedAsync()).Single().Snapshot.Month==2,"leap February snapshot closes on March first");
await leapDb.CloseAsync();
// Capture throughput: synthetic aggregate SQL, no individual records in snapshots.
await c.RunInTransactionAsync(x=>{for(var i=0;i<1000;i++)x.Insert(new Patient{UserId=account.Id,Name="Synthetic "+i,IsActive=true,Sexo=i%2==0?"Masculino":"Feminino",BirthDate=new(1980+i%40,1,1)});});
var watch=System.Diagnostics.Stopwatch.StartNew();await service.CheckpointAsync();watch.Stop();
Console.WriteLine($"Synthetic capture 1000 additions: {watch.ElapsedMilliseconds} ms");
var demoCount=await c.Table<MonthlyDemographicSnapshot>().Where(x=>x.SnapshotId==oldCurrent.Id&&x.DimensionKey=="Population").FirstAsync();
Check(demoCount.Value>=1000,"SQL aggregation captures synthetic population at scale");
// XAML contract checks complement compilation; these are not device navigation tests.
var sourceRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
foreach(var file in new[]{"Views/MonthlyConsolidationPage.xaml","Views/StatisticsPage.xaml","Views/MonthlyConsolidationPopup.xaml","Views/StatisticsViews/PopulationStatisticsView.xaml","Views/StatisticsViews/HealthStatisticsView.xaml","Views/StatisticsViews/VisitStatisticsView.xaml"}) {
    var xml=System.Xml.Linq.XDocument.Load(Path.Combine(sourceRoot,file));
    Check(xml.Root!.Attribute(System.Xml.Linq.XName.Get("DataType","http://schemas.microsoft.com/winfx/2009/xaml"))!=null,"compiled XAML contract "+Path.GetFileName(file));
}
Check(File.ReadAllText(Path.Combine(sourceRoot,"Views/Profile.xaml")).Contains("OpenMonthlyConsolidations"),"Profile permanent entry contract");
Check(!File.ReadAllText(Path.Combine(sourceRoot,"Views/OverallView.xaml")).Contains("monthlyconsolidation",StringComparison.OrdinalIgnoreCase),"Overall has no direct consolidation entry");
Check(File.ReadAllText(Path.Combine(sourceRoot,"Views/VisitRecordsPage.xaml")).Contains("MonthSelectorView"),"visit records reuses monthly selector");
// ViewModel navigation, selection, category state, and out-of-order read completion.
var presentationStore=new HistoricalStore([closed]);var viewClock=new Clock(new(2026,1,10));
var monthlyVm=new ACS_View.ViewModels.MonthlyConsolidationViewModel(presentationStore,viewClock);
await monthlyVm.InitializeAsync(new(2025,12,1));
Check(monthlyVm.MonthTitle=="dezembro de 2025"&&monthlyVm.CanGoNextMonth,"popup competence allows navigation to current month");
for(var i=0;i<11;i++)await monthlyVm.PreviousMonthCommand.ExecuteAsync(null);
Check(!monthlyVm.CanGoPreviousMonth&&monthlyVm.MonthTitle=="janeiro de 2025","lower twelve-month boundary");
Check(monthlyVm.StatusText.Contains("sem dados"),"empty month state");
await monthlyVm.InitializeAsync();Check(monthlyVm.MonthTitle=="janeiro de 2026"&&!monthlyVm.CanGoNextMonth,"Profile defaults to current month and respects upper boundary");
await monthlyVm.InitializeAsync(new(2025,12,1));
var slow=new TaskCompletionSource<List<MonthlySnapshotDto>>();var fast=new TaskCompletionSource<List<MonthlySnapshotDto>>();var reads=0;
presentationStore.OnRead=()=>Interlocked.Increment(ref reads)==1?slow.Task:fast.Task;
var older=monthlyVm.PreviousMonthCommand.ExecuteAsync(null);var newer=monthlyVm.NextMonthCommand.ExecuteAsync(null);
fast.SetResult([closed]);await newer;slow.SetResult([]);await older;
Check(monthlyVm.General.Count==closed.Metrics.Count(m=>m.MetricGroup=="general"),"stale load cannot replace latest competence values");
Check(!monthlyVm.IsLoading,"latest load clears loading state");
await monthlyVm.StatisticsCommand.ExecuteAsync(null);Check(monthlyVm.NavigatedRoute=="statistics?month=2025-12","statistics navigation carries selected competence");
presentationStore.OnRead=null;
var statisticsVm=new ACS_View.ViewModels.StatisticsViewModel(presentationStore,stats,viewClock);await statisticsVm.InitializeAsync(new(2025,12,1));
Check(statisticsVm.ReferenceMonth=="2025-12"&&statisticsVm.Months.Count==13&&statisticsVm.Months.Contains("2026-01"),"statistics includes current month and twelve previous months");
statisticsVm.Period=3;Check(statisticsVm.Summary.Contains("/3"),"period filter rebuilds from historical counts");
var selectedOption=statisticsVm.MetricOptions.First(x=>x.Key!="");statisticsVm.Metric=selectedOption;
statisticsVm.Category="Saúde";Check(statisticsVm.Charts.Any(x=>x.Title=="Condições de saúde"),"health category is selected on demand");
statisticsVm.Category="Visitas";Check(statisticsVm.Charts.Any(x=>x.Kind=="heatmap"),"visit category exposes monthly heat map");
statisticsVm.Category="População";Check(statisticsVm.Metric?.Key==selectedOption.Key,"category switching retains metric selection");
// Real combined health filters, specific denominators, CID zero and later additions.
var healthDb=new SQLiteAsyncConnection(Path.Combine(folder,"health.db"));var healthDatabase=new DatabaseService(healthDb);await healthDatabase.InitializeAsync();
var healthOwner=new User{Username="Health"};await healthDb.InsertAsync(healthOwner);var healthContext=new CurrentUserContext();healthContext.SetCurrentUser(healthOwner.Id);
var healthClock=new Clock(new(2026,1,31));var healthConfig=new Config();
var diabetic=DashboardFilterKeys.ConditionPrefix+HealthConditionCatalog.Diabetes;var hypertensive=DashboardFilterKeys.ConditionPrefix+HealthConditionCatalog.Hipertensao;
healthConfig.Value.Combinations.Add(new(){IsHealth=true,FilterKeys=[diabetic,hypertensive],SexModifier="Feminino",MinimumAgeModifier=25,MaximumAgeModifier=64});
healthConfig.Value.HealthOrder.Add("CID:Z99");
await healthDb.InsertAsync(new ACS_View.Domain.Entities.Health.CidSubcategory{Code="Z99",Description="Synthetic CID",CategoryCode="Z99"});
for(var i=0;i<3;i++) {
    var person=new Patient{UserId=healthOwner.Id,Name="Synthetic Health "+i,IsActive=true,Sexo=i<2?"Feminino":"Masculino",BirthDate=new(1980+i,1,1)};await healthDb.InsertAsync(person);
    await healthDb.InsertAsync(new ACS_View.Domain.Entities.Health.PatientConditions{UserId=healthOwner.Id,PatientId=person.Id,Description=HealthConditionCatalog.Diabetes});
    if(i!=1)await healthDb.InsertAsync(new ACS_View.Domain.Entities.Health.PatientConditions{UserId=healthOwner.Id,PatientId=person.Id,Description=HealthConditionCatalog.Hipertensao});
}
var healthMetrics=new DashboardMetricsService(healthDatabase,healthContext);var healthService=new MonthlySnapshotService(healthDatabase,healthContext,healthMetrics,healthConfig,healthClock);await healthService.CheckpointAsync(true);
var key=MonthlySnapshotService.Canonical(DashboardFilterKeys.CreateModified(DashboardFilterKeys.CreateCombination(diabetic,hypertensive),"Feminino",25,64));
var combinedHealth=await healthDb.Table<MonthlyMetricSnapshot>().Where(x=>x.MetricKey==key).FirstAsync();
Check(combinedHealth.Value==1,"combined health metric uses intersection, never sum");
Check(combinedHealth.DisplayName.Contains("Feminino")&&combinedHealth.DisplayName.Contains("25 a 64"),"historical display distinguishes modified indicators");
Check(combinedHealth.Denominator==2,"modified health denominator is eligible female age population");
var zeroCid=await healthDb.Table<MonthlyMetricSnapshot>().Where(x=>x.MetricKey=="CID:Z99").FirstAsync();
Check(zeroCid.Value==0&&zeroCid.MetricName.Contains("Synthetic CID"),"configured zero CID retains catalog name");
healthClock.Now=new(2026,2,1);await healthService.CheckpointAsync(true);var frozenHealth=(await healthService.ReadClosedAsync()).Single();
healthConfig.Value.Combinations.Clear();healthConfig.Value.RemovedHealthRootFilterKeys.Add(diabetic);
await healthService.CheckpointAsync();
Check((await healthService.ReadClosedAsync()).Single().Metrics.Any(x=>x.MetricKey==key),"removing current combination preserves historical series");
healthConfig.Value.RemovedHealthRootFilterKeys.Remove(diabetic);
healthConfig.Value.Combinations.Add(new(){IsHealth=true,FilterKeys=[diabetic],SexModifier="Masculino"});await healthService.CheckpointAsync();
var newKey=MonthlySnapshotService.Canonical(DashboardFilterKeys.CreateModified(diabetic,"Masculino",null,null));
Check(await healthDb.Table<MonthlyMetricSnapshot>().Where(x=>x.MetricKey==newKey).CountAsync()==1,"new metric exists only in current capture");
Check(!frozenHealth.Metrics.Any(x=>x.MetricKey==newKey),"later metric has no fabricated retroactive value");
var healthChart=stats.Calculate([frozenHealth],new(new(2026,1,1),3,"Saúde",key));
Check(ACS_View.Controls.Charts.HistoricalChartLayout.PointText(healthChart.Charts[0],0,0).Contains("50% de 2"),"health percentage uses captured specific denominator");
var modifiedCid=DashboardFilterKeys.CreateModified("CID:Z99","Feminino",25,null);
healthConfig.Value.HealthOrder.Add(modifiedCid);
healthConfig.Value.Combinations.Add(new(){IsHealth=true,FilterKeys=["CID:Z99"],SexModifier="Feminino",MinimumAgeModifier=25});
var cidResolved=await new DashboardMetricResolver(healthMetrics).ResolveAsync(healthConfig.Value,healthClock.Now);
Check(cidResolved.Health.Single(x=>x.FilterKey==modifiedCid).IsCombination,"modified zero CID remains a derived metric after restore");
Check(!cidResolved.Health.Single(x=>x.FilterKey==modifiedCid).Name.Contains("||"),"CID modifiers never appear as a raw display name");
await healthDb.CloseAsync();
// Conservative backwards-clock protection.
clock.Now=new(2025,12,10);await Reject(()=>service.CheckpointAsync(true),"backwards clock protected");
clock.Now=new(2026,4,1);await service.CheckpointAsync(true);
Check((await c.Table<MonthlySnapshot>().Where(x=>x.Year==2026&&x.Month==4).FirstAsync()).RetentionBlocked,"forward clock jump blocks destructive retention");
Check(!(await service.ReadClosedAsync()).Any(h=>h.Snapshot.Month==2),"unused months have no invented population");
// Leap month boundaries and concurrent idempotency.
Check(new DateTime(2028,2,1).AddMonths(1)==new DateTime(2028,3,1),"leap February calendar bounds");
await Task.WhenAll(Enumerable.Range(0,4).Select(_=>service.CheckpointAsync(true)));
Check(await c.Table<MonthlySnapshot>().Where(x=>x.Year==2026&&x.Month==4).CountAsync()==1,"concurrent checkpoint uniqueness");
await MonthlyConsultationTests.Run(Check,folder);
ChartInteractionTests.Run(Check,sourceRoot);
await HealthStatisticsSelectionTests.Run(Check);
var captureStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseCapture = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var nextCapture = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var coordinatorCalls = 0;
var progressStore = new HistoricalStore([])
{
    OnCheckpoint = async token =>
    {
        if (Interlocked.Increment(ref coordinatorCalls) == 1)
        {
            captureStarted.SetResult(token);
            await releaseCapture.Task;
            return;
        }
        nextCapture.TrySetResult();
    }
};
new MonthlySnapshotCoordinator(progressStore, owner).Start();
DataChangeTracker.MarkPatientsChanged();
var activeCaptureToken = await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
DataChangeTracker.MarkPatientsChanged();
Check(!activeCaptureToken.IsCancellationRequested, "another imported patient does not cancel an active monthly capture");
releaseCapture.SetResult();
await nextCapture.Task.WaitAsync(TimeSpan.FromSeconds(5));
Check(coordinatorCalls == 2, "another imported patient schedules a follow-up capture");
Console.WriteLine($"{checks} monthly checks passed");
await c.CloseAsync();
sealed class Clock(DateTime now):TimeProvider {public DateTime Now=now;public override DateTimeOffset GetUtcNow()=>new(DateTime.SpecifyKind(Now,DateTimeKind.Utc));public override TimeZoneInfo LocalTimeZone=>TimeZoneInfo.Utc;}
sealed class Config:IDashboardMetricPreferencesService {public DashboardMetricPreferencesDto Value=new();public Task<DashboardMetricPreferencesDto> GetAsync()=>Task.FromResult(Value);public Task SaveAsync(DashboardMetricPreferencesDto p){Value=p;return Task.CompletedTask;}}

sealed class MutatingMetrics(IDashboardMetricsService inner,Func<Task> mutation,bool repeat=false):IDashboardMetricsService {
    private bool pending=true;
    public async Task<DashboardMetricsDto> GetMetricsAsync(DateTime? date=null){var result=await inner.GetMetricsAsync(date);if(pending||repeat){pending=false;await mutation();}return result;}
    public Task<int> CountPatientsByFilterAsync(string key,DateTime? date=null)=>inner.CountPatientsByFilterAsync(key,date);
    public Task<List<DashboardCidsDTO>> GetCidMetricsAsync(IEnumerable<string>? codes=null)=>inner.GetCidMetricsAsync(codes);
    public Task<List<ConditionsDTO>> GetConditionsAsync()=>inner.GetConditionsAsync();
}
