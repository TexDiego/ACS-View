namespace ACS_View.Application.DTOs;

public class HouseImportResultDto
{
    public List<ImportAuditEntryDto> Entries { get; set; } = [];
    public int MergedCount { get; set; }
        public List<string> Details { get; set; } = [];
        public int ImportedCount { get; set; }
    public int UpdatedCount { get; set; }
    public int IgnoredCount { get; set; }
    public List<string> Errors { get; set; } = [];

    public string SpreadsheetComparisonNote => "Esta planilha contém dados de endereço. A comparação de pacientes requer uma coluna de nome do paciente.";

    public int TotalProcessed => ImportedCount + UpdatedCount + IgnoredCount;
}
