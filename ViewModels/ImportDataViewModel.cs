using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;

namespace ACS_View.ViewModels;

public partial class ImportDataViewModel(
    IPatientImportService patientImportService,
    IHouseImportService houseImportService,
    IImportHistoryService historyService,
    IBolsaFamiliaImportService bolsaFamiliaImportService,
    IPatientPhoneImportService phoneImportService) : BaseViewModel
{
    [ObservableProperty] private string patientImportSummary = string.Empty;
    [ObservableProperty] private string bolsaFamiliaImportSummary = string.Empty;
    [ObservableProperty] private string phoneImportSummary = string.Empty;
    [ObservableProperty] private bool isImporting;
    [ObservableProperty] private bool canStartImport = true;
    [ObservableProperty] private bool canCancelImport;
    [ObservableProperty] private double importProgress;
    [ObservableProperty] private string importProgressText = string.Empty;
    public ICommand OpenImportHistoryCommand => new Command(async () => await Shell.Current.Navigation.PushAsync(new ACS_View.Views.ImportHistoryPage(historyService)));

    public ICommand ImportPatientsCommand => new Command(async () => await ImportPatientsAsync());
    public ICommand ImportBolsaFamiliaCommand => new Command(async () => await ImportBolsaFamiliaAsync());
    public ICommand ImportPhonesCommand => new Command(async () => await ImportPhonesAsync());
    public ICommand CancelImportCommand => new Command(CancelImport);

    private CancellationTokenSource? importCancellationTokenSource;

    private async Task ImportPhonesAsync()
    {
        if (IsImporting) return;
        IsImporting = true;
        CanStartImport = false;
        PhoneImportSummary = string.Empty;
        ImportProgress = 0;
        ImportProgressText = "Selecionando planilha de telefones…";
        try
        {
            var fileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] },
                { DevicePlatform.WinUI, [".xlsx"] },
                { DevicePlatform.iOS, ["org.openxmlformats.spreadsheetml.sheet"] },
                { DevicePlatform.macOS, ["org.openxmlformats.spreadsheetml.sheet"] }
            });
            FileResult? file;
            using (var interaction = (Microsoft.Maui.Controls.Application.Current as ACS_View.Views.App)?.BeginExternalInteraction())
                file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Selecionar Cadastros Detalhados (.xlsx)", FileTypes = fileTypes });
            if (file is null) return;

            importCancellationTokenSource = new CancellationTokenSource();
            var token = importCancellationTokenSource.Token;
            CanCancelImport = true;
            ImportProgressText = "Conferindo cadastros e importando telefones…";
            await using var stream = await file.OpenReadAsync();
            var report = await Task.Run(() => phoneImportService.ImportAsync(stream, file.FileName, token), token);
            CanCancelImport = false;
            var pending = report.Entries.Count(item => item.Status == "Pendência");
            var unchanged = report.Entries.Count(item => item.Status == "Sem alteração");
            PhoneImportSummary = $"Cadastros atualizados: {report.UpdatedCount} · Sem alteração: {unchanged} · Pendências: {pending} · Linhas ignoradas: {report.IgnoredCount}";
            ImportProgress = 1;
            ImportProgressText = "Importação de telefones concluída.";
            await DisplayAlertAsync(pending > 0 ? "Importação concluída com pendências" : "Importação concluída",
                PhoneImportSummary + "\nConsulte os detalhes no histórico de importações.", "Voltar");
        }
        catch (OperationCanceledException)
        {
            ImportProgressText = "Importação de telefones cancelada.";
            await DisplayAlertAsync("Telefones", ImportProgressText, "Voltar");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Erro", BuildImportErrorMessage("Não foi possível importar os telefones.", ex), "Voltar");
        }
        finally
        {
            IsImporting = false;
            CanStartImport = true;
            CanCancelImport = false;
            importCancellationTokenSource?.Dispose();
            importCancellationTokenSource = null;
        }
    }

    private async Task ImportBolsaFamiliaAsync()
    {
        if (IsImporting) return;
        IsImporting = true;
        CanStartImport = false;
        BolsaFamiliaImportSummary = string.Empty;
        ImportProgress = 0;
        ImportProgressText = "Selecionando mapa do Bolsa Família…";
        try
        {
            FileResult? file;
            using (var interaction = (Microsoft.Maui.Controls.Application.Current as ACS_View.Views.App)?.BeginExternalInteraction())
                file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Selecionar mapa do Bolsa Família (.xls ou .xlsx)", FileTypes = GetExcelFileTypes() });
            if (file is null) return;
            importCancellationTokenSource = new CancellationTokenSource();
            var token = importCancellationTokenSource.Token;
            CanCancelImport = true;
            ImportProgressText = "Analisando famílias e pacientes cadastrados…";
            await using var stream = await file.OpenReadAsync();
            var preview = await Task.Run(() => bolsaFamiliaImportService.PrepareAsync(stream, token), token);
            BolsaFamiliaImportSummary = preview.Summary;
            ImportProgress = 0.5;
            ImportProgressText = "Análise concluída. Aguardando confirmação.";
            token.ThrowIfCancellationRequested();
            var details = string.Join("\n", preview.Issues.Take(8));
            if (!await DisplayConfirmationAsync("Atualizar Bolsa Família", preview.Summary +
                "\n\nEsta planilha substituirá a lista de beneficiários do perfil ativo e atualizará os NIS válidos informados. Pessoas ausentes perderão apenas o vínculo com o benefício. Endereços e demais dados cadastrais serão preservados. O responsável será o cadastrado mais velho de cada família da planilha." +
                (details.Length > 0 ? "\n\n" + details + (preview.Issues.Count > 8 ? "\nDemais pendências disponíveis no histórico após aplicar." : "") : ""), "Aplicar atualização"))
            {
                ImportProgressText = "Atualização não aplicada.";
                return;
            }
            ImportProgressText = "Aplicando atualização…";
            await Task.Run(() => bolsaFamiliaImportService.ApplyAsync(preview, file.FileName, token), token);
            ImportProgress = 1;
            ImportProgressText = "Bolsa Família atualizado.";
            var duplicateDetails = preview.DuplicateConflictCount > 0
                ? "\n\nDuplicatas da planilha foram ignoradas; os demais beneficiários foram processados.\n" +
                  string.Join("\n", preview.DuplicateWarnings.Take(5)) +
                  (preview.DuplicateWarnings.Count > 5 ? "\nHá outras duplicatas listadas no histórico." : "")
                : string.Empty;
            await DisplayAlertAsync(preview.DuplicateConflictCount > 0 ? "Importação concluída com pendências" : "Importação concluída",
                preview.Summary + duplicateDetails + "\nConsulte os detalhes no histórico de importações.");
        }
        catch (OperationCanceledException)
        {
            ImportProgressText = "Importação cancelada. Nenhum vínculo foi alterado.";
            await DisplayAlertAsync("Bolsa Família", ImportProgressText);
        }
        catch (Exception ex)
        {
            ImportProgressText = "Atualização não aplicada.";
            await DisplayAlertAsync("Erro", "Não foi possível importar o Bolsa Família. Nenhum vínculo foi alterado.\n\n" + ex.GetBaseException().Message);
        }
        finally
        {
            IsImporting = false;
            CanStartImport = true;
            CanCancelImport = false;
            importCancellationTokenSource?.Dispose();
            importCancellationTokenSource = null;
        }
    }

    private async Task ImportPatientsAsync()
    {
        if (IsImporting) return;
        IsImporting = true;
        ImportProgress = 0;
        ImportProgressText = "Selecionando arquivos…";
        CanStartImport = false;
        try
        {
            var files = await PickPatientSpreadsheetsAsync();
            if (files.Count == 0) return;

            importCancellationTokenSource?.Dispose();
            importCancellationTokenSource = new CancellationTokenSource();
            var cancellationToken = importCancellationTokenSource.Token;

            CanCancelImport = true;
            PatientImportSummary = string.Empty;
            ImportProgress = 0;
            ImportProgressText = "Preparando importação...";

            var failures = new List<string>();
            var detected = new List<(FileResult File, bool Patients)>();
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ImportProgressText = $"Identificando {file.FileName}…";
                try
                {
                    await using var input = await file.OpenReadAsync();
                    var kind = await Task.Run(() => ACS_View.UseCases.Services.ImportFileClassifier.Detect(input), cancellationToken);
                    if (kind is null) failures.Add($"{file.FileName}: colunas não reconhecidas para pacientes ou residências.");
                    else detected.Add((file, kind.Value));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failures.Add($"{file.FileName}: {ex.GetBaseException().Message}"); }
            }
            detected = detected.OrderBy(item => item.Patients).ToList();
            var houseTotal = new ResidenceImportSummaryDto();
            var houseErrorCount = 0;
            var total = new PatientImportResultDto();
            var readPatientIds = new HashSet<int>();
            for (var index = 0; index < detected.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (file, isPatientFile) = detected[index];
                var fileIndex = index;
                var progress = new Progress<ImportProgressDto>(value =>
                {
                    ImportProgress = (fileIndex + value.Progress) / Math.Max(1, detected.Count);
                    ImportProgressText = $"Arquivo {fileIndex + 1}/{detected.Count} · {file.FileName}: {BuildProgressText(value)} · {(isPatientFile ? FormatPatientCount(value.ProcessedItems) : "Residências")}";
                });
                try
                {
                    await using var stream = await file.OpenReadAsync();
                    if (!isPatientFile)
                    {
                        var houseMap = BuildHouseColumnMap();
                        houseMap.SourceFileName = file.FileName;
                        var houseResult = await Task.Run(() => houseImportService.ImportAsync(stream, houseMap, progress, cancellationToken), cancellationToken);
                        houseTotal.Include(houseResult);
                        houseErrorCount += houseResult.Errors.Count;
                        continue;
                    }
                    var columnMap = BuildPatientColumnMap();
                    columnMap.SourceFileName = file.FileName;
                    // Sequential persistence lets each spreadsheet complement the preceding ones,
                    // including pending family links, without racing identity creation.
                    var result = await Task.Run(() => patientImportService.ImportAsync(stream, columnMap, progress, cancellationToken), cancellationToken);
                    houseTotal.Include(result.Entries);
                    total.ImportedCount += result.ImportedCount;
                    total.UpdatedCount += result.UpdatedCount;
                    total.MergedCount += result.MergedCount;
                    total.IgnoredCount += result.IgnoredCount;
                    total.Errors.AddRange(result.Errors);
                    total.Entries.AddRange(result.Entries);
                    readPatientIds.UnionWith(result.IdentifiedPatientIds);
                    PatientImportSummary = $"{index + 1}/{detected.Count} arquivos · {FormatPatientCount(readPatientIds.Count)} · " + BuildSummary(total.ImportedCount, total.UpdatedCount, total.IgnoredCount);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failures.Add($"{file.FileName}: {ex.GetBaseException().Message}"); }
            }
            ImportProgress = 1;
            ImportProgressText = "Processamento dos arquivos concluído.";
            PatientImportSummary = $"{detected.Count} arquivos · {FormatPatientCount(readPatientIds.Count)} · " + BuildSummary(total.ImportedCount, total.UpdatedCount, total.IgnoredCount) +
                $". Duplicidades nas planilhas: {total.DuplicateRowCount} linhas repetidas. Residências: {BuildSummary(houseTotal.ImportedCount, houseTotal.UpdatedCount, houseTotal.IgnoredCount)}. Consulte o histórico por arquivo.";
            if (total.Errors.Count + houseErrorCount > 0 || failures.Count > 0)
            {
                await DisplayAlertAsync("Importação com pendências", $"{PatientImportSummary}\nPendências: {total.Errors.Count + houseErrorCount}. Arquivos interrompidos: {failures.Count}.\n" + string.Join("\n", failures), "Voltar");
                return;
            }

            await DisplayAlertAsync("Importação concluída", PatientImportSummary, "Voltar");
        }
        catch (OperationCanceledException)
        {
            ImportProgressText = "Importação cancelada; os dados já gravados foram mantidos.";
            await DisplayAlertAsync("Importação", ImportProgressText + " Consulte o histórico por arquivo.", "Voltar");
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            await DisplayAlertAsync("Erro", BuildImportErrorMessage("Não foi possível concluir a importação.", ex), "Voltar");
        }
        finally
        {
            IsImporting = false;
            CanStartImport = true;
            CanCancelImport = false;
            importCancellationTokenSource?.Dispose();
            importCancellationTokenSource = null;
        }
    }

    private static HouseImportColumnMapDto BuildHouseColumnMap() => new();

    private static PatientImportColumnMapDto BuildPatientColumnMap() => new();

    private void CancelImport()
    {
        if (CanCancelImport)
        {
            importCancellationTokenSource?.Cancel();
        }
    }

    private static async Task<List<FileResult>> PickPatientSpreadsheetsAsync()
    {
        using var interaction = (Microsoft.Maui.Controls.Application.Current as ACS_View.Views.App)?.BeginExternalInteraction();
        return (await FilePicker.Default.PickMultipleAsync(new PickOptions
        {
            PickerTitle = "Selecionar planilhas de pacientes e residências",
            FileTypes = GetExcelFileTypes()
        }))?.ToList() ?? [];
    }

    private static FilePickerFileType GetExcelFileTypes()
    {
        return new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            { DevicePlatform.Android, ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/vnd.ms-excel.sheet.macroEnabled.12", "application/vnd.ms-excel"] },
            { DevicePlatform.iOS, ["org.openxmlformats.spreadsheetml.sheet", "com.microsoft.excel.xls"] },
            { DevicePlatform.WinUI, [".xls", ".xlsx", ".xlsm"] },
            { DevicePlatform.macOS, ["org.openxmlformats.spreadsheetml.sheet", "com.microsoft.excel.xls"] }
        });
    }

    private static string FormatPatientCount(int count) =>
        count == 1 ? "1 paciente identificado" : $"{count} pacientes identificados";

    private static string BuildSummary(int importedCount, int updatedCount, int ignoredCount)
    {
        return $"Importados: {importedCount} | Mesclados: {updatedCount} | Ignorados: {ignoredCount}";
    }

    private static string BuildProgressText(ImportProgressDto progress)
    {
        var percentage = Math.Clamp(progress.Progress, 0, 1) * 100;
        var percentageText = $"{Math.Round(percentage):0}%";

        return string.IsNullOrWhiteSpace(progress.CurrentStep)
            ? percentageText
            : $"{progress.CurrentStep} ({percentageText})";
    }

    private static string BuildImportErrorMessage(string baseMessage, Exception exception)
    {
        var reason = exception.GetBaseException().Message;
        return string.IsNullOrWhiteSpace(reason)
            ? baseMessage
            : $"{baseMessage}\n\nMotivo: {reason}";
    }
}
