using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
using TRex.GamePilot.Infrastructure.Data;
using TRex.GamePilot.Infrastructure.Diagnostics;
using TRex.GamePilot.Infrastructure.Games;
using TRex.GamePilot.Infrastructure.Integrations;
using TRex.GamePilot.Infrastructure.Lifecycle;
using TRex.GamePilot.Infrastructure.Logging;
using TRex.GamePilot.Infrastructure.Notifications;
using TRex.GamePilot.Infrastructure.Performance;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Profiles;
using TRex.GamePilot.Infrastructure.Storage;
using TRex.GamePilot.Infrastructure.Time;

namespace TRex.GamePilot.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddGamePilotCoreAndInfrastructure(
        this IServiceCollection services,
        string? customDataRoot = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ISystemClock, SystemClock>();
        services.AddSingleton<IAppInfoProvider, AssemblyAppInfoProvider>();
        services.AddSingleton<INavigationCatalog, DefaultNavigationCatalog>();
        services.AddSingleton<IAppPaths>(_ => new WindowsAppPaths(customDataRoot));
        services.AddSingleton<ILoggerProvider>(sp =>
            new LocalFileLoggerProvider(
                sp.GetRequiredService<IAppPaths>(),
                sp.GetRequiredService<ISystemClock>()));

        // Phase 04: Real SQLite WAL persistence, repositories, settings & validated config transfer
        services.AddSingleton<SqliteDatabaseService>();
        services.AddSingleton<ILocalDatabaseService>(sp => sp.GetRequiredService<SqliteDatabaseService>());
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.AddSingleton<IGameRepository, SqliteGameRepository>();
        services.AddSingleton<IProfileRepository, SqliteProfileRepository>();
        services.AddSingleton<IProfileActionJournalRepository, SqliteProfileActionJournalRepository>();
        services.AddSingleton<IGamingSessionRepository, SqliteGamingSessionRepository>();
        services.AddSingleton<IDiagnosticReportRepository, SqliteDiagnosticReportRepository>();
        services.AddSingleton<IIntegrationPreferenceRepository, SqliteIntegrationPreferenceRepository>();
        services.AddSingleton<INotificationRepository, SqliteNotificationRepository>();
        services.AddSingleton<IConfigurationTransferService, ConfigurationTransferService>();

        // Phase 07: Local game discovery adapters, library service, safe launch & process association
        services.AddSingleton<IReadOnlyRegistryLookup, WindowsReadOnlyRegistryReader>();
        services.AddSingleton<IGameDiscoveryAdapter, SteamGameDiscoveryAdapter>();
        services.AddSingleton<IGameDiscoveryAdapter, EpicGameDiscoveryAdapter>();
        services.AddSingleton<IGameDiscoveryAdapter, GogGameDiscoveryAdapter>();
        services.AddSingleton<IGameLibraryService, GameLibraryService>();
        services.AddSingleton<IProcessEnumerator, WindowsProcessEnumerator>();
        services.AddSingleton<IGameProcessMonitorService, GameProcessMonitorService>();
        services.AddSingleton<IGameLauncherService>(sp =>
            new SafeGameLauncherService(
                sp.GetRequiredService<IGameRepository>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetService<IUriLaunchHandler>()));

        // Phase 08: Safe reversible game profile engine, Windows power plan provider & restoration journal
        services.AddSingleton<IPowerPlanProvider, WindowsPowerPlanProvider>();
        services.AddSingleton<IProfileProcessActionHandler, WindowsProfileProcessActionHandler>();
        services.AddSingleton<IProfileEngineService>(sp =>
            new ProfileEngineService(
                sp.GetRequiredService<IProfileRepository>(),
                sp.GetRequiredService<IProfileActionJournalRepository>(),
                sp.GetRequiredService<IGameRepository>(),
                sp.GetRequiredService<IPowerPlanProvider>(),
                sp.GetRequiredService<IProfileProcessActionHandler>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetRequiredService<ILogger<ProfileEngineService>>(),
                sp.GetService<ISensorPollingService>()));

        // Phase 09: Provider-neutral telemetry ring buffer, PresentMon read-only probe, CSV export & session coordinator
        services.AddSingleton<IFrameRateProvider, PresentMonFrameRateProvider>();
        services.AddSingleton<ITelemetryCsvExporter, TelemetryCsvExporter>();
        services.AddSingleton<IPerformanceSessionService>(sp =>
            new PerformanceSessionService(
                sp.GetRequiredService<IGamingSessionRepository>(),
                sp.GetRequiredService<IGameRepository>(),
                sp.GetRequiredService<IProfileRepository>(),
                sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<IFrameRateProvider>(),
                sp.GetRequiredService<ITelemetryCsvExporter>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetRequiredService<ILogger<PerformanceSessionService>>()));

        // Phase 10: Evidence-based local diagnostics engine, Windows Event Log reader, path redaction & guided troubleshooting
        services.AddSingleton<IPathRedactor>(_ => new PersonalPathRedactor());
        services.AddSingleton<IWindowsEventLogReader, WindowsEventLogReader>();
        services.AddSingleton<IDiagnosticRuleEngine, DeterministicDiagnosticRuleEngine>();
        services.AddSingleton<IDiagnosticsService>(sp =>
            new DiagnosticsService(
                sp.GetRequiredService<IDiagnosticRuleEngine>(),
                sp.GetRequiredService<IWindowsEventLogReader>(),
                sp.GetRequiredService<IPathRedactor>(),
                sp.GetRequiredService<IDiagnosticReportRepository>(),
                sp.GetRequiredService<IGamingSessionRepository>(),
                sp.GetRequiredService<IGameRepository>(),
                sp.GetRequiredService<IProfileActionJournalRepository>(),
                sp.GetRequiredService<IIntegrationPreferenceRepository>(),
                sp.GetRequiredService<ILocalDatabaseService>(),
                sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<IPerformanceSessionService>(),
                sp.GetRequiredService<IAppPaths>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetRequiredService<ILogger<DiagnosticsService>>(),
                sp.GetService<ISensorPollingService>(),
                sp.GetService<IStorageVolumeProvider>(),
                sp.GetService<IGameProcessMonitorService>()));
        services.AddSingleton<ITroubleshootingService>(sp =>
            new TroubleshootingService(
                sp.GetRequiredService<IDiagnosticRuleEngine>(),
                sp.GetRequiredService<IWindowsEventLogReader>(),
                sp.GetRequiredService<IPathRedactor>(),
                sp.GetRequiredService<IGamingSessionRepository>(),
                sp.GetRequiredService<IGameRepository>(),
                sp.GetRequiredService<IProfileActionJournalRepository>(),
                sp.GetRequiredService<IIntegrationPreferenceRepository>(),
                sp.GetRequiredService<ILocalDatabaseService>(),
                sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<IPerformanceSessionService>(),
                sp.GetRequiredService<IAppPaths>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetService<ISensorPollingService>(),
                sp.GetService<IStorageVolumeProvider>(),
                sp.GetService<IGameProcessMonitorService>()));

        // Phase 11: Capability-gated RGB (OpenRGB SDK TCP), Cooling (FanControl hand-off), HWiNFO probe & Integration Hub
        services.AddSingleton<IRgbLightingService, RgbLightingService>();
        services.AddSingleton<ICoolingControlProvider, FanControlHandoffCoolingProvider>();
        services.AddSingleton<ICoolingControlService, CoolingControlService>();
        services.AddSingleton<IIntegrationAdapter>(sp =>
            new LibreHardwareMonitorIntegrationAdapter(
                sp.GetRequiredService<ISystemClock>(),
                sp.GetService<ISensorPollingService>()));
        services.AddSingleton<IIntegrationAdapter, OpenRgbIntegrationAdapter>();
        services.AddSingleton<IIntegrationAdapter, FanControlIntegrationAdapter>();
        services.AddSingleton<IIntegrationAdapter>(sp =>
            new HwInfoIntegrationAdapter(sp.GetRequiredService<ISystemClock>()));
        services.AddSingleton<IIntegrationAdapter, PresentMonIntegrationAdapter>();
        services.AddSingleton<IIntegrationHubService>(sp =>
            new IntegrationHubService(
                sp.GetServices<IIntegrationAdapter>(),
                sp.GetRequiredService<IIntegrationPreferenceRepository>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetRequiredService<ILogger<IntegrationHubService>>(),
                sp.GetService<IUriLaunchHandler>()));

        // Phase 12: Notification Centre, opt-in standard-user Windows startup & full lifecycle coordinator
        services.AddSingleton<IWindowsDesktopNotificationSender, UnavailableWindowsDesktopNotificationSender>();
        services.AddSingleton<INotificationCenterService>(sp =>
            new NotificationCenterService(
                sp.GetRequiredService<INotificationRepository>(),
                sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<IWindowsDesktopNotificationSender>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetRequiredService<ILogger<NotificationCenterService>>(),
                activeGameProvider: () => sp.GetRequiredService<IGameProcessMonitorService>().ActiveGame,
                activeProfileIdProvider: () => sp.GetRequiredService<IProfileEngineService>().ActiveProfile?.ProfileId,
                profileRepository: sp.GetRequiredService<IProfileRepository>()));
        services.AddSingleton<IStartupRegistrationService, WindowsStartupRegistrationService>();
        services.AddSingleton<IAppLifecycleCoordinator>(sp =>
            new AppLifecycleCoordinator(
                sp.GetRequiredService<IPerformanceSessionService>(),
                sp.GetRequiredService<IProfileEngineService>(),
                sp.GetRequiredService<IGameProcessMonitorService>(),
                sp.GetRequiredService<ILogger<AppLifecycleCoordinator>>(),
                sp.GetService<ISensorPollingService>(),
                sp.GetService<IIntegrationHubService>()));

        services.AddSingleton<IWorkspacePageDataProvider, ProductionUnavailableDataProvider>();

        return services;
    }
}
