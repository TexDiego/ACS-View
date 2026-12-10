using ACS_View.Application.Querying;
using ACS_View.Domain.Entities;
using SQLite;
namespace ACS_View.UseCases.Services;

internal static class MonthlyDemographicAggregation
{
    internal sealed class OccupancyRow {public string Category {get;set;}="";public int Value {get;set;}}
    internal sealed class Row { public string Sex { get; set; } = "unknown"; public string Age { get; set; } = "unknown"; public int Value { get; set; } }
    public static readonly string[] Ages = ["0", "1-4", "5-9", "10-19", "20-29", "30-39", "40-49", "50-59", "60-69", "70-79", "80+", "unknown"];
    internal static List<MonthlyDemographicSnapshot> Read(SQLiteConnection c, int userId, DateTime date)
    {
        var birth = PatientFilterSqlBuilder.PatientBirthDateSql;
        var rows = c.Query<Row>($"""
            WITH ages AS (SELECT CASE WHEN Sexo='Feminino' COLLATE NOCASE THEN 'female' WHEN Sexo='Masculino' COLLATE NOCASE THEN 'male' WHEN Sexo='Indeterminado' COLLATE NOCASE THEN 'indeterminate' ELSE 'unknown' END AS Sex,
            CASE WHEN {birth} IS NULL OR {birth} > date(?) OR {birth} < '0001-01-02' THEN NULL
            ELSE CAST(strftime('%Y',?)-strftime('%Y',{birth}) AS INTEGER) - (strftime('%m-%d',?) < strftime('%m-%d',{birth})) END AS Years
            FROM Patient p WHERE p.UserId=? AND COALESCE(p.IsActive,1)=1 AND p.TerritoryStatus=0)
            SELECT Sex, CASE WHEN Years IS NULL THEN 'unknown' WHEN Years<1 THEN '0' WHEN Years<5 THEN '1-4' WHEN Years<10 THEN '5-9' WHEN Years<20 THEN '10-19' WHEN Years<30 THEN '20-29' WHEN Years<40 THEN '30-39' WHEN Years<50 THEN '40-49' WHEN Years<60 THEN '50-59' WHEN Years<70 THEN '60-69' WHEN Years<80 THEN '70-79' ELSE '80+' END AS Age, COUNT(*) AS Value FROM ages GROUP BY Sex,Age
            """, date.ToString("yyyy-MM-dd"), date.ToString("yyyy-MM-dd"), date.ToString("yyyy-MM-dd"), userId);
        var result = new List<MonthlyDemographicSnapshot>();
        void Add(string dim, string key, int value) => result.Add(new() { UserId = userId, DimensionKey = dim, CategoryKey = key, Value = value });
        Add("Population", "total", rows.Sum(x => x.Value));
        foreach (var sex in new[] { "female", "male", "indeterminate", "unknown" })
        {
            Add("Sex", sex, rows.Where(x => x.Sex == sex).Sum(x => x.Value));
            foreach (var age in Ages) Add("AgeGroupBySex", age + ":" + sex, rows.Where(x => x.Sex == sex && x.Age == age).Sum(x => x.Value));
        }
        foreach (var age in Ages) Add("AgeGroup", age, rows.Where(x => x.Age == age).Sum(x => x.Value));
        var occupancy=c.Query<OccupancyRow>("SELECT CASE WHEN EXISTS(SELECT 1 FROM Patient p WHERE p.UserId=h.UserId AND p.HouseId=h.CasaId AND COALESCE(p.IsActive,1)=1) THEN 'occupied' ELSE 'empty' END AS Category,COUNT(*) AS Value FROM House h WHERE h.UserId=? AND COALESCE(h.IsActive,1)=1 GROUP BY Category",userId);
        foreach(var key in new[]{"occupied","empty"})Add("ResidenceOccupancy",key,occupancy.Where(x=>x.Category==key).Sum(x=>x.Value));
        return result;
    }
}
