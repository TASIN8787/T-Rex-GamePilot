using TRex.GamePilot.Core.Models;

namespace TRex.GamePilot.Core.Abstractions;

public interface IWorkspacePageDataProvider
{
    bool IsDesignPreviewMode { get; }

    OverviewSnapshot GetOverview();

    HardwareSnapshot GetHardware();

    CoolingSnapshot GetCooling();

    RgbSnapshot GetRgbLighting();

    GameLibrarySnapshot GetGameLibrary();

    ProfilesSnapshot GetProfiles();

    PerformanceSnapshot GetPerformance();

    DiagnosticsSnapshot GetDiagnostics();

    TroubleshootingSnapshot GetTroubleshooting();

    IntegrationsSnapshot GetIntegrations();

    NotificationsSnapshot GetNotifications();

    IReadOnlyList<SettingsCategoryDescriptor> GetSettingsCategories();
}
