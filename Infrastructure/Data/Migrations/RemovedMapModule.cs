using SQLite;

namespace ACS_View.Infrastructure.Data.Migrations;

// Compatibility cleanup only. The map module is no longer installed or registered.
internal static class RemovedMapModule
{
    internal static readonly string[] Tables = ["TerritoryProfileSettings", "ResidenceTerritory", "OperationalTerritoryLink", "TerritoryWorkItem", "TerritoryEntityIdentity", "VisitRoute", "VisitRouteStop", "VisitRouteStopPatient", "VisitRouteSegment", "VisitRouteRevision", "MonthlyTerritoryMetric"];
    private static readonly HashSet<string> CrossTableTriggers = ["TerritoryHouse_Insert", "TerritoryHouse_Update", "TerritoryHouse_Delete", "TerritoryPatient_Delete", "TerritoryVisit_Delete", "TerritoryIdentity_HouseInsert", "TerritoryIdentity_PatientInsert", "TerritoryProfile_UserInsert", "MonthlyTerritoryParent_Delete"];
    private sealed class Trigger { public string Name {get;set;}=""; public string OwnerTable {get;set;}=""; }

    internal static void RemoveSchema(SQLiteConnection connection)
    {
        foreach(var trigger in connection.Query<Trigger>("SELECT name AS Name,tbl_name AS OwnerTable FROM sqlite_master WHERE type='trigger'"))
            if(Tables.Contains(trigger.OwnerTable)||CrossTableTriggers.Contains(trigger.Name)||trigger.Name.StartsWith("TerritoryDirty_",StringComparison.Ordinal))
                connection.Execute($"DROP TRIGGER {SchemaMigrator.Quote(trigger.Name)}");
        foreach(var table in Tables.Reverse())connection.Execute($"DROP TABLE IF EXISTS {SchemaMigrator.Quote(table)}");
    }

    internal static void RemovePublicFiles(string directory)
    {
        var root=Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        foreach(var name in new[]{"TerritoryReference.db","TerritoryReference.db-wal","TerritoryReference.db-shm","TerritoryReference.db-journal","TerritoryPackages","TerritoryCatalogs"})
        {
            var path=Path.GetFullPath(Path.Combine(root,name));
            if(!path.StartsWith(root,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))continue;
            try {DeleteOwnedPath(path);}
            catch(IOException) { /* Locked public files will be retried at the next startup. */ }
            catch(UnauthorizedAccessException) { /* Do not block access to clinical records. */ }
        }
    }
    private static void DeleteOwnedPath(string path)
    {
        if(!File.Exists(path)&&!Directory.Exists(path))return;
        var attributes=File.GetAttributes(path);
        if((attributes&FileAttributes.ReparsePoint)!=0)return;
        if((attributes&FileAttributes.Directory)==0){File.Delete(path);return;}
        foreach(var child in Directory.EnumerateFileSystemEntries(path))DeleteOwnedPath(child);
        Directory.Delete(path,false);
    }
}
