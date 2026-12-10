using ACS_View.Domain.Entities;

namespace ACS_View.Application.DTOs;

public sealed class BolsaFamiliaImportPreviewDto
{
    public int MatchedCount { get; internal set; }
    public int CnsOnlyMatchedCount { get; internal set; }
    public int AddedCount { get; internal set; }
    public int RemovedCount { get; internal set; }
    public int UpdatedCount { get; internal set; }
    public int UnmatchedCount { get; internal set; }
    public int AmbiguousCount { get; internal set; }
    public int DuplicateConflictCount { get; internal set; }
    public int IgnoredDuplicateRowCount { get; internal set; }
    public IReadOnlyList<string> DuplicateWarnings { get; internal set; } = [];
    public IReadOnlyList<string> Issues { get; internal set; } = [];
    public string Summary => $"Identificados: {MatchedCount} (somente por CNS: {CnsOnlyMatchedCount}). Novos beneficiários: {AddedCount}. Vínculos atualizados: {UpdatedCount}. Removidos do benefício: {RemovedCount}. Não cadastrados: {UnmatchedCount}. Ambíguos/conflitos preservados: {AmbiguousCount}. Duplicatas conflitantes: {DuplicateConflictCount} pacientes ({IgnoredDuplicateRowCount} linhas ignoradas).";
    internal int UserId { get; set; }
    internal string Snapshot { get; set; } = "";
    internal List<PatientBolsaFamilia> Benefits { get; set; } = [];
}
