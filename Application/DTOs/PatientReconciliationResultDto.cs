namespace ACS_View.Application.DTOs;

public enum PatientImportScope { Partial, Complete }
public enum PatientReconciliationStatus { NotPerformed, Inconclusive, CompletedWithoutDifferences, CompletedWithDifferences }

public sealed class PatientReconciliationResultDto
{
    public PatientReconciliationStatus Status { get; init; }
    public string Reason { get; init; } = "";
    public int PreviousPatientCount { get; init; }
    public HashSet<int> FoundPatientIds { get; init; } = [];
    public HashSet<int> FoundWithPendingUpdatePatientIds { get; init; } = [];
    public HashSet<int> AmbiguousPatientIds { get; init; } = [];
    // null means no definitive comparison, never a zero-missing result.
    public HashSet<int>? MissingPatientIds { get; init; }
}
