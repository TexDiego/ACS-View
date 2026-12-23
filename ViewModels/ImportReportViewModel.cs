using ACS_View.Application.DTOs;
using ACS_View.Domain.Entities;
using ACS_View.UseCases.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Text.Json;

namespace ACS_View.ViewModels;

public partial class ImportReportViewModel : ObservableObject
{
    private const string All = "Todos";
    private const string Duplicate = "Duplicidade na planilha";
    private const string Absent = "Ausente na planilha";
    private readonly (string Status, string Text, bool Duplicate)[] entries;
    private readonly string[] statuses;

    public string Summary { get; }
    public string[] Filters { get; }
    [ObservableProperty] private int selectedFilterIndex;
    [ObservableProperty] private string? searchText;
    [ObservableProperty] private string[] visibleEntries = [];
    [ObservableProperty] private string countText = string.Empty;

    public ImportReportViewModel(ImportHistory entry)
    {
        var report = JsonSerializer.Deserialize<PatientImportResultDto>(entry.ReportJson) ?? new();
        Summary = $"{entry.FileName}\nInício: {ImportHistoryViewModel.FormatDate(entry.StartedAt)}\nFim: {ImportHistoryViewModel.FormatDate(entry.FinishedAt)}\n{entry.Status}\nImportados: {report.ImportedCount} · Mesclados: {report.MergedCount} · Ignorados: {report.IgnoredCount}\nDuplicidades na planilha: {report.DuplicateRowCount} linhas repetidas de {report.DuplicatePatientCount} pacientes (inclui repetições sem alteração).";
        var isPhoneImport = entry.ImportType == PatientPhoneImportService.ImportType;
        if (isPhoneImport)
            Summary = $"Telefones · {entry.FileName}\nFim: {ImportHistoryViewModel.FormatDate(entry.FinishedAt)}\n{entry.Status}\nCadastros atualizados: {report.UpdatedCount} · Sem alteração: {report.Entries.Count(item => item.Status == "Sem alteração")} · Pendências: {report.Entries.Count(item => item.Status == "Pendência")} · Linhas ignoradas: {report.IgnoredCount}";
        var isBolsaFamilia = report.Entries.Any(item => item.EntityType == "Bolsa Família");
        if (isBolsaFamilia)
            Summary = $"{entry.FileName}\nInício: {ImportHistoryViewModel.FormatDate(entry.StartedAt)}\nFim: {ImportHistoryViewModel.FormatDate(entry.FinishedAt)}\n{entry.Status}\n" + report.Entries.First(item => item.EntityType == "Bolsa Família").Reason;
        if (report.Entries.Any(item => item.EntityType == "Paciente"))
        {
            var residences = new ResidenceImportSummaryDto();
            residences.Include(report.Entries);
            Summary += $"\nResidências identificadas neste arquivo: {residences.ImportedCount} importadas · {residences.UpdatedCount} mescladas · {residences.IgnoredCount} ignoradas/reutilizadas.";
        }
        if (!isPhoneImport && !isBolsaFamilia && report.DuplicateDetectionVersion is null)
            Summary += "\nEste relatório não registra a detecção de duplicidades internas da planilha.";
        var absentPatients = report.PatientsAbsentFromSpreadsheet;
        if (absentPatients is not null)
            Summary += $"\nPacientes do ACS View ausentes nesta planilha: {absentPatients.Count}.";
        if (!string.IsNullOrWhiteSpace(report.SpreadsheetComparisonNote))
            Summary += "\n" + report.SpreadsheetComparisonNote;

        // Structured outcomes are authoritative for new imports. Older reports stay readable.
        entries = report.Entries.Select(item => (Status: item.Status, Text: item.DisplayText, Duplicate: item.DuplicateOfRowNumber.HasValue))
            .Concat(report.Errors.Select(text => (Status: "Pendência", Text: "Pendência · " + text, Duplicate: false)))
            .Concat(report.Entries.Count == 0
                ? report.Details.Select(text => (Status: "Registro anterior", Text: "Registro anterior · " + text, Duplicate: false))
                : Enumerable.Empty<(string Status, string Text, bool Duplicate)>())
            .Concat((absentPatients ?? []).Select(patient =>
                (Status: Absent, Text: $"{Absent} · {patient.Name} · Cadastro na importação #{patient.PatientId}", Duplicate: false)))
            .ToArray();
        statuses = isPhoneImport
            ? [All, "Mesclado", "Sem alteração", "Ignorado", "Pendência"]
            : [All, Duplicate, "Importado", "Mesclado", "Ignorado", "Pendência", "Vínculo ajustado", "Registro anterior"];
        if (absentPatients is not null) statuses = [.. statuses, Absent];
        Filters = statuses.Select(status => $"{status} ({entries.Count(item => MatchesStatus(item, status))})").ToArray();
        ApplyFilters();
    }

    partial void OnSelectedFilterIndexChanged(int value) => ApplyFilters();

    partial void OnSearchTextChanged(string? value) => ApplyFilters();

    private void ApplyFilters()
    {
        var status = statuses[Math.Max(0, SelectedFilterIndex)];
        VisibleEntries = entries.Where(item => MatchesStatus(item, status) &&
                (string.IsNullOrWhiteSpace(SearchText) || item.Text.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase)))
            .Select(item => item.Text).ToArray();
        CountText = $"{VisibleEntries.Length} registros encontrados";
    }

    private static bool MatchesStatus((string Status, string Text, bool Duplicate) item, string status) =>
        status == All || (status == Duplicate ? item.Duplicate : item.Status == status);
}
