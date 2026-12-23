using ACS_View.Application.Interfaces;
#if !WINDOWS
using CommunityToolkit.Maui.Behaviors;
#endif

namespace ACS_View.Views;

public partial class AppShell : Shell
{
    private const string LightStatusBarColorResourceKey = "Primary";
    private const string DarkStatusBarColorResourceKey = "DarkPrimaryLight";
    private static bool routesRegistered;
    private readonly IServiceProvider _serviceProvider;
    private bool isThemeChangeHandlerRegistered;
#if WINDOWS
    private Platforms.Windows.DesktopShellNavigation? desktopNavigation;
    private readonly ACS_View.Application.State.TabReselectionCoordinator<ShellSection> reselection = new();

    internal bool IsRestoringTab => reselection.IsRunning;

    internal async Task ReselectTabAsync(ShellSection section)
    {
        await reselection.TryRunAsync(section, () => Window?.Page == this ? CurrentItem?.CurrentItem : null, async Active =>
        {
            bool Guarded() => section.Navigation.NavigationStack.Where(p => p is not null)
                .Any(p => (p is ITabReselectionGuard guard && !guard.CanLeaveForTabReselection) ||
                    (p.BindingContext is ACS_View.ViewModels.BaseViewModel vm &&
                     !ReferenceEquals(p, section.CurrentItem?.Content) && (vm.IsBusy || vm.IsRunning || vm.IsLoading)));
            if (!Active() || Navigation.ModalStack.Count > 0 ||
                desktopNavigation?.HasOpenPopup == true || Guarded()) return;
            try
            {
                var stack = section.Navigation.NavigationStack.ToArray();
                if (stack.Length > 1)
                {
                    // Unknown/future secondary pages may contain unsaved forms.
                    // Require explicit consent rather than guessing from IsLoading.
                    var dialogs = _serviceProvider.GetRequiredService<IDialogService>();
                    var requiresConfirmation = stack.Skip(1).Any(page =>
                        page is not ITabReselectionGuard guard || guard.RequiresTabReselectionConfirmation);
                    if (requiresConfirmation && !await dialogs.ShowConfirmationAsync("Voltar ao início da aba",
                        "Fechar as páginas abertas nesta aba? Alterações não salvas serão descartadas.", "Voltar ao início")) return;
                    if (!Active() || Guarded() || Navigation.ModalStack.Count > 0 || desktopNavigation?.HasOpenPopup == true ||
                        !stack.SequenceEqual(section.Navigation.NavigationStack)) return;
                    await section.Navigation.PopToRootAsync(false);
                }
                if (!Active() || section.Navigation.NavigationStack.Count > 1 || Navigation.ModalStack.Count > 0) return;
                if (CurrentPage is ITabReselectionAware aware)
                    await aware.OnTabReselectedAsync(() => Active() && ReferenceEquals(CurrentPage, aware));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Falha na resseleção da aba: {ex}");
                if (Active()) await _serviceProvider.GetRequiredService<IDialogService>()
                    .ShowAlertAsync("Navegação", "Não foi possível restaurar a aba. Tente novamente.");
            }
        });
    }
#endif
    internal LoginPage? LoginPage { get; private set; }
#if !WINDOWS
    private readonly StatusBarBehavior statusBarThemeBehavior = new();
#endif

    internal AppShell(IServiceProvider serviceProvider, bool isAuthenticated)
    {
        _serviceProvider = serviceProvider;
        InitializeComponent();
#if !WINDOWS
        Behaviors.Add(statusBarThemeBehavior);
#endif
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        RegisterRoutes();
        ApplyStatusBarTheme();

        if (isAuthenticated)
        {
            Items.Remove(LoginContent);
            RegistersPage.ContentTemplate = new DataTemplate(() => _serviceProvider.GetRequiredService<Registers>());
            HousesPageContent.ContentTemplate = new DataTemplate(() => _serviceProvider.GetRequiredService<HousesPage>());
            OverallViewContent.ContentTemplate = new DataTemplate(() => _serviceProvider.GetRequiredService<OverallView>());
            AllVisitsContent.ContentTemplate = new DataTemplate(() => _serviceProvider.GetRequiredService<AllVisits>());
            ProfileContent.ContentTemplate = new DataTemplate(() => _serviceProvider.GetRequiredService<Profile>());
            return;
        }

        Items.Remove(MainTabBar);
        LoginPage = _serviceProvider.GetRequiredService<LoginPage>();
        LoginContent.Content = LoginPage;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ApplyStatusBarTheme();
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        RegisterThemeChangeHandler();
        ApplyStatusBarTheme();
#if WINDOWS
        desktopNavigation ??= new Platforms.Windows.DesktopShellNavigation(this);
        desktopNavigation.Refresh();
        MainTabBar.HandlerChanged -= DesktopHandlerChanged;
        MainTabBar.HandlerChanged += DesktopHandlerChanged;
        Navigated -= DesktopNavigated;
        Navigated += DesktopNavigated;
        if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
            native.DispatcherQueue.TryEnqueue(() =>
            {
                desktopNavigation?.Refresh();
                Platforms.Windows.DesktopWindowAppearance.UpdateNavigation(native.Content);
            });
#endif
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        UnregisterThemeChangeHandler();
#if WINDOWS
        reselection.Invalidate();
        MainTabBar.HandlerChanged -= DesktopHandlerChanged;
        Navigated -= DesktopNavigated;
        desktopNavigation?.Dispose();
        desktopNavigation = null;
#endif
    }

#if WINDOWS
    private void DesktopHandlerChanged(object? sender, EventArgs e) => desktopNavigation?.Refresh();
    private void DesktopNavigated(object? sender, ShellNavigatedEventArgs e)
    {
        if (e.Source != ShellNavigationSource.PopToRoot) reselection.Invalidate();
        desktopNavigation?.Refresh();
    }
#endif

