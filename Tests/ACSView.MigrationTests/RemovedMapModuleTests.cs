using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Infrastructure.Data.Migrations;
using ACS_View.UseCases.Services;
using SQLite;

internal static class RemovedMapModuleTests
{
    internal static async Task Run(Action<bool,string> check)
    {
        var directory=Path.Combine(Path.GetTempPath(),"acs-module-removal-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        var path=Path.Combine(directory,"health_app.db");var c=new SQLiteAsyncConnection(path);
        await new DatabaseService(c).InitializeAsync();
        check(await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='VisitRoute'")==0,"Module removal: clean installs never create route tables");
        var owner=new User{Username="removal-owner"};var other=new User{Username="removal-other"};await c.InsertAsync(owner);await c.InsertAsync(other);
        var house=new House{UserId=owner.Id,Rua="Synthetic street",NumeroCasa="12",SetorCensitario="MANUAL-01",NumeroQuadra="007"};await c.InsertAsync(house);
        var patient=new Patient{UserId=owner.Id,Name="Synthetic patient",HouseId=house.CasaId};await c.InsertAsync(patient);
        var visit=new Visits{UserId=owner.Id,PatientId=patient.Id,HouseId=house.CasaId,Status="Completed",VisitDate=DateTime.Today,Date=DateTime.Today};await c.InsertAsync(visit);
        var otherHouse=new House{UserId=other.Id,Rua="Other profile",NumeroCasa="3"};await c.InsertAsync(otherHouse);
        var snapshot=new MonthlySnapshot{UserId=owner.Id,Year=2026,Month=1,CapturedAt=DateTime.Today,ClosedAt=DateTime.Today,Status=SnapshotStatus.Closed};await c.InsertAsync(snapshot);
        await c.RunInTransactionAsync(db=>{
            foreach(var table in RemovedMapModule.Tables){db.Execute($"CREATE TABLE {SchemaMigrator.Quote(table)}(Id INTEGER PRIMARY KEY,UserId INTEGER NOT NULL)");db.Execute($"INSERT INTO {SchemaMigrator.Quote(table)} VALUES(1,?)",owner.Id);}
            db.Execute("CREATE TRIGGER TerritoryHouse_Update AFTER UPDATE ON House BEGIN SELECT RAISE(ABORT,'Retired trigger'); END");
            db.Execute("CREATE TRIGGER MonthlyTerritoryParent_Delete AFTER DELETE ON MonthlySnapshot BEGIN DELETE FROM MonthlyTerritoryMetric WHERE UserId=OLD.UserId; END");
            db.Execute("CREATE TRIGGER ExistingManualControl AFTER UPDATE ON House BEGIN SELECT 1; END");
            db.Execute("DROP TABLE ExternalVisit");
            db.Execute("ALTER TABLE Visits DROP COLUMN ExternalName");
            db.Execute("ALTER TABLE Visits DROP COLUMN ExternalIdentityKey");
            db.Execute("DELETE FROM SchemaPreservation WHERE MigrationVersion>12");
            db.Execute("DELETE FROM SchemaMigration WHERE Version>12");
            db.Execute("PRAGMA user_version=12");
        });
        var failed=new SchemaMigrator(c){BeforeValidation=v=>{if(v==13)throw new InvalidOperationException("Synthetic cleanup failure");}};
        try{await failed.RunAsync();check(false,"Module removal: injected failure rolls back");}catch(InvalidOperationException){check(await c.ExecuteScalarAsync<int>("PRAGMA user_version")==12&&await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM VisitRoute")==1,"Module removal: injected failure preserves old tables and version");}
        var migrator=new SchemaMigrator(c);await migrator.RunAsync();
        check(migrator.BackupPath!=null&&File.Exists(migrator.BackupPath),"Module removal: upgrade creates a recovery snapshot");
        using(var saved=new SQLiteConnection(migrator.BackupPath!,SQLiteOpenFlags.ReadOnly))check(saved.ExecuteScalar<int>("SELECT COUNT(*) FROM VisitRoute")==1,"Module removal: recovery snapshot retains removed data");
        foreach(var table in RemovedMapModule.Tables)check(await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=?",table)==0,"Module removal: table retired: "+table);
        check(await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND name IN ('TerritoryHouse_Update','MonthlyTerritoryParent_Delete')")==0,"Module removal: cross-table triggers are removed");
        check(await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND name='ExistingManualControl'")==1,"Module removal: unrelated triggers remain");
        var kept=await c.Table<House>().FirstAsync(h=>h.CasaId==house.CasaId);
        check(kept.SetorCensitario=="MANUAL-01"&&kept.NumeroQuadra=="007"&&await c.Table<Patient>().CountAsync()==1&&await c.Table<Visits>().CountAsync()==1,"Module removal: manual classification, patients and official visits survive");
        check((await c.Table<MonthlySnapshot>().FirstAsync(s=>s.Id==snapshot.Id)).Status==SnapshotStatus.Closed&&await c.Table<House>().CountAsync(h=>h.UserId==other.Id)==1,"Module removal: closed monthly history and another profile survive");
        kept.Rua="Updated normally";await c.UpdateAsync(kept);check(true,"Module removal: residence editing works after trigger removal");
        await migrator.RunAsync();check(await c.ExecuteScalarAsync<int>("PRAGMA user_version")==SchemaMigrator.CurrentVersion,"Module removal: upgrade is idempotent");
        Directory.CreateDirectory(Path.Combine(directory,"TerritoryPackages","nested"));await File.WriteAllTextAsync(Path.Combine(directory,"TerritoryPackages","nested","public.json"),"{}");await File.WriteAllTextAsync(Path.Combine(directory,"TerritoryReference.db"),"public");
        await File.WriteAllTextAsync(Path.Combine(directory,"unrelated.acs"),"preserve");RemovedMapModule.RemovePublicFiles(directory);
        check(!Directory.Exists(Path.Combine(directory,"TerritoryPackages"))&&!File.Exists(Path.Combine(directory,"TerritoryReference.db"))&&File.Exists(path)&&File.Exists(Path.Combine(directory,"unrelated.acs")),"Module removal: only public module files are deleted");
        await c.CloseAsync();
    }
}
