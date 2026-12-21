using ACS_View.Application.Interfaces;
using ACS_View.Application.State;
using System.Reflection;

namespace ACS_View.Views
{
    public partial class App : Microsoft.Maui.Controls.Application
    {
        private readonly IAppStartupService appStartupService;
        private readonly TransientInputLifecycle inputLifecycle = new();
        public IServiceProvider ServiceProvider { get; private set; }
        public static string InstalledVersionLabel { get; } = $"Versão {DisplayVersion()}";

        private static string DisplayVersion() => typeof(App).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "ApplicationDisplayVersion")?.Value
            ?? AppInfo.Current.VersionString;

        public App(IServiceProvider serviceProvider)
        {
            InitializeComponent();
            SQLitePCL.Batteries_V2.Init();
            ServiceProvider = serviceProvider;
            appStartupService = serviceProvider.GetRequiredService<IAppStartupService>();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var shell = CreateShell(isAuthenticated: false);
            var window = new Window(shell);
            ACS_View.Infrastructure.Services.MemoryDiagnostics.Capture("shell/startup");
#if WINDOWS
            // Keep desktop forms and popup action bars usable at the smallest size.
            window.MinimumWidth = 960;
            window.MinimumHeight = 640;
            window.Title = "ACS View";
            var titleBar = new TitleBar { Title = "ACS View", ForegroundColor = Colors.White };
            titleBar.SetAppThemeColor(VisualElement.BackgroundColorProperty,
                (Color)Resources["Primary"], (Color)Resources["DarkPrimaryLight"]);
            window.TitleBar = titleBar;
#endif
            // Backgrounding and minimizing preserve the authenticated Shell and
            // unfinished inputs. A new window/process follows the startup login flow.
            window.Resumed += (_, _) => { _ = ReconcileRemindersAsync(); _ = ServiceProvider.GetRequiredService<ACS_View.UseCases.Services.MonthlySnapshotCoordinator>().CheckpointAsync(); };
            ServiceProvider.GetRequiredService<ACS_View.UseCases.Services.MonthlySnapshotCoordinator>().Start();
            _ = PrepareStartupLoginAsync(window);

            return window;
        }

        public IDisposable BeginExternalInteraction() => inputLifecycle.BeginExternalInteraction();

        public async Task ResetToAuthenticatedShellAsync()
        {
            await appStartupService.InitializeAsync();
            await ReconcileRemindersAsync();
            var snapshots=ServiceProvider.GetRequiredService<IMonthlySnapshotService>();
            ACS_View.Application.DTOs.MonthlyClosingResult closing;
            try { closing=await snapshots.CheckpointAsync(authenticatedLogin:true); }
            catch {
                await ResetShellAsync("//overallview");
                await Shell.Current.DisplayAlertAsync("Consolidado pendente","Não foi possível atualizar o consolidado. Os dados anteriores foram preservados. Confira a data do dispositivo e tente novamente no próximo login.","OK");
                return;
            }
            await ResetShellAsync("//overallview");
            if(closing.PendingNotifications.Count>0) {
                var latest=closing.PendingNotifications[0];
                var title=new DateTime(latest.Year,latest.Month,1).ToString("MMMM 'de' yyyy",System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));
                var popup=new MonthlyConsolidationPopup($"O consolidado referente a {title} está disponível. "+(closing.PendingNotifications.Count>1?$"{closing.PendingNotifications.Count} competências foram encerradas. ":"")+"Os dados são parciais: a população corresponde à última captura disponível; algumas competências podem conter apenas visitas. Consulte os detalhes no histórico.");
                Task shown=Task.CompletedTask;
                popup.Opened+=(_,_)=>shown=MarkShownAsync();
                async Task MarkShownAsync() {
                    foreach(var item in closing.PendingNotifications) await snapshots.MarkNotificationShownAsync(item.Id);
                }
                var result=await ServiceProvider.GetRequiredService<IPopupService>().ShowAsync<bool>(popup);
                try { await shown; } catch { System.Diagnostics.Debug.WriteLine("Aviso mensal permanece pendente de confirmação."); }
                if(result.Result) {
                    await Shell.Current.GoToAsync("//profile");
                    await Shell.Current.GoToAsync($"monthlyconsolidation?month={latest.Year:D4}-{latest.Month:D2}");
                }
            }
        }

        public Task ResetToLoginShellAsync()
        {
            return ResetShellAsync("//login");
        }

        private AppShell CreateShell(bool isAuthenticated)
        {
            return new AppShell(ServiceProvider, isAuthenticated);
        }

        private Task ResetShellAsync(string route)
        {
            return MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var shell = CreateShell(route != "//login");
                var window = Windows.FirstOrDefault();

                if (window is null)
                {
                    return;
                }

                window.Page = shell;
                ACS_View.Infrastructure.Services.MemoryDiagnostics.Capture(
                    route == "//login" ? "shell/logout" : "shell/login");
                if (route == "//login")
                {
                    return;
                }

                await shell.GoToAsync(route);
            });
        }

        private async Task PrepareStartupLoginAsync(Window window)
        {
            var initialPage = window.Page;
            try
            {
                await appStartupService.InitializeAsync();
                await ReconcileRemindersAsync();

                // A closed application requires a new login. Only background/resume
                // keeps the existing authenticated Shell in memory.
                if (ReferenceEquals(window.Page, initialPage)
                    && initialPage is AppShell { LoginPage: { } loginPage })
                {
                    await loginPage.PrepareForLoginAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Nao foi possivel preparar login inicial: {ex.Message}");
            }
        }

        private async Task ReconcileRemindersAsync()
        {
            try
            {
                await appStartupService.InitializeAsync();
                await ServiceProvider.GetRequiredService<INoteReminderService>().ReconcileAsync();
            }
            catch (Exception)
            {
                // No note text or user data in diagnostics. Notes page retries visibly.
                System.Diagnostics.Debug.WriteLine("Não foi possível reconciliar os lembretes de notas.");
            }
        }
    }
}
