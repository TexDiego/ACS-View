using ACS_View.Domain.Entities;
using ACS_View.Application.Interfaces;
using ACS_View.ViewModels;

namespace ACS_View.Views;

internal sealed class PersonsInfoPopupService(IServiceScopeFactory scopeFactory, IPopupService popupService) : IPersonsInfoPopupService
{
    public async Task ShowAsync(Patient patient)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var vm = scope.ServiceProvider.GetRequiredService<PersonsInfoViewModel>();
            var popup = new PersonsInfo(vm);

            try
            {
                ACS_View.Infrastructure.Services.MemoryDiagnostics.Capture("patient-popup/open");
                popup.SetPatient(patient);
                await popupService.ShowAsync(popup);
            }
            finally
            {
                popup.Detach();
            }
        }
        finally
        {
            ACS_View.Infrastructure.Services.MemoryDiagnostics.Capture("patient-popup/closed");
        }
    }
}
