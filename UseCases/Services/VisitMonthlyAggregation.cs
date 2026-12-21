using ACS_View.Application.DTOs;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using SQLite;
namespace ACS_View.UseCases.Services;

internal static class VisitMonthlyAggregation
{
    internal sealed class CountRow { public string Category { get; set; } = ""; public int Value { get; set; } }
    internal static VisitMonthlyOverviewDto Read(SQLiteConnection c, int userId, DateTime month, DateTime? importedAfter = null)
    {
        var start = new DateTime(month.Year, month.Month, 1); var end = start.AddMonths(1);
        object[] range = [userId,start,end,importedAfter.HasValue?importedAfter.Value:null!,importedAfter.HasValue?importedAfter.Value:null!];
        object[] completedRange = [..range,nameof(VisitStatus.Completed)];
        var statuses = c.Query<CountRow>("SELECT Status AS Category, COUNT(*) AS Value FROM Visits WHERE UserId=? AND PatientId>0 AND NOT (COALESCE(Source,'')='Imported' AND COALESCE(TerritoryAtVisit,0)<>0) AND VisitDate>=? AND VisitDate<? AND (? IS NULL OR ((Source='Imported' OR COALESCE(ImportHistoryId,0)>0) AND CreatedAt>?)) GROUP BY Status", range).ToDictionary(x => x.Category, x => x.Value);
        var lines = c.Query<CountRow>("SELECT vc.CareLineType AS Category, COUNT(DISTINCT v.Id) AS Value FROM Visits v JOIN VisitCareLine vc ON vc.VisitId=v.Id AND vc.UserId=v.UserId WHERE v.UserId=? AND v.PatientId>0 AND NOT (COALESCE(v.Source,'')='Imported' AND COALESCE(v.TerritoryAtVisit,0)<>0) AND v.VisitDate>=? AND v.VisitDate<? AND (? IS NULL OR ((v.Source='Imported' OR COALESCE(v.ImportHistoryId,0)>0) AND v.CreatedAt>?)) AND v.Status=? GROUP BY vc.CareLineType", completedRange).ToDictionary(x => x.Category, x => x.Value);
        foreach (var line in Enum.GetNames<VisitCareLineType>()) lines.TryAdd(line, 0);
        // Existing overview cards historically include attempts. Preserve those fields;
        // the explicit CareLines map is completed evidence for monthly snapshots.
        var attempts = c.Query<CountRow>("SELECT vc.CareLineType AS Category, COUNT(DISTINCT v.Id) AS Value FROM Visits v JOIN VisitCareLine vc ON vc.VisitId=v.Id AND vc.UserId=v.UserId WHERE v.UserId=? AND v.PatientId>0 AND NOT (COALESCE(v.Source,'')='Imported' AND COALESCE(v.TerritoryAtVisit,0)<>0) AND v.VisitDate>=? AND v.VisitDate<? AND (? IS NULL OR ((v.Source='Imported' OR COALESCE(v.ImportHistoryId,0)>0) AND v.CreatedAt>?)) GROUP BY vc.CareLineType", range).ToDictionary(x => x.Category, x => x.Value);
        var visitsBySex = c.Query<CountRow>("""
            SELECT CASE LOWER(TRIM(p.Sexo))
                       WHEN 'feminino' THEN 'female'
                       WHEN 'masculino' THEN 'male'
                       WHEN 'indeterminado' THEN 'indeterminate'
                       ELSE 'unknown'
                   END AS Category, COUNT(*) AS Value
            FROM Visits v LEFT JOIN Patient p ON p.Id=v.PatientId AND p.UserId=v.UserId
            WHERE v.UserId=? AND v.PatientId>0 AND NOT (COALESCE(v.Source,'')='Imported' AND COALESCE(v.TerritoryAtVisit,0)<>0) AND v.VisitDate>=? AND v.VisitDate<? AND (? IS NULL OR ((v.Source='Imported' OR COALESCE(v.ImportHistoryId,0)>0) AND v.CreatedAt>?))
            GROUP BY Category
            """, range).ToDictionary(x => x.Category, x => x.Value);
        foreach (var sex in new[] { "female", "male", "indeterminate", "unknown" })
            visitsBySex.TryAdd(sex, 0);

        return new()
        {
            VisitsBySex = visitsBySex,
            TotalVisits = statuses.Values.Sum(),
            CompletedVisits = statuses.GetValueOrDefault("Completed"),
            AbsentVisits = statuses.GetValueOrDefault("Absent"),
            RefusedVisits = statuses.GetValueOrDefault("Refused"),
            ChildVisits = attempts.GetValueOrDefault("Child"),
            PregnancyPostpartumVisits = attempts.GetValueOrDefault("Pregnancy") + attempts.GetValueOrDefault("Postpartum"),
            HypertensionVisits = attempts.GetValueOrDefault("Hypertension"),
            DiabetesVisits = attempts.GetValueOrDefault("Diabetes"),
            ElderlyVisits = attempts.GetValueOrDefault("Elderly"),
            BenefitVisits = attempts.GetValueOrDefault("BolsaFamilia") + attempts.GetValueOrDefault("Bpc"),
            CareLines = lines,
            OtherVisits = statuses.Where(x => x.Key is not ("Completed" or "Absent" or "Refused")).Sum(x => x.Value),
            UnclassifiedVisits = c.ExecuteScalar<int>("SELECT COUNT(*) FROM Visits v WHERE v.UserId=? AND v.PatientId>0 AND NOT (COALESCE(v.Source,'')='Imported' AND COALESCE(v.TerritoryAtVisit,0)<>0) AND v.VisitDate>=? AND v.VisitDate<? AND (? IS NULL OR ((v.Source='Imported' OR COALESCE(v.ImportHistoryId,0)>0) AND v.CreatedAt>?)) AND v.Status=? AND NOT EXISTS(SELECT 1 FROM VisitCareLine vc WHERE vc.VisitId=v.Id AND vc.UserId=v.UserId)", completedRange)
        };
    }
    internal static ExternalVisitTotalsDto? ReadExternal(SQLiteConnection connection, int userId, DateTime month, DateTime today)
    {
        var cutoff = VisitHistoryPeriod.Start(today);
        var start = month > cutoff ? month : cutoff;
        var nextMonth = month.AddMonths(1);
        var tomorrow = today.AddDays(1);
        var end = nextMonth < tomorrow ? nextMonth : tomorrow;
        if (start >= end) return null;

        var counts = connection.Query<CountRow>("""
            SELECT Category, SUM(Value) AS Value FROM (
                SELECT CASE Outcome WHEN ? THEN 'Completed' WHEN ? THEN 'Absent' WHEN ? THEN 'Refused' END AS Category,
                       COUNT(*) AS Value
                FROM ExternalVisit
                WHERE UserId=? AND VisitDate>=? AND VisitDate<?
                GROUP BY Outcome
                UNION ALL
                SELECT Status AS Category, COUNT(*) AS Value
                FROM Visits
                WHERE UserId=? AND PatientId=0 AND ExternalIdentityKey IS NOT NULL AND VisitDate>=? AND VisitDate<?
                GROUP BY Status
            ) WHERE Category IN ('Completed','Absent','Refused')
            GROUP BY Category
            """, VisitStatus.Completed, VisitStatus.Absent, VisitStatus.Refused, userId, start, end, userId, start, end)
            .ToDictionary(row => row.Category, row => row.Value);
        return new(counts.GetValueOrDefault("Completed"), counts.GetValueOrDefault("Absent"), counts.GetValueOrDefault("Refused"));
    }

    internal static Dictionary<string, int> Values(VisitMonthlyOverviewDto v)
    {
        var result = new Dictionary<string, int> { ["total"] = v.TotalVisits, ["Completed"] = v.CompletedVisits, ["Absent"] = v.AbsentVisits, ["Refused"] = v.RefusedVisits, ["other"] = v.OtherVisits, ["unclassified"] = v.UnclassifiedVisits };
        foreach (var (key, value) in v.CareLines) result["line:" + key] = value;
        foreach (var (key, value) in v.VisitsBySex) result["sex:" + key] = value;
        return result;
    }
}
