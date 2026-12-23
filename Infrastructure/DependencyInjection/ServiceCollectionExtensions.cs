using ACS_View.Application.Interfaces;
using ACS_View.Infrastructure.Data.SQLite;
using ACS_View.Infrastructure.Services;
using ACS_View.UseCases;
using ACS_View.UseCases.Services;
using ACS_View.ViewModels;
using ACS_View.Views;
using ACS_View.Application.Reminders;

namespace ACS_View.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        var dialogService = new ShellDialogService();
        var navigationService = new ShellNavigationService();
        var mainThreadDispatcher = new MauiMainThreadDispatcher();

        BaseViewModel.ConfigureInfrastructure(
            dialogService,
            navigationService,
            mainThreadDispatcher);

        services.AddSingleton<IDialogService>(dialogService);
        services.AddSingleton<INavigationService>(navigationService);
        services.AddSingleton<IMainThreadDispatcher>(mainThreadDispatcher);
        services.AddSingleton<ISnackbarPresenter, MauiSnackbarPresenter>();
        services.AddSingleton<ISnackbarService, SnackbarService>();

        services.AddDomainServices();
        services.AddViewModels();
        services.AddViews();

        return services;
    }

    private static IServiceCollection AddDomainServices(this IServiceCollection services)
    {
        services.AddSingleton<IDatabaseService, DatabaseService>();
        services.AddSingleton<IKinshipService, KinshipService>();
#if WINDOWS
        services.AddTransient<ACS_View.ViewModels.FamilyGraphViewModel>();
        services.AddTransient<ACS_View.Views.Desktop.FamilyGraphPage>();
#endif
        services.AddSingleton<IRelationalDataService, RelationalDataService>();
        services.AddSingleton<IDatabaseBackupService, DatabaseBackupService>();
        services.AddTransient<ACS_View.Application.Backups.IEncryptedBackupService, EncryptedBackupService>();
        services.AddSingleton<IAppStartupService, AppStartupService>();
        services.AddSingleton<ICurrentUserContext, CurrentUserContext>();
        services.AddSingleton<IHouseService, HouseService>();
        services.AddSingleton<IVisitsService, VisitsService>();
        services.AddSingleton<IDashboardMetricsService, DashboardMetricsService>();
        services.AddTransient<IDashboardMetricResolver, DashboardMetricResolver>();
        services.AddSingleton<IMonthlySnapshotService, MonthlySnapshotService>();
        services.AddSingleton<IStatisticsService, StatisticsService>();
        services.AddSingleton<MonthlySnapshotCoordinator>();
        services.AddSingleton<IDashboardMetricPreferencesService, DashboardMetricPreferencesService>();
        services.AddSingleton<ISQLiteConditionsRepository, SQLiteConditionsRepository>();
        services.AddSingleton<ICidRepository, SQLiteCidRepository>();
        services.AddSingleton<ICidSeeder, CidSeeder>();
        services.AddSingleton<IPatientConditionSeeder, PatientConditionsSeeder>();
        services.AddSingleton<IPersonsInfoPopupService, PersonsInfoPopupService>();
        services.AddSingleton<IAuthService, AuthService>();
        services.AddSingleton<IRememberedAccountService, RememberedAccountService>();
#if WINDOWS
        services.AddSingleton<IWindowsHelloService, ACS_View.Platforms.Windows.WindowsHelloService>();
#else
        services.AddSingleton<IWindowsHelloService, UnavailableWindowsHelloService>();
#endif
        services.AddSingleton<IAppUpdateService, GitHubAppUpdateService>();
#if ANDROID
        services.AddSingleton<ILocalBiometricVault, ACS_View.Platforms.Android.AndroidBiometricVault>();
#else
        services.AddSingleton<ILocalBiometricVault, UnavailableBiometricVault>();
#endif
        services.AddSingleton<Microsoft.Maui.Storage.ISecureStorage>(Microsoft.Maui.Storage.SecureStorage.Default);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<INoteReminderStore, SQLiteNoteReminderStore>();
#if WINDOWS
        services.AddSingleton<INoteNotificationScheduler, ACS_View.Platforms.Windows.WindowsNoteNotificationScheduler>();
#else
        services.AddSingleton<INoteNotificationScheduler, LocalNoteNotificationScheduler>();
#endif
        services.AddSingleton<INoteReminderService, NoteReminderService>();
        services.AddSingleton<IUserDataCleanupService, UserDataCleanupService>();
        services.AddSingleton<IPopupService, PopupService>();
        services.AddSingleton<IHouseRepository, SQLiteHouseRepository>();
        services.AddSingleton<IPatientRepository, SQLitePatientRepository>();
        services.AddSingleton<IPatientPhoneRepository, SQLitePatientPhoneRepository>();
        services.AddSingleton<IPatientSusRepository, SQLitePatientSusRepository>();
        services.AddSingleton<IPatientPhoneService, PatientPhoneService>();
        services.AddSingleton<IPatientSusService, PatientSusService>();
        services.AddSingleton<IPatientBolsaFamiliaRepository, SQLitePatientBolsaFamiliaRepository>();
        services.AddSingleton<IPatientInsulinDependencyRepository, SQLitePatientInsulinDependencyRepository>();
        services.AddSingleton(new HttpClient
        {
            BaseAddress = new Uri("https://viacep.com.br/"),
            Timeout = TimeSpan.FromSeconds(10)
        });
        services.AddSingleton<ViaCepService>();
        services.AddSingleton<ICepService, CachedCepService>();
        services.AddSingleton<IPregnancyService, PregnancyService>();
        services.AddSingleton<ICareNotificationService, CareNotificationService>();

        services.AddTransient<IVaccineService, VaccineService>();
        services.AddTransient<IFamilyService, FamilyService>();
        services.AddTransient<IFamilyManager, FamilyManager>();
        services.AddTransient<IPersonsInfoService, PersonsInfoService>();
        services.AddTransient<INoteService, NoteService>();
        services.AddTransient<IPatientService, PatientService>();
        services.AddSingleton<IImportHistoryService, ImportHistoryService>();
        services.AddTransient<ISpreadsheetReader, SpreadsheetReader>();
        services.AddTransient<IPatientPhoneImportService, PatientPhoneImportService>();
        services.AddTransient<IBolsaFamiliaImportService, BolsaFamiliaImportService>();
        services.AddTransient<PatientFamilyLinkResolver>();
        services.AddTransient<IPatientImportService, PatientImportService>();
        services.AddTransient<IHouseImportService, HouseImportService>();
        services.AddTransient<IPatientCidRepository, PatientCidService>();

        return services;
    }

    private static IServiceCollection AddViewModels(this IServiceCollection services)
    {
        services.AddTransient<AddRegisterViewModel>();
        services.AddTransient<ProfileViewModel>();
        services.AddTransient<MonthlyConsolidationViewModel>();
        services.AddTransient<StatisticsViewModel>();
        services.AddTransient<BackupViewModel>();
        services.AddTransient<AddHouseViewModel>();
        services.AddTransient<AllVisitsViewModel>();
        services.AddTransient<VisitRecordsViewModel>();
        services.AddTransient<VisitSuggestionsViewModel>();
        services.AddTransient<VisitsViewModel>();
        services.AddTransient<VaccinesPageViewModel>();
        services.AddTransient<NotesPageViewModel>();
        services.AddTransient<BolsaFamiliaPageViewModel>();
        services.AddTransient<IGlucoseMonitoringService, GlucoseMonitoringService>();
        services.AddTransient<IPatientInfectiousFollowUpService, PatientInfectiousFollowUpService>();
        services.AddTransient<IPatientHealthDataService, PatientHealthDataService>();
        services.AddTransient<PersonsInfoViewModel>();
        services.AddTransient<ImportDataViewModel>();
        services.AddTransient<ImportHistoryViewModel>();
        services.AddTransient<DataCleanupViewModel>();
        services.AddTransient<VetorialControlViewModel>();
        services.AddTransient<VetorialControlOptionsViewModel>();

        // Shell retains pages within a session; a new Shell must get fresh input state.
        services.AddTransient<RegistersViewModel>();
        services.AddTransient<HousesPageViewModel>();
        services.AddTransient<CIDViewViewModel>();

        services.AddTransient<OverallViewModel>();

        return services;
    }

    private static IServiceCollection AddViews(this IServiceCollection services)
    {
        services.AddTransient<AddRegister>();
        services.AddTransient<AddHouse>();
        services.AddTransient<AllVisits>();
        services.AddTransient<VisitRecordsPage>();
        services.AddTransient<VisitImportService>();
        services.AddTransient<VisitImportViewModel>();
        services.AddTransient<ExternalVisitService>();
        services.AddTransient<ExternalVisitViewModel>();
        services.AddTransient<VisitImportPage>();
        services.AddTransient<ExternalVisitPage>();
        services.AddTransient<VisitSuggestionsPage>();
        services.AddTransient<LoginPage>();
        services.AddTransient<RegistrationPage>();
        services.AddTransient<ForgotPassword>();
        services.AddTransient<AccountSecurityPage>();
        services.AddTransient<FamiliesPage>();
        services.AddTransient<BolsaFamiliaPage>();
        services.AddTransient<Profile>();
        services.AddTransient<MonthlyConsolidationPage>();
        services.AddTransient<StatisticsPage>();
        services.AddTransient<BackupPage>();
        services.AddTransient<VaccinesPage>();
        services.AddTransient<ImportDataPage>();
        services.AddTransient<ImportHistoryPage>();
        services.AddTransient<DataCleanupPage>();
        services.AddTransient<VetorialControl>();
        services.AddTransient<HousesPage>();
        services.AddTransient<NotesPage>();
        services.AddTransient<Registers>();
        services.AddTransient<OverallView>();
        services.AddTransient<GeneralMetrics>();
        services.AddTransient<HealthMetrics>();
        services.AddTransient<CIDView>();
        services.AddTransient<VetorialControlOptions>();

        return services;
    }
}
