namespace ACS_View.Application.Interfaces;

/// <summary>Restores transient root-page state after explicit desktop tab reselection.</summary>
public interface ITabReselectionAware
{
    Task OnTabReselectedAsync(Func<bool> isStillActive);
}

/// <summary>Prevents leaving a page while a critical operation is in progress.</summary>
public interface ITabReselectionGuard
{
    bool CanLeaveForTabReselection { get; }
    bool RequiresTabReselectionConfirmation => true;
}
