using ACS_View.Application.DTOs;

namespace ACS_View.UseCases.Services;

/// <summary>One instance per batch. Receives evidence only from the existing importer.</summary>
public sealed class PatientReconciliationComparison
{
    private readonly HashSet<int> previousIds;
    private readonly HashSet<int> found = [];
    private readonly HashSet<int> ambiguous = [];
    private readonly HashSet<int> pending = [];
    private int patientFiles;
    private bool incomplete;
    private bool insufficient;

    public PatientReconciliationComparison(IEnumerable<int> previousPatientIds)
        => previousIds = previousPatientIds.Where(id => id > 0).ToHashSet();

    public void IncludePatientFile(PatientImportResultDto result, bool allowUncertainMatches = false)
    {
        patientFiles++;
        found.UnionWith(result.IdentifiedPatientIds);
        ambiguous.UnionWith(result.AmbiguousPatientIds);
        pending.UnionWith(result.PatientIdsWithUpdateFailures);
        incomplete |= !result.PatientRowsReadCompletely || result.DataRowCount == 0;
        insufficient |= result.InsufficientIdentityRowCount > 0 && !allowUncertainMatches;
    }

    public PatientReconciliationResultDto Complete(PatientImportScope scope, bool allFilesProcessed,
        bool sessionValid, bool cancelled, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var status = PatientReconciliationStatus.Inconclusive;
        string reason;
        if (scope == PatientImportScope.Partial)
        {
            status = PatientReconciliationStatus.NotPerformed;
            reason = "Importação parcial: comparação não realizada.";
        }
        else if (cancelled) reason = "Importação cancelada: comparação inconclusiva.";
        else if (!sessionValid) reason = "A sessão ou o perfil mudou durante a importação.";
        else if (!allFilesProcessed) reason = "Arquivos não reconhecidos ou interrompidos impedem a comparação completa.";
        else if (patientFiles == 0)
        {
            status = PatientReconciliationStatus.NotPerformed;
            reason = "Nenhuma planilha de pacientes foi processada.";
        }
        else if (incomplete) reason = "Planilha de pacientes vazia, inválida ou com leitura incompleta.";
        else if (insufficient) reason = "Existem linhas com identidade insuficiente; ausências não podem ser confirmadas.";
        else reason = "";

        var localFound = found.Intersect(previousIds).ToHashSet();
        var localAmbiguous = ambiguous.Intersect(previousIds).Except(localFound).ToHashSet();
        HashSet<int>? missing = null;
        if (reason.Length == 0)
        {
            missing = previousIds.Except(localFound).Except(localAmbiguous).ToHashSet();
            status = missing.Count == 0 && localAmbiguous.Count == 0
                ? PatientReconciliationStatus.CompletedWithoutDifferences
                : PatientReconciliationStatus.CompletedWithDifferences;
        }
        return new()
        {
            Status = status, Reason = reason, PreviousPatientCount = previousIds.Count,
            FoundPatientIds = localFound,
            FoundWithPendingUpdatePatientIds = pending.Intersect(localFound).ToHashSet(),
            AmbiguousPatientIds = localAmbiguous, MissingPatientIds = missing
        };
    }
}
