using ACS_View.Domain.Enums;

namespace ACS_View.Application.DTOs;

internal sealed record VisitImportRow(int Line, DateTime Date, VisitStatus Outcome, int Quantity,
    string Name, string Cns, DateTime? Birth, string Sex, string Address);

public sealed record VisitImportIssue(int Line, string Message, IReadOnlyList<int>? Candidates = null)
{
    public string Display => $"Linha {Line} · {Message}";
}

internal sealed record VisitImportReport(int Rows, int Represented, int Added, int Existing, int NewPatients,
    int OutsidePeriod, int Inconsistent, int RepeatedRows, string[] ClosedMonths)
{
    public int? ExternalVisits { get; init; }
    public int ExistingPatients { get; init; }
    public int AddedForExisting { get; init; }
    public int VisitsOutsidePeriod { get; init; }
    public int PendingReview { get; init; }

    public string FormatSummary(bool persisted) => $"{Rows} linhas · {Represented} visitas informadas\n" +
        (ExternalVisits.HasValue ? $"{ExistingPatients} pacientes da área identificados\n" :
            $"{ExistingPatients + NewPatients} pacientes distintos · {ExistingPatients} já cadastrados · {NewPatients} novos\n") +
        $"{Added} visitas {(persisted ? "adicionadas" : "aptas à importação")} " +
        (ExternalVisits.HasValue ? $"({AddedForExisting} da área e {ExternalVisits} externas)" :
            $"({AddedForExisting} de pacientes cadastrados e {Added - AddedForExisting} de novos)") +
        $" · {Existing} já registradas\n" +
        $"{VisitsOutsidePeriod} visitas fora do período em {OutsidePeriod} linhas · {Inconsistent - PendingReview} linhas inválidas · {PendingReview} pendentes de revisão · {RepeatedRows} linhas idênticas" +
        (ClosedMonths.Length == 0 ? "" : $"\nMeses fechados com novas visitas: {string.Join(", ", ClosedMonths)}. O arquivo mensal permanece fechado; a consulta de visitas inclui o histórico atualizado.");
}

internal sealed record VisitImportFile(string Name, string StartedAt, int Owner, int Session,
    int RowCount, int Represented, IReadOnlyList<VisitImportRow> Rows, IReadOnlyList<VisitImportIssue> Issues, int[] RepeatedLines);

internal sealed record VisitImportPreview(VisitImportReport Report, IReadOnlyList<VisitImportIssue> Issues, IReadOnlyList<VisitImportIssue> UnmatchedVisits);
