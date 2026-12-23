using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

public static class HardwareServiceCollectionExtensions
{
    /// <summary>
    /// Registers the production read-only composite hardware provider (LibreHardwareMonitor with network disabled,
    /// zero-WMI Windows NetworkInterface, zero-WMI Windows PDH CPU clocks &amp; per-drive storage speeds,
    /// zero-WMI SMBIOS RAM &amp; CPU topology specs, and optional passive HWiNFO64 Shared Memory supplementation).
    /// </summary>
    public static IServiceCollection AddGamePilotHardwareMonitoring(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ISystemHardwareInfoProvider, WindowsSystemHardwareInfoProvider>();
        services.AddSingleton<IStorageVolumeProvider, WindowsDriveInfoStorageProvider>();
        services.AddSingleton<LibreHardwareMonitorProvider>();
        services.AddSingleton<WindowsNetworkTelemetryProvider>();
        services.AddSingleton<WindowsPdhTelemetryProvider>();
        services.AddSingleton<HwInfoSharedMemoryReader>();
        services.AddSingleton<IHardwareTelemetryProvider, CompositeHardwareTelemetryProvider>();
        services.AddSingleton<IHardwareProjectionService, HardwareProjectionService>();
        services.AddSingleton<ISensorPollingService>(sp =>
            new SensorPollingService(
                sp.GetRequiredService<IHardwareTelemetryProvider>(),
                sp.GetRequiredService<ISystemClock>(),
                sp.GetRequiredService<ILogger<SensorPollingService>>()));

        return services;
    }
}
