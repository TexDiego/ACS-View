using ACS_View.Domain.Enums;
using SQLite;

namespace ACS_View.Domain.Entities;

public sealed class ExternalVisit
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public int UserId { get; set; }
    public string? ExternalIdentityKey { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public DateTime? BirthDate { get; set; }
    public DateTime VisitDate { get; set; }
    public VisitStatus Outcome { get; set; }
    public bool Hypertension { get; set; }
    public bool Diabetes { get; set; }
    public bool Pregnancy { get; set; }
    public bool Postpartum { get; set; }
    public bool BolsaFamilia { get; set; }
    public bool Bpc { get; set; }
    public string Notes { get; set; } = "";

    [Ignore]
    public int? AgeAtVisit => BirthDate is { } birth && birth.Date <= VisitDate.Date
        ? VisitDate.Year - birth.Year - (birth.Date.AddYears(VisitDate.Year - birth.Year) > VisitDate.Date ? 1 : 0)
        : null;
}