    private void RegisterThemeChangeHandler()
    {
        if (isThemeChangeHandlerRegistered || Microsoft.Maui.Controls.Application.Current is null)
        {
            return;
        }

        Microsoft.Maui.Controls.Application.Current.RequestedThemeChanged += OnRequestedThemeChanged;
        isThemeChangeHandlerRegistered = true;
    }

    private void UnregisterThemeChangeHandler()
    {
        if (!isThemeChangeHandlerRegistered || Microsoft.Maui.Controls.Application.Current is null)
        {
            return;
        }

        Microsoft.Maui.Controls.Application.Current.RequestedThemeChanged -= OnRequestedThemeChanged;
        isThemeChangeHandlerRegistered = false;
    }

    private void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(ApplyStatusBarTheme);
    }

    private void ApplyStatusBarTheme()
    {
#if WINDOWS
        return;
#else
        var theme = Microsoft.Maui.Controls.Application.Current?.RequestedTheme ?? AppTheme.Light;
        var colorKey = theme == AppTheme.Dark
            ? DarkStatusBarColorResourceKey
            : LightStatusBarColorResourceKey;

        statusBarThemeBehavior.StatusBarColor = GetThemeColor(colorKey);
#endif
    }

    private static Color GetThemeColor(string resourceKey)
    {
        if (Microsoft.Maui.Controls.Application.Current?.Resources.TryGetValue(resourceKey, out var appResource) == true &&
            appResource is Color appColor)
        {
            return appColor;
        }

        return Colors.Transparent;
    }

    private void RegisterRoutes()
    {
        if (routesRegistered)
        {
            return;
        }

        #if WINDOWS
        Routing.RegisterRoute("FamilyGraphPage", new ServiceProviderRouteFactory<Desktop.FamilyGraphPage>(_serviceProvider));
#endif
        routesRegistered = true;

        Routing.RegisterRoute("registration", new ServiceProviderRouteFactory<RegistrationPage>(_serviceProvider));
        Routing.RegisterRoute("monthlyconsolidation", new ServiceProviderRouteFactory<MonthlyConsolidationPage>(_serviceProvider));
        Routing.RegisterRoute("statistics", new ServiceProviderRouteFactory<StatisticsPage>(_serviceProvider));
        Routing.RegisterRoute("backup", new ServiceProviderRouteFactory<BackupPage>(_serviceProvider));
        Routing.RegisterRoute("forgotpassword", new ServiceProviderRouteFactory<ForgotPassword>(_serviceProvider));
        Routing.RegisterRoute("accountsecurity", new ServiceProviderRouteFactory<AccountSecurityPage>(_serviceProvider));
        Routing.RegisterRoute("families", new ServiceProviderRouteFactory<FamiliesPage>(_serviceProvider));
        Routing.RegisterRoute("addregister", new ServiceProviderRouteFactory<AddRegister>(_serviceProvider));
        Routing.RegisterRoute("addhouse", new ServiceProviderRouteFactory<AddHouse>(_serviceProvider));
        Routing.RegisterRoute("vetorialcontrol", new ServiceProviderRouteFactory<VetorialControl>(_serviceProvider));
        Routing.RegisterRoute("notes", new ServiceProviderRouteFactory<NotesPage>(_serviceProvider));
        Routing.RegisterRoute("bolsafamilia", new ServiceProviderRouteFactory<BolsaFamiliaPage>(_serviceProvider));
        Routing.RegisterRoute("vaccines", new ServiceProviderRouteFactory<VaccinesPage>(_serviceProvider));
        Routing.RegisterRoute(nameof(VaccineCalendarPage), typeof(VaccineCalendarPage));
        Routing.RegisterRoute("visitrecords", new ServiceProviderRouteFactory<VisitRecordsPage>(_serviceProvider));
        Routing.RegisterRoute("visitimport", new ServiceProviderRouteFactory<VisitImportPage>(_serviceProvider));
        Routing.RegisterRoute("externalvisit", new ServiceProviderRouteFactory<ExternalVisitPage>(_serviceProvider));
        Routing.RegisterRoute("visitsuggestions", new ServiceProviderRouteFactory<VisitSuggestionsPage>(_serviceProvider));
        Routing.RegisterRoute("importdata", new ServiceProviderRouteFactory<ImportDataPage>(_serviceProvider));
        Routing.RegisterRoute("importhistory", new ServiceProviderRouteFactory<ImportHistoryPage>(_serviceProvider));
        Routing.RegisterRoute("datacleanup", new ServiceProviderRouteFactory<DataCleanupPage>(_serviceProvider));
        Routing.RegisterRoute("cids", new ServiceProviderRouteFactory<CIDView>(_serviceProvider));
        Routing.RegisterRoute("vetorialcontroloptions", new ServiceProviderRouteFactory<VetorialControlOptions>(_serviceProvider));
    }
}
