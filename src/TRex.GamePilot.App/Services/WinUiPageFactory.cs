using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.ViewModels;
using TRex.GamePilot.App.Views;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Core.Profiles;

namespace TRex.GamePilot.App.Services;

public interface IPageFactory
{
    UserControl CreatePage(NavigationRoute route);
}

/// <summary>
/// Resolves workspace pages and their feature services lazily on first navigation
/// rather than eagerly instantiating every subsystem inside MainWindow's constructor.
/// </summary>
public sealed class WinUiPageFactory(IServiceProvider services) : IPageFactory
{
    private readonly IServiceProvider _services = services ?? throw new ArgumentNullException(nameof(services));

    public UserControl CreatePage(NavigationRoute route) => route switch
    {
        NavigationRoute.Overview => new OverviewPage(
            _services.GetRequiredService<OverviewViewModel>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<IGameProcessMonitorService>()),

        NavigationRoute.Hardware => new HardwarePage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<IHardwareProjectionService>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Cooling => new CoolingPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<IHardwareProjectionService>(),
            _services.GetRequiredService<ICoolingControlService>(),
            _services.GetRequiredService<IIntegrationHubService>(),
            _services.GetRequiredService<IAppDialogService>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.RgbLighting => new RgbLightingPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<IRgbLightingService>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.GameLibrary => new GameLibraryPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<IGameLibraryService>(),
            _services.GetRequiredService<IGameProcessMonitorService>(),
            _services.GetRequiredService<IGameLauncherService>(),
            _services.GetRequiredService<IProfileEngineService>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<IFilePickerService>(),
            _services.GetRequiredService<IAppDialogService>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Profiles => new ProfilesPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<IProfileEngineService>(),
            _services.GetRequiredService<IGameLibraryService>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<IFilePickerService>(),
            _services.GetRequiredService<IAppDialogService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Performance => new PerformancePage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<IPerformanceSessionService>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<IFilePickerService>(),
            _services.GetRequiredService<IAppDialogService>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Diagnostics => new DiagnosticsPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<IDiagnosticsService>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<IFilePickerService>(),
            _services.GetRequiredService<IAppDialogService>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Troubleshooting => new TroubleshootingPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<ITroubleshootingService>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<IFilePickerService>(),
            _services.GetRequiredService<IAppDialogService>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Integrations => new IntegrationsPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<IIntegrationHubService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Notifications => new NotificationsPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<INotificationCenterService>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.HelpSupport => new HelpSupportPage(
            _services.GetRequiredService<INavigationService>(),
            _services.GetRequiredService<IAppPaths>(),
            _services.GetRequiredService<IToastService>()),

        NavigationRoute.Settings => new SettingsPage(
            _services.GetRequiredService<IWorkspacePageDataProvider>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<ILocalDatabaseService>(),
            _services.GetRequiredService<IConfigurationTransferService>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<IGameLibraryService>(),
            _services.GetRequiredService<IGameProcessMonitorService>(),
            _services.GetRequiredService<IPerformanceSessionService>(),
            _services.GetRequiredService<IIntegrationHubService>(),
            _services.GetRequiredService<ICoolingControlService>(),
            _services.GetRequiredService<IRgbLightingService>(),
            _services.GetRequiredService<INotificationCenterService>(),
            _services.GetRequiredService<IStartupRegistrationService>(),
            _services.GetRequiredService<IAppDialogService>(),
            _services.GetRequiredService<IToastService>(),
            _services.GetRequiredService<IAppPaths>(),
            _services.GetRequiredService<IAppInfoProvider>()),

        _ => new OverviewPage(
            _services.GetRequiredService<OverviewViewModel>(),
            _services.GetRequiredService<ISensorPollingService>(),
            _services.GetRequiredService<IGameProcessMonitorService>()),
    };
}
