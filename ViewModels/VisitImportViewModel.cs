using ACS_View.Application.DTOs;
using ACS_View.Domain.Entities;
using ACS_View.UseCases.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ACS_View.ViewModels;

public partial class VisitImportViewModel(VisitImportService service) : ObservableObject
{
    private VisitImportFile? file;
    private readonly Dictionary<int, int> resolutions = [];
    private List<Patient> patients = [];

    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool hasPreview;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private IReadOnlyList<VisitImportIssue> issues = [];
    private VisitImportIssue[] selectedLines = [];
    [ObservableProperty] private string selectedLinesLabel = "Nenhuma linha selecionada";
    [ObservableProperty] private IReadOnlyList<Patient> candidates = [];
    [ObservableProperty] private Patient? selectedPatient;
    [ObservableProperty] private string patientSearch = "";

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task OpenAsync(CancellationToken ct)
    {
        await RunAsync(async () =>
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Selecionar planilha de visitas",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.WinUI] = [".xlsx"],
                    [DevicePlatform.Android] = ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"]
                })
            });
            if (picked == null) return;
            HasPreview = false;
            file = null;
            Issues = [];
            resolutions.Clear();
            await using var stream = await picked.OpenReadAsync();
            if (!Path.GetExtension(picked.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Selecione uma planilha .xlsx.");
            file = await service.ReadAsync(stream, picked.FileName, ct);
            patients = await service.GetPatientsAsync(file.Owner, file.Session);
            await RefreshAsync(ct);
        });
    }

    internal void UpdateSelection(IEnumerable<object> selection)
    {
        selectedLines = selection.OfType<VisitImportIssue>().Where(issue => issue.Candidates != null).ToArray();
        SelectedLinesLabel = $"{selectedLines.Length} linhas selecionadas para vínculo";
        RefreshCandidates();
    }
    partial void OnPatientSearchChanged(string value) => RefreshCandidates();

    private void RefreshCandidates()
    {
        var previous = SelectedPatient;
        var ids = selectedLines.SelectMany(issue => issue.Candidates!).ToHashSet();
        var search = VisitImportService.IdentityName(PatientSearch);
        Candidates = patients.Where(p => search.Length == 0 ? ids.Contains(p.Id) :
                VisitImportService.IdentityName(p.Name).Contains(search) || p.SusNumbers.Any(n => n.Contains(search)))
            .OrderBy(p => p.Name).Take(100).ToArray();
        SelectedPatient = previous != null && Candidates.Contains(previous) ? previous : null;
    }

    [RelayCommand]
    private async Task ResolveAsync()
    {
        var lines = selectedLines.Select(issue => issue.Line).Distinct().ToArray();
        var patient = SelectedPatient;
        if (lines.Length == 0 || patient == null || !HasPreview) return;
        await RunAsync(async () =>
        {
            if (!await Shell.Current.DisplayAlertAsync("Vincular visitas",
                $"Associar {lines.Length} linha(s) a {patient.Name}, nascimento {patient.BirthDate:dd/MM/yyyy}? Confirme que todas são da mesma pessoa.",
                "Vincular", "Voltar")) return;
            foreach (var line in lines) resolutions[line] = patient.Id;
            await RefreshAsync(default);
        });
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        var preview = await service.EvaluateAsync(file!, resolutions, false, ct);
        Message = file!.Name + "\n" + preview.Report.FormatSummary(false);
        UpdateSelection([]);
        var names = file.Rows.ToDictionary(row => row.Line, row => VisitImportService.IdentityName(row.Name));
        Issues = preview.Issues.Concat(preview.UnmatchedVisits)
            .Concat(file.RepeatedLines.Select(line => new VisitImportIssue(line, "Linha idêntica a outra na planilha. Confira o arquivo de origem.")))
            .OrderBy(issue => issue.Candidates == null).ThenBy(issue => names.GetValueOrDefault(issue.Line))
            .ThenBy(issue => issue.Line).ToArray();
        HasPreview = true;
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ConfirmAsync(CancellationToken ct)
    {
        if (!HasPreview || file == null) return;
        await RunAsync(async () =>
        {
            if (!await Shell.Current.DisplayAlertAsync("Importar visitas", "Adicionar as visitas faltantes? Visitas sem vínculo serão registradas como externas. Linhas inválidas, fora do período ou com conflito pendente serão ignoradas.", "Importar", "Voltar")) return;
            var result = await service.EvaluateAsync(file, resolutions, true, ct);
            HasPreview = false;
            UpdateSelection([]);
            Issues = [];
            Message = "Importação concluída.\n" + result.Report.FormatSummary(true);
        });
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        try { await action(); }
        catch (OperationCanceledException) { Message = "Operação cancelada."; }
        catch (InvalidOperationException ex) { Message = ex.Message; }
        catch (InvalidDataException ex) { Message = ex.Message; }
        catch (Exception) { Message = "Não foi possível processar a planilha. Confira o arquivo e tente novamente."; }
        finally { Busy = false; }
    }
}
