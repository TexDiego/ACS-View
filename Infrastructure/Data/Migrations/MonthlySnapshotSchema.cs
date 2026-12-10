using ACS_View.Domain.Entities;
using SQLite;
namespace ACS_View.Infrastructure.Data.Migrations;
internal static class MonthlySnapshotSchema
{
    internal static readonly string[] Children = ["MonthlyMetricSnapshot", "MonthlyVisitSnapshot", "MonthlyDemographicSnapshot"];
    internal static void Create(SQLiteConnection c)
    {
        c.CreateTable<MonthlySnapshot>();
        c.Execute("CREATE UNIQUE INDEX IF NOT EXISTS UX_MonthlySnapshot_Month ON MonthlySnapshot(UserId,Year,Month)");
        c.Execute("CREATE UNIQUE INDEX IF NOT EXISTS UX_MonthlySnapshot_Owner ON MonthlySnapshot(Id,UserId)");
        c.Execute("CREATE TABLE IF NOT EXISTS MonthlyMetricSnapshot (Id INTEGER PRIMARY KEY AUTOINCREMENT,UserId INTEGER NOT NULL,SnapshotId INTEGER NOT NULL,MetricKey TEXT NOT NULL,MetricName TEXT NOT NULL,MetricSummary TEXT NOT NULL DEFAULT '',MetricGroup TEXT NOT NULL,DisplayOrder INTEGER NOT NULL,Value INTEGER,Denominator INTEGER,FOREIGN KEY(SnapshotId,UserId) REFERENCES MonthlySnapshot(Id,UserId) ON DELETE CASCADE)");
        c.Execute("CREATE TABLE IF NOT EXISTS MonthlyVisitSnapshot (Id INTEGER PRIMARY KEY AUTOINCREMENT,UserId INTEGER NOT NULL,SnapshotId INTEGER NOT NULL,CategoryKey TEXT NOT NULL,Value INTEGER NOT NULL,FOREIGN KEY(SnapshotId,UserId) REFERENCES MonthlySnapshot(Id,UserId) ON DELETE CASCADE)");
        c.Execute("CREATE TABLE IF NOT EXISTS MonthlyDemographicSnapshot (Id INTEGER PRIMARY KEY AUTOINCREMENT,UserId INTEGER NOT NULL,SnapshotId INTEGER NOT NULL,DimensionKey TEXT NOT NULL,CategoryKey TEXT NOT NULL,Value INTEGER NOT NULL,FOREIGN KEY(SnapshotId,UserId) REFERENCES MonthlySnapshot(Id,UserId) ON DELETE CASCADE)");
        c.Execute("CREATE UNIQUE INDEX IF NOT EXISTS UX_MonthlyMetric ON MonthlyMetricSnapshot(SnapshotId,MetricGroup,MetricKey)");
        c.Execute("CREATE UNIQUE INDEX IF NOT EXISTS UX_MonthlyVisit ON MonthlyVisitSnapshot(SnapshotId,CategoryKey)");
        c.Execute("CREATE UNIQUE INDEX IF NOT EXISTS UX_MonthlyDemographic ON MonthlyDemographicSnapshot(SnapshotId,DimensionKey,CategoryKey)");
        foreach (var table in Children)
        {
            c.Execute($"CREATE TRIGGER IF NOT EXISTS {table}_Immutable_Insert BEFORE INSERT ON {table} WHEN EXISTS(SELECT 1 FROM MonthlySnapshot WHERE Id=NEW.SnapshotId AND Status=1) BEGIN SELECT RAISE(ABORT,'Snapshot immutable'); END");
            c.Execute($"CREATE TRIGGER IF NOT EXISTS {table}_Immutable_Delete BEFORE DELETE ON {table} WHEN EXISTS(SELECT 1 FROM MonthlySnapshot WHERE Id=OLD.SnapshotId AND Status=1) BEGIN SELECT RAISE(ABORT,'Snapshot immutable'); END");
            c.Execute($"CREATE TRIGGER IF NOT EXISTS {table}_Owner_Insert BEFORE INSERT ON {table} WHEN NOT EXISTS(SELECT 1 FROM MonthlySnapshot WHERE Id=NEW.SnapshotId AND UserId=NEW.UserId) BEGIN SELECT RAISE(ABORT,'Snapshot owner mismatch'); END");
            c.Execute($"CREATE TRIGGER IF NOT EXISTS {table}_Immutable_Update BEFORE UPDATE ON {table} WHEN EXISTS(SELECT 1 FROM MonthlySnapshot WHERE Id=OLD.SnapshotId AND (Status=1 OR UserId<>NEW.UserId OR Id<>NEW.SnapshotId)) BEGIN SELECT RAISE(ABORT,'Snapshot immutable'); END");
        }
        c.Execute("CREATE TRIGGER IF NOT EXISTS MonthlySnapshot_Immutable BEFORE UPDATE OF UserId,Year,Month,CapturedAt,ClosedAt,Status,SchemaVersion,HasPopulation,HasVisits,IsPartial,Origin,DirtyVersion,CapturedVersion,PreferencesFingerprint ON MonthlySnapshot WHEN OLD.Status=1 BEGIN SELECT RAISE(ABORT,'Snapshot immutable'); END");
        c.Execute("CREATE TRIGGER IF NOT EXISTS MonthlySnapshot_ValidMonth BEFORE INSERT ON MonthlySnapshot WHEN NEW.Month<1 OR NEW.Month>12 OR NEW.Year<1 OR NEW.Year>9998 OR NEW.UserId<=0 BEGIN SELECT RAISE(ABORT,'Invalid snapshot month or owner'); END");
        c.Execute("CREATE TRIGGER IF NOT EXISTS MonthlySnapshot_Delete AFTER DELETE ON MonthlySnapshot BEGIN DELETE FROM MonthlyMetricSnapshot WHERE SnapshotId=OLD.Id; DELETE FROM MonthlyVisitSnapshot WHERE SnapshotId=OLD.Id; DELETE FROM MonthlyDemographicSnapshot WHERE SnapshotId=OLD.Id; END");
        // Invalidation survives interruption and covers imports and all SQL writers.
        foreach (var table in new[]{"Patient","House","FamilyRecord","FamilyMember","PatientConditions","PatientCID","PatientBolsaFamilia","PatientInsulinDependency","PatientPregnancy","PatientVaccineDose","Vaccines","Visits","VisitCareLine","PatientInfectiousFollowUp"})
            foreach (var op in new[]{"INSERT","UPDATE","DELETE"})
            {
                var row = op=="DELETE" ? "OLD" : "NEW";
                c.Execute($"CREATE TRIGGER IF NOT EXISTS MonthlyDirty_{table}_{op} AFTER {op} ON {table} BEGIN UPDATE MonthlySnapshot SET DirtyVersion=DirtyVersion+1 WHERE UserId={row}.UserId AND Status=0; END");
            }
    }
}
