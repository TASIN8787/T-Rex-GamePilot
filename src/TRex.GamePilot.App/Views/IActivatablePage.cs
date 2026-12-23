namespace TRex.GamePilot.App.Views;

/// <summary>
/// Implemented by workspace pages that subscribe to live background services
/// so subscriptions activate only while visible and detach immediately when inactive.
/// </summary>
public interface IActivatablePage
{
    void OnNavigatedTo();

    void OnNavigatedFrom();
}
