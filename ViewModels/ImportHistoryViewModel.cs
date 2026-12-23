using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Text.Json;

namespace ACS_View.ViewModels;

public partial class ImportHistoryViewModel(IImportHistoryService historyService) : ObservableObject
{
    [ObservableProperty] private IReadOnlyList<ImportHistoryItem> imports = [];

    public async Task LoadAsync()
    {
        var history = await historyService.GetAsync();
        Imports = history.Select(entry => new ImportHistoryItem(entry, FormatDate(entry.StartedAt))).ToArray();
    }

    public string FormatVisitReport(ImportHistory entry)
    {
        var report = JsonSerializer.Deserialize<VisitImportReport>(entry.ReportJson);
        return $"{entry.FileName}\n{FormatDate(entry.FinishedAt)}\n{report?.FormatSummary(true)}";
    }

    internal static string FormatDate(string value) => DateTimeOffset.TryParse(value, out var date)
        ? date.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss zzz") : value;
}

public sealed record ImportHistoryItem(ImportHistory Entry, string StartedAt)
{
    public string FileName => Entry.FileName;
    public string Status => Entry.Status;
}
