using ACS_View.Application.Interfaces;
using ACS_View.Domain.ValueObjects;
using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class OverallView : ContentPage, ACS_View.Application.Interfaces.ITabReselectionAware
{
    public async Task OnTabReselectedAsync(Func<bool> isStillActive)
    {
        if (!isStillActive()) return;
        if (!_viewModel.GeneralTabSelected) _viewModel.SwitchView.Execute("0");
        foreach (var scroll in this.GetVisualTreeDescendants().OfType<ScrollView>())
        {
            if (!isStillActive()) return;
            if (scroll.ScrollY > 0) await scroll.ScrollToAsync(0, 0, false);
        }
        foreach (var list in this.GetVisualTreeDescendants().OfType<CollectionView>())
            if (isStillActive()) list.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
    }

    private readonly OverallViewModel _viewModel;

    private readonly ICareNotificationService notificationService;
    private readonly IDispatcherTimer notificationTimer;
    private bool notificationsLoaded;
    private bool notificationsPopupOpen;
    private int notificationCountRevision;

    public OverallView(OverallViewModel viewModel, ICareNotificationService notificationService)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        this.notificationService = notificationService;
        notificationTimer = Dispatcher.CreateTimer();
        notificationTimer.Interval = TimeSpan.FromSeconds(15);
        notificationTimer.Tick += async (_, _) => await RefreshNotificationToolbarAsync();
        Loaded += (_, _) =>
        {
            notificationsLoaded = true;
            notificationService.ActiveNotificationsChanged += OnActiveNotificationsChanged;
            _ = UpdateNotificationCountAsync();
        };
        Unloaded += (_, _) =>
        {
            notificationsLoaded = false;
            notificationService.ActiveNotificationsChanged -= OnActiveNotificationsChanged;
            notificationTimer.Stop();
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        notificationTimer.Start();
        _ = RefreshNotificationToolbarAsync();
#if WINDOWS
        if (Shell.Current is AppShell { IsRestoringTab: true }) return;
#endif

        if (_viewModel.LoadSummaryCommand.CanExecute(null))
            _viewModel.LoadSummaryCommand.Execute(null);
    }

    protected override void OnDisappearing()
    {
        notificationTimer.Stop();
        base.OnDisappearing();
    }

    private async void OnNotificationsClicked(object? sender, EventArgs e)
    {
        if (notificationsPopupOpen) return;

        notificationsPopupOpen = true;
        try
        {
            await _viewModel.OpenNotificationsAsync();
        }
        finally
        {
            notificationsPopupOpen = false;
            Dispatcher.Dispatch(() => _ = UpdateNotificationCountAsync());
        }
    }

    private async Task RefreshNotificationToolbarAsync()
    {
        await _viewModel.RefreshNotificationsAsync();
        await UpdateNotificationCountAsync();
    }

    private void OnActiveNotificationsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Dispatch(() => _ = UpdateNotificationCountAsync());
    }

    private async Task UpdateNotificationCountAsync()
    {
        if (!notificationsLoaded || notificationsPopupOpen) return;

        var revision = ++notificationCountRevision;
        var session = DataChangeTracker.SessionVersion;
        try
        {
            var count = await notificationService.CountActiveAsync();
            if (!notificationsLoaded || notificationsPopupOpen || revision != notificationCountRevision ||
                session != DataChangeTracker.SessionVersion) return;

            var icon = count switch
            {
                0 => "care_bell.png",
                1 => "care_bell_1.png",
                2 => "care_bell_2.png",
                3 => "care_bell_3.png",
                _ => "care_bell_more.png"
            };
            if ((NotificationsToolbarItem.IconImageSource as FileImageSource)?.File != icon)
                NotificationsToolbarItem.IconImageSource = icon;

            var label = count switch
            {
                0 => "Notificações",
                1 => "1 notificação ativa",
                _ => $"{count} notificações ativas"
            };
            if (NotificationsToolbarItem.Text != label)
                NotificationsToolbarItem.Text = label;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Falha ao contar notificações: {ex}");
        }
    }
}
