using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;

namespace TRex.GamePilot.App.Services;

public sealed class WinUiDispatcher(DispatcherQueue dispatcherQueue) : IUiDispatcher
{
    private readonly DispatcherQueue _dispatcherQueue =
        dispatcherQueue ?? throw new ArgumentNullException(nameof(dispatcherQueue));

    public bool HasThreadAccess => _dispatcherQueue.HasThreadAccess;

    public bool TryEnqueue(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return _dispatcherQueue.TryEnqueue(() => action());
    }
}

public sealed record ToastNotification(
    string Title,
    string Message,
    DiagnosticSeverity Severity,
    DateTimeOffset CreatedUtc);

public interface IToastService
{
    event EventHandler<ToastNotification>? ToastPublished;

    void Show(string title, string message, DiagnosticSeverity severity = DiagnosticSeverity.Information);
}

public sealed class ToastService(ISystemClock clock) : IToastService
{
    private readonly ISystemClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public event EventHandler<ToastNotification>? ToastPublished;

    public void Show(string title, string message, DiagnosticSeverity severity = DiagnosticSeverity.Information)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        ToastPublished?.Invoke(this, new ToastNotification(title, message, severity, _clock.UtcNow));
    }
}

public interface IAppDialogService
{
    void AttachXamlRoot(Func<XamlRoot?> xamlRootProvider);

    Task ShowNoticeAsync(string title, string message, string closeText = "Close");

    Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        string primaryButtonText,
        string secondaryButtonText = "Cancel");

    Task<CloseBehaviorDecision> ShowActiveSessionClosePromptAsync(string activeSessionTitle);
}

public sealed class WinUiDialogService : IAppDialogService, IDisposable
{
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private Func<XamlRoot?>? _xamlRootProvider;

    public void AttachXamlRoot(Func<XamlRoot?> xamlRootProvider)
    {
        _xamlRootProvider = xamlRootProvider ?? throw new ArgumentNullException(nameof(xamlRootProvider));
    }

    public async Task ShowNoticeAsync(string title, string message, string closeText = "Close")
    {
        await _dialogGate.WaitAsync();
        try
        {
            var xamlRoot = _xamlRootProvider?.Invoke();
            if (xamlRoot is null)
            {
                return;
            }

            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ElementTheme.Dark,
                XamlRoot = xamlRoot,
            };

            await dialog.ShowAsync();
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    public async Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        string primaryButtonText,
        string secondaryButtonText = "Cancel")
    {
        await _dialogGate.WaitAsync();
        try
        {
            var xamlRoot = _xamlRootProvider?.Invoke();
            if (xamlRoot is null)
            {
                return false;
            }

            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                PrimaryButtonText = primaryButtonText,
                SecondaryButtonText = secondaryButtonText,
                DefaultButton = ContentDialogButton.Secondary,
                RequestedTheme = ElementTheme.Dark,
                XamlRoot = xamlRoot,
            };

            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    public async Task<CloseBehaviorDecision> ShowActiveSessionClosePromptAsync(string activeSessionTitle)
    {
        await _dialogGate.WaitAsync();
        try
        {
            var xamlRoot = _xamlRootProvider?.Invoke();
            if (xamlRoot is null)
            {
                return CloseBehaviorDecision.ExitApplication;
            }

            var dialog = new ContentDialog
            {
                Title = "Active Gaming Session In Progress",
                Content = $"T-Rex GamePilot is currently recording '{activeSessionTitle}'. Choose Minimise to Tray to keep recording quietly in the background, Exit GamePilot to stop recording and restore active profiles, or Cancel.",
                PrimaryButtonText = "Minimise to Tray",
                SecondaryButtonText = "Exit GamePilot",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark,
                XamlRoot = xamlRoot,
            };

            var result = await dialog.ShowAsync();
            return result switch
            {
                ContentDialogResult.Primary => CloseBehaviorDecision.MinimizeToTray,
                ContentDialogResult.Secondary => CloseBehaviorDecision.ExitApplication,
                _ => CloseBehaviorDecision.Cancel,
            };
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    public void Dispose()
    {
        _dialogGate.Dispose();
    }
}

public interface INavigationService
{
    NavigationRoute CurrentRoute { get; }

    event EventHandler<NavigationRoute>? Navigated;

    void NavigateTo(NavigationRoute route);
}

public sealed class NavigationService(INavigationCatalog catalog) : INavigationService
{
    private readonly INavigationCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

    public NavigationRoute CurrentRoute { get; private set; } = NavigationRoute.Overview;

    public event EventHandler<NavigationRoute>? Navigated;

    public void NavigateTo(NavigationRoute route)
    {
        // Validate route exists in catalog before transitioning.
        _ = _catalog.GetByRoute(route);
        if (CurrentRoute == route)
        {
            return;
        }

        CurrentRoute = route;
        Navigated?.Invoke(this, route);
    }
}
