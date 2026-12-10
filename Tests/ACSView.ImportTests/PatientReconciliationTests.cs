using ACS_View.Application.DTOs;
using ACS_View.UseCases.Services;

internal static class PatientReconciliationTests
{
    public static Task RunAsync()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            Console.WriteLine("PASS: " + message);
        }
        static PatientImportResultDto File(params int[] ids)
        {
            var result = new PatientImportResultDto { PatientRowsReadCompletely = true, DataRowCount = Math.Max(1, ids.Length) };
            result.IdentifiedPatientIds.UnionWith(ids);
            return result;
        }
        var batch = new PatientReconciliationComparison(Enumerable.Range(1, 800));
        batch.IncludePatientFile(File(Enumerable.Range(1, 250).ToArray()));
        batch.IncludePatientFile(File(Enumerable.Range(251, 300).ToArray()));
        batch.IncludePatientFile(File(Enumerable.Range(501, 250).Append(900).ToArray()));
        var result = batch.Complete(PatientImportScope.Complete, true, true, false);
        Check(result.MissingPatientIds?.Count == 50 && result.FoundPatientIds.Count == 750,
            "Lote considera todas as planilhas, deduplica 50 repetições e exclui paciente novo");
        Check(result.FoundPatientIds.Contains(1) && result.FoundPatientIds.Contains(750), "Primeira e última planilhas confirmam presença");
        foreach (var settings in new[] { (PatientImportScope.Partial, true, true, false),
            (PatientImportScope.Complete, false, true, false), (PatientImportScope.Complete, true, false, false),
            (PatientImportScope.Complete, true, true, true) })
        {
            var invalid = batch.Complete(settings.Item1, settings.Item2, settings.Item3, settings.Item4);
            Check(invalid.MissingPatientIds is null && invalid.Reason.Length > 0, "Comparação não válida nunca declara zero ausências");
        }
        var noPatients = new PatientReconciliationComparison([1]);
        Check(noPatients.Complete(PatientImportScope.Complete, true, true, false).Status == PatientReconciliationStatus.NotPerformed,
            "Lote sem pacientes não realiza conciliação");
        foreach (var invalidFile in new[] { new PatientImportResultDto(), new() { PatientRowsReadCompletely = true },
            new() { PatientRowsReadCompletely = true, DataRowCount = 1, InsufficientIdentityRowCount = 1 } })
        {
            var invalid = new PatientReconciliationComparison([1]); invalid.IncludePatientFile(invalidFile);
            Check(invalid.Complete(PatientImportScope.Complete, true, true, false).MissingPatientIds is null,
                "Leitura incompleta, vazia ou insuficiente impede lista definitiva");
        }
        var ambiguity = new PatientReconciliationComparison([1, 2, 3, 4]);
        var a = File(1); a.AmbiguousPatientIds.UnionWith([1, 2, 3]); ambiguity.IncludePatientFile(a);
        var b = File(2); b.PatientIdsWithUpdateFailures.Add(2); ambiguity.IncludePatientFile(b);
        var comparison = ambiguity.Complete(PatientImportScope.Complete, true, true, false);
        Check(comparison.FoundPatientIds.SetEquals([1, 2]) && comparison.AmbiguousPatientIds.SetEquals([3]) && comparison.MissingPatientIds!.SetEquals([4]),
            "Presença prevalece sobre ambiguidade em outra linha; candidatos não viram ausentes");
        Check(a.AmbiguousPatientIds.SetEquals([1, 2, 3]) && comparison.FoundWithPendingUpdatePatientIds.SetEquals([2]),
            "Pendências da linha ambígua são preservadas e falhas de atualização ficam separadas");
        var allFound = new PatientReconciliationComparison([1]); allFound.IncludePatientFile(File(1));
        Check(allFound.Complete(PatientImportScope.Complete, true, true, false).Status == PatientReconciliationStatus.CompletedWithoutDifferences,
            "Somente comparação válida pode confirmar ausência de divergências");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { batch.Complete(PatientImportScope.Complete, true, true, false, cancelled.Token); throw new Exception("Esperado cancelamento"); }
        catch (OperationCanceledException) { Check(true, "Cancelamento cooperativo antes da comparação"); }
        return Task.CompletedTask;
    }
}
