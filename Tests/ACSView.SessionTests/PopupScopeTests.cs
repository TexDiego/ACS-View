global using Microsoft.Extensions.DependencyInjection;

using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.ViewModels;
using ACS_View.Views;

internal static class PopupScopeTests
{
    public static async Task RunAsync()
    {
        var presenter = new Presenter();
        var services = new ServiceCollection();
        services.AddSingleton<IPopupService>(presenter);
        services.AddSingleton<IPersonsInfoPopupService, PersonsInfoPopupService>();
        services.AddTransient<PersonsInfoViewModel>();
        await using var root = services.BuildServiceProvider();
        var popupService = root.GetRequiredService<IPersonsInfoPopupService>();

        var models = new List<WeakReference<PersonsInfoViewModel>>();
        presenter.OnShow = popup =>
        {
            Require(popup.Model.Disposals == 0 && !popup.Model.Detached);
            models.Add(new(popup.Model));
            return Task.CompletedTask;
        };
        for (var i = 0; i < 50; i++)
            await popupService.ShowAsync(new Patient());

        Require(PersonsInfoViewModel.TotalDisposals == 50);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Require(models.All(model => !model.TryGetTarget(out _)));

        presenter.OnShow = async outer =>
        {
            presenter.OnShow = static _ => Task.FromCanceled(new CancellationToken(true));
            try { await popupService.ShowAsync(new Patient()); }
            catch (OperationCanceledException) { }
            Require(PersonsInfoViewModel.TotalDisposals == 51 && outer.Model.Disposals == 0);
            throw new IOException("Synthetic presentation failure");
        };
        try { await popupService.ShowAsync(new Patient()); }
        catch (IOException) { }
        Require(PersonsInfoViewModel.TotalDisposals == 52);
        GC.KeepAlive(root);
        Console.WriteLine("PASS: Popup scopes release 50 models before root disposal and unwind nested cancellation and failure");
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Unexpected popup scope lifecycle.");
    }

    private sealed class Presenter : IPopupService
    {
        public Func<PersonsInfo, Task> OnShow { get; set; } = static _ => Task.CompletedTask;
        public Task ShowAsync(object popup) => OnShow((PersonsInfo)popup);
        public Task<PopupResultDto<T>> ShowAsync<T>(object popup, IDictionary<string, object>? parameters = null)
            => throw new NotSupportedException();
    }
}

// Minimal stand-ins keep this test focused on the real service and DI provider.
namespace ACS_View.Domain.Entities
{
    public sealed class Patient;
}

namespace ACS_View.ViewModels
{
    internal sealed class PersonsInfoViewModel : IDisposable
    {
        public static int TotalDisposals { get; private set; }
        public int Disposals { get; private set; }
        public bool Detached { get; set; }

        public void Dispose()
        {
            if (!Detached || Disposals != 0)
                throw new InvalidOperationException("The view must detach before the model is disposed once.");
            Disposals++;
            TotalDisposals++;
        }
    }
}

namespace ACS_View.Views
{
    internal sealed class PersonsInfo(PersonsInfoViewModel model)
    {
        public PersonsInfoViewModel Model { get; } = model;
        public void SetPatient(Patient patient) { }
        public void Detach() => Model.Detached = true;
    }
}
