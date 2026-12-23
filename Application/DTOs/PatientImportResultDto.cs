namespace ACS_View.Application.DTOs
{
    public sealed record PatientAbsentFromSpreadsheetDto(int PatientId, string Name);

    public class PatientImportResultDto
    {
        // Transient evidence belongs to the running batch, not the per-file audit JSON.
        // Record IDs in audit entries cannot prove presence when persistence fails.
        [System.Text.Json.Serialization.JsonIgnore]
        public HashSet<int> IdentifiedPatientIds { get; } = [];
        [System.Text.Json.Serialization.JsonIgnore]
        public HashSet<int> AmbiguousPatientIds { get; } = [];
        [System.Text.Json.Serialization.JsonIgnore]
        public HashSet<int> PatientIdsWithUpdateFailures { get; } = [];
        [System.Text.Json.Serialization.JsonIgnore]
        public int InsufficientIdentityRowCount { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public int DataRowCount { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool PatientRowsReadCompletely { get; set; }
        public List<ImportAuditEntryDto> Entries { get; set; } = [];
        public int? DuplicateDetectionVersion { get; set; }
        public List<PatientAbsentFromSpreadsheetDto>? PatientsAbsentFromSpreadsheet { get; set; }
        public string? SpreadsheetComparisonNote { get; set; }
        public int DuplicateRowCount => Entries.Count(e => e.EntityType == "Paciente" && e.DuplicateOfRowNumber.HasValue);
        public int DuplicatePatientCount => Entries.Where(e => e.EntityType == "Paciente" && e.DuplicateOfRowNumber.HasValue && e.RecordId.HasValue).Select(e => e.RecordId).Distinct().Count();
        public int MergedCount { get; set; }
        public List<string> Details { get; set; } = [];
        public int ImportedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int IgnoredCount { get; set; }
        public List<string> Errors { get; set; } = [];

        public int TotalProcessed => ImportedCount + UpdatedCount + IgnoredCount;
    }
}
