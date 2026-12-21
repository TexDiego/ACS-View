using ACS_View.Domain.ValueObjects;
using SQLite;

namespace ACS_View.Infrastructure.Data.Migrations;

internal static class ExternalVisitRetention
{
    internal static void Purge(SQLiteConnection connection, int owner, DateTime referenceDate)
    {
        var cutoff = VisitHistoryPeriod.Start(referenceDate);
        connection.Execute("DELETE FROM ExternalVisit WHERE UserId=? AND VisitDate<?", owner, cutoff);
        connection.Execute("""
            DELETE FROM VisitCareLine WHERE UserId=? AND VisitId IN (
                SELECT Id FROM Visits WHERE UserId=? AND PatientId=0 AND ExternalIdentityKey IS NOT NULL AND VisitDate<?
            )
            """, owner, owner, cutoff);
        connection.Execute("""
            DELETE FROM Visits WHERE UserId=? AND PatientId=0 AND ExternalIdentityKey IS NOT NULL AND VisitDate<?
            """, owner, cutoff);
    }
}
