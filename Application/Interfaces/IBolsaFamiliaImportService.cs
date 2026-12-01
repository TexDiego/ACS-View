using ACS_View.Application.DTOs;

namespace ACS_View.Application.Interfaces;

public interface IBolsaFamiliaImportService
{
    Task<BolsaFamiliaImportPreviewDto> PrepareAsync(Stream stream, CancellationToken cancellationToken = default);
    Task ApplyAsync(BolsaFamiliaImportPreviewDto preview, string fileName, CancellationToken cancellationToken = default);
}
