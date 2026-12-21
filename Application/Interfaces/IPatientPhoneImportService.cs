using ACS_View.Application.DTOs;

namespace ACS_View.Application.Interfaces;

public interface IPatientPhoneImportService
{
    Task<PatientImportResultDto> ImportAsync(Stream stream, string fileName, CancellationToken cancellationToken);
}
