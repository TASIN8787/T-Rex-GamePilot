using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Models;

namespace TRex.GamePilot.Infrastructure.Data;

/// <summary>
/// Production data provider prior to Phases 04–12 service integration.
/// Never fabricates sensor readings, FPS metrics, games, sessions, or connected integrations.
/// </summary>
public sealed class ProductionUnavailableDataProvider : IWorkspacePageDataProvider
{
    private static readonly IReadOnlyList<double> EmptyPoints = [];

    public bool IsDesignPreviewMode => false;

    public OverviewSnapshot GetOverview() => new(
        Header: new(
            DataAvailabilityState.Unavailable,
            "MONITORING IDLE • PROVIDER NOT CONNECTED",
            "None (Phase 05)",
            "Real hardware monitoring connects in Phase 05. No simulated values are shown in production mode."),
        BannerTitle: "System Monitoring Ready for Provider Setup",
        BannerDescription: "Application shell active in local-first, low-resource mode. Live hardware sensors, game detection and diagnostic scans connect in Phases 05–10 without displaying placeholder readings.",
        BannerChipText: "IDLE • NO PROVIDER CONNECTED",
        KpiMetrics:
        [
            new("cpu", "CPU", "Provider not connected", "\uE950", "—", "%", "Awaiting Phase 05", "Temp: —  •  Clock: —  •  Power: —", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("gpu", "GPU", "Provider not connected", "\uE7F4", "—", "%", "Awaiting Phase 05", "Temp: —  •  VRAM: —  •  Clock: —", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("ram", "Memory", "Provider not connected", "\uE964", "—", "GB", "Awaiting Phase 05", "Used: — / —  •  Speed: —", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("storage", "Storage", "Provider not connected", "\uEDA2", "—", "TB", "Awaiting Phase 05", "Read: —  •  Write: —  •  Health: —", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
        ],
        UtilizationChart: new("CPU & GPU Utilization (Last 60s)", "CPU: —", "GPU: —", "%", EmptyPoints, EmptyPoints, "No live samples — hardware polling starts in Phase 05"),
        ThermalChart: new("System Temperatures & Fan Speeds", "CPU: —", "GPU: —", "°C", EmptyPoints, EmptyPoints, "No thermal or fan readings — provider connects in Phase 05"),
        ActiveGameTitle: null,
        ActiveGameProfile: null,
        ActiveGameDuration: null,
        HealthRows:
        [
            new("health-temp", "System", "Temperatures", "—", "", "Awaiting sensor provider (Phase 05)", DataAvailabilityState.Unavailable, "\uE9CA"),
            new("health-ram", "System", "Memory Pressure", "—", "", "Awaiting sensor provider (Phase 05)", DataAvailabilityState.Unavailable, "\uE964"),
            new("health-disk", "System", "Storage Health", "—", "", "Awaiting S.M.A.R.T. reader (Phase 05)", DataAvailabilityState.Unavailable, "\uEDA2"),
            new("health-privacy", "System", "Privacy Posture", "Local", "", "Zero cloud upload; local-first mode", DataAvailabilityState.Normal, "\uE838"),
        ],
        RecentActivity:
        [
            new("Application shell initialized", "Native WinUI 3 shell active in standard-user mode.", "Startup", DiagnosticSeverity.Healthy),
            new("Low-resource defaults loaded", "2.0s preset configured; polling remains idle until Phase 05.", "Startup", DiagnosticSeverity.Information),
            new("Optional integrations idle", "Core app operates cleanly with 0 external companion tools.", "Startup", DiagnosticSeverity.Information),
        ]);

    public HardwareSnapshot GetHardware() => new(
        Header: new(
            DataAvailabilityState.Unavailable,
            "0 PROVIDERS CONNECTED",
            "Hardware Provider Pending (Phase 05)",
            "Read-only hardware discovery and sensor collection will connect in Phase 05. Unsupported and absent sensors are always shown transparently."),
        InventoryCards:
        [
            new(HardwareCategory.Processor, "CPU", "Not yet discovered", "Utilization: —  •  Temp: —  •  Clock: —", "Provider connects in Phase 05", "UNAVAILABLE", DataAvailabilityState.Unavailable, "\uE950"),
            new(HardwareCategory.Graphics, "GPU", "Not yet discovered", "Load: —  •  Temp: —  •  VRAM: —", "Provider connects in Phase 05", "UNAVAILABLE", DataAvailabilityState.Unavailable, "\uE7F4"),
            new(HardwareCategory.Memory, "Memory", "Not yet discovered", "Used: — / —  •  Speed: —", "Provider connects in Phase 05", "UNAVAILABLE", DataAvailabilityState.Unavailable, "\uE964"),
            new(HardwareCategory.Storage, "Storage", "Not yet discovered", "Capacity: —  •  Temp: —  •  Health: —", "Provider connects in Phase 05", "UNAVAILABLE", DataAvailabilityState.Unavailable, "\uEDA2"),
            new(HardwareCategory.Motherboard, "Motherboard", "Not yet discovered", "BIOS: —  •  Chipset: —  •  Fan Headers: —", "Provider connects in Phase 05", "UNAVAILABLE", DataAvailabilityState.Unavailable, "\uE964"),
            new(HardwareCategory.Cooling, "Cooling", "Not yet discovered", "CPU Fan: —  •  Case Fans: —", "Read-only monitoring connects in Phase 05", "UNAVAILABLE", DataAvailabilityState.Unavailable, "\uE9CA"),
            new(HardwareCategory.Network, "Network", "Not yet discovered", "Down: —  •  Up: —  •  Link: —", "Adapter discovery connects in Phase 05", "UNAVAILABLE", DataAvailabilityState.Unavailable, "\uE701"),
        ],
        CpuName: "Processor (Not yet discovered — Phase 05)",
        CpuKpis:
        [
            new("cpu-util", "Utilization", "CPU package", "\uE950", "—", "%", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("cpu-temp", "Temperature", "Package sensor", "\uE9CA", "—", "°C", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("cpu-clock", "Clock", "Effective clock", "\uE916", "—", "GHz", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("cpu-power", "Package Power", "RAPL / sensor", "\uE945", "—", "W", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("cpu-cores", "Core Count", "Topology", "\uE950", "—", "", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("cpu-threads", "Logical Threads", "Topology", "\uE950", "—", "", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
        ],
        CpuCoreLoads: [],
        CpuLoadChart: new("CPU Load History (Last 60s)", "Package Load: —", "Average: —", "%", EmptyPoints, EmptyPoints, "No live CPU load samples in production until Phase 05."),
        CpuTempChart: new("CPU Temperature History", "Package Temp: —", "Core Max: —", "°C", EmptyPoints, EmptyPoints, "No live CPU thermal samples in production until Phase 05."),
        CpuSensors: [],
        GpuName: "Graphics Card (Not yet discovered — Phase 05)",
        GpuKpis:
        [
            new("gpu-load", "GPU Load", "3D engine", "\uE7F4", "—", "%", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("gpu-temp", "Core Temp", "Die sensor", "\uE9CA", "—", "°C", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("gpu-vram", "Memory Load", "VRAM usage", "\uE964", "—", "%", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("gpu-clock", "GPU Clock", "Core frequency", "\uE916", "—", "GHz", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("gpu-power", "Power Draw", "Board power", "\uE945", "—", "W", "Unavailable", "Provider pending", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("gpu-fan", "Fan Speed", "Cooling", "\uE9CA", "—", "RPM", "Unavailable", "Integrated GPUs may omit fan sensors", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
        ],
        GpuLoadVramChart: new("GPU Load & VRAM History", "GPU Load: —", "VRAM: —", "%", EmptyPoints, EmptyPoints, "No live GPU telemetry until Phase 05."),
        GpuTempChart: new("GPU Temperature History", "Core Temp: —", "Hotspot: —", "°C", EmptyPoints, EmptyPoints, "No live GPU thermal telemetry until Phase 05."),
        GpuSensors: [],
        MemorySensors: [],
        StorageDrives: [],
        MotherboardSensors: [],
        CompatibilityEntries:
        [
            new("compat-lhm", "Provider", "Hardware Sensor Provider", "Not Connected", "", "Read-only adapter planned for Phase 05 (LibreHardwareMonitor license/API review)", DataAvailabilityState.Unavailable, "\uE950"),
            new("compat-smart", "Storage", "Drive S.M.A.R.T. Health", "Unavailable", "", "Pending Phase 05 read-only provider", DataAvailabilityState.Unavailable, "\uEDA2"),
            new("compat-fan", "Cooling", "Fan RPM Sensors", "Unavailable", "", "Monitoring and direct control are strictly separated", DataAvailabilityState.Unavailable, "\uE9CA"),
        ]);

    public CoolingSnapshot GetCooling() => new(
        Header: new(
            DataAvailabilityState.Unavailable,
            "READ-ONLY • NO CONTROLLER CONNECTED",
            "None (Phase 05 & 11)",
            "Fan speed control requires a verified, documented integration confirming device support. Direct fan writes are never performed without capability confirmation."),
        ActivePreset: "Unavailable (Read-Only)",
        DirectControlSupported: false,
        ControlCapabilityMessage: "No verified cooling control provider is connected. Direct fan-curve edits remain disabled; when monitoring connects in Phase 05, RPM telemetry will display read-only and Phase 11 will provide safe companion-app hand-offs.",
        FailSafeDescription: "Hardware remains under motherboard BIOS / VBIOS default thermal curves whenever no verified cooling controller is active.",
        Fans: [],
        CurvePoints: [],
        MinSpeedDisplay: "—",
        TargetTempDisplay: "—",
        MaxSpeedDisplay: "—",
        HysteresisDisplay: "—",
        ResponseTimeDisplay: "—");

    public RgbSnapshot GetRgbLighting() => new(
        Header: new(
            DataAvailabilityState.Unavailable,
            "OPENRGB NOT CONNECTED",
            "None (Phase 11)",
            "T-Rex GamePilot does not ship proprietary RGB kernel drivers. Connect a verified OpenRGB SDK server in Phase 11 to view supported devices."),
        ProviderConnected: false,
        MasterEnabled: false,
        MasterBrightnessPercent: 0,
        ActiveEffect: "Unavailable",
        SelectedHexColor: "#4169F5",
        ConflictWarning: null,
        Devices: [],
        Profiles: []);

    public GameLibrarySnapshot GetGameLibrary() => new(
        Header: new(
            DataAvailabilityState.Empty,
            "0 GAMES INDEXED",
            "Local Discovery (Phase 07)",
            "Local Steam, Epic Games, GOG manifest discovery and manual executable selection connect in Phase 07. No account credentials or DRM bypass are ever used."),
        Games: []);

    public ProfilesSnapshot GetProfiles() => new(
        Header: new(
            DataAvailabilityState.Empty,
            "GLOBAL DEFAULT ONLY (IDLE)",
            "Profile Engine (Phase 08)",
            "Reversible per-game profiles with explicit user approval and a durable SQLite restoration journal connect in Phase 08."),
        ActiveProfileBanner: null,
        Profiles:
        [
            new(
                "global-default",
                "Global Default Profile",
                "Baseline local-first low-resource defaults (2.0s sampling preset, zero system overrides).",
                "Low Resource (2.0s)",
                "Default fallback",
                IsDefault: true,
                IsActive: false,
                PowerPlanName: "System unchanged (requires explicit approval in Phase 08)",
                CompanionAppsSummary: "None configured",
                BackgroundRulesSummary: "None (essential, security and anti-cheat processes are permanently protected)"),
        ],
        RestorationHistory: []);

    public PerformanceSnapshot GetPerformance() => new(
        Header: new(
            DataAvailabilityState.Unavailable,
            "MONITORING IDLE • 0 SESSIONS",
            "Performance Service (Phase 09)",
            "Bounded telemetry ring buffers, session recording, comparisons and CSV exports connect in Phase 09. FPS remains unavailable without a verified PresentMon provider."),
        ActiveTimeWindow: "1m",
        LiveMetrics:
        [
            new("perf-cpu", "CPU", "Not connected", "\uE950", "—", "%", "Unavailable", "Phase 05/09", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("perf-gpu", "GPU", "Not connected", "\uE7F4", "—", "%", "Unavailable", "Phase 05/09", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("perf-ram", "Memory", "Not connected", "\uE964", "—", "GB", "Unavailable", "Phase 05/09", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("perf-vram", "VRAM", "Not connected", "\uE7F4", "—", "GB", "Unavailable", "Phase 05/09", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("perf-fans", "Fan Speeds", "Not connected", "\uE9CA", "—", "RPM", "Unavailable", "Phase 05/09", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
            new("perf-net", "Network", "Not connected", "\uE701", "—", "Mbps", "Unavailable", "Phase 05/09", "IDLE", DataAvailabilityState.Unavailable, EmptyPoints),
        ],
        UtilizationChart: new("CPU & GPU Utilization (Last 60s)", "CPU: —", "GPU: —", "%", EmptyPoints, EmptyPoints, "No recorded telemetry points."),
        ThermalChart: new("System Temperatures (Last 60s)", "CPU: —", "GPU: —", "°C", EmptyPoints, EmptyPoints, "No recorded temperature points."),
        PresentMonConnected: false,
        FpsDisplay: "—",
        OnePercentLowDisplay: "—",
        FrameTimeDisplay: "—",
        PresentMonStatusMessage: "FPS and frame-time monitoring require an installed, compatible PresentMon provider (Phase 09/11). GamePilot never fabricates FPS metrics.",
        Sessions: [],
        DatabaseSizeDisplay: "0.0 MB",
        DatabaseCapDisplay: "500 MB cap (configured in Phase 04)",
        RecordedSessionCount: 0,
        RetentionPolicyLabel: "30 days (Low-resource default)");

    public DiagnosticsSnapshot GetDiagnostics() => new(
        Header: new(
            DataAvailabilityState.Empty,
            "NO SCANS RUN YET",
            "Diagnostics Engine (Phase 10)",
            "Evidence-based diagnostic scans inspect only supported local sensor data, app logs and permitted Windows Event Log entries. Never uploads reports."),
        OverallHealthSummary: "No diagnostic scan has been run yet.",
        LastScanLabel: "Last scan: Never",
        HealthCards:
        [
            new(HardwareCategory.Processor, "Hardware Telemetry", "Not scanned", "Awaiting Phase 05 sensor provider", "0 sensors sampled", "IDLE", DataAvailabilityState.Unavailable, "\uE950"),
            new(HardwareCategory.Motherboard, "Windows Environment", "Not scanned", "Permitted event-log checks in Phase 10", "0 events inspected", "IDLE", DataAvailabilityState.Empty, "\uE770"),
            new(HardwareCategory.Graphics, "Game Environment", "Not scanned", "Game library & session checks in Phase 07–10", "0 games indexed", "IDLE", DataAvailabilityState.Empty, "\uE7FC"),
            new(HardwareCategory.Cooling, "Monitoring Status", "Idle", "Local-first low-resource defaults active", "Zero background workers running", "IDLE", DataAvailabilityState.Normal, "\uE95E"),
        ],
        ConfirmedObservationsCount: 0,
        PotentialIssuesCount: 0,
        WarningsCount: 0,
        CriticalErrorsCount: 0,
        RecentReports: [],
        ScanProgressPercent: 0,
        ScanStageLabel: "Ready — diagnostic scan engine connects in Phase 10.",
        ScanMatrix:
        [
            new("Hardware Telemetry", "CPU, GPU, RAM, storage & fan sensors", "Pending (Phase 10)", DataAvailabilityState.Unavailable),
            new("Cooling & Thermal", "Thermal delta & cooling provider status", "Pending (Phase 10)", DataAvailabilityState.Unavailable),
            new("Windows Environment", "Permitted application/system event logs", "Pending (Phase 10)", DataAvailabilityState.Unavailable),
            new("Game Processes", "Session exit codes & crash records", "Pending (Phase 10)", DataAvailabilityState.Unavailable),
            new("Integrations", "Provider heartbeat & capability checks", "Pending (Phase 10)", DataAvailabilityState.Unavailable),
        ],
        ScanLogLines: ["[Idle] No diagnostic scan executed yet. Deterministic rule evaluation connects in Phase 10."],
        Findings: []);

    public TroubleshootingSnapshot GetTroubleshooting() => new(
        Header: new(
            DataAvailabilityState.Normal,
            "12 PLAYBOOKS REGISTERED • LIVE CHECKS IN PHASE 10",
            "Local Troubleshooting Catalogue",
            "Browse non-destructive troubleshooting categories and preview the 5-step guided wizard workflow. Automated live evidence checks connect in Phase 10."),
        Categories: CreateTroubleshootingCategories(),
        WizardSteps: CreateDefaultWizardSteps());

    public IntegrationsSnapshot GetIntegrations() => new(
        Header: new(
            DataAvailabilityState.Unavailable,
            "0 OF 5 INTEGRATIONS CONNECTED",
            "Integrations Catalogue (Phase 11)",
            "Every companion integration is optional, isolated and capability-gated. Core GamePilot launches and runs cleanly with zero external tools installed."),
        Integrations:
        [
            new("librehardwaremonitor", "LibreHardwareMonitor", "Core Read-Only Sensor Telemetry", "Not verified yet", ProviderConnectionState.NotConfigured, "NOT CONFIGURED",
                "Read-only CPU, GPU, RAM, storage and motherboard sensor telemetry behind an isolated adapter.", "In-process adapter (Phase 05)", "MPL-2.0 review required before Phase 05",
                ["Read-only temperatures, loads, clocks and fan RPMs", "Graceful unavailable/unsupported sensor reporting", "No overclocking or voltage writes"]),
            new("openrgb", "OpenRGB", "RGB Lighting Integration", "Not installed / Not scanned", ProviderConnectionState.NotConfigured, "NOT CONNECTED",
                "Multi-vendor peripheral and component RGB sync via documented OpenRGB SDK protocol.", "localhost:6742 (Phase 11)", "GPL-2.0 / SDK protocol review before Phase 11",
                ["Capability-gated color, brightness and effect sync", "Conflict detection with vendor lighting apps", "Prior-state restoration where supported"]),
            new("fancontrol", "FanControl", "Cooling Companion Hand-Off", "Not installed / Not scanned", ProviderConnectionState.NotConfigured, "HAND-OFF ONLY",
                "Advanced fan curve companion application. GamePilot separates monitoring from control and uses safe hand-offs when direct control is unsupported.", "Companion hand-off (Phase 11)", "External user-installed app (not bundled)",
                ["Safe companion app launch hand-off", "Read-only cooling sensor display", "BIOS fallback safety preservation"]),
            new("hwinfo", "HWiNFO", "Extended Sensor Telemetry", "Not installed / Not scanned", ProviderConnectionState.NotConfigured, "NOT CONNECTED",
                "Optional extended hardware telemetry provider via documented shared-memory interface (license dependent).", "Shared memory (Phase 11)", "Commercial/redistribution terms review required",
                ["Optional read-only extended sensor source", "Never bundled without explicit redistribution rights"]),
            new("presentmon", "Intel PresentMon", "FPS & Frame-Time Analytics", "Not installed / Not scanned", ProviderConnectionState.NotConfigured, "NOT CONNECTED",
                "Accurate frame-time, average FPS and 1% low capture during gaming sessions.", "PresentMon service (Phase 09/11)", "MIT / Intel license & API review before Phase 09",
                ["Real frame-time and 1% low capture", "Zero game memory injection", "Honest unavailable state when absent"]),
        ]);

    public NotificationsSnapshot GetNotifications() => new(
        Header: new(
            DataAvailabilityState.Empty,
            "0 UNREAD NOTIFICATIONS",
            "Notification Centre (Phase 12)",
            "System alerts, thermal warnings, profile restoration logs and provider notices will appear here once Phase 12 lifecycle notifications are active."),
        Items: []);

    public IReadOnlyList<SettingsCategoryDescriptor> GetSettingsCategories() => SettingsCatalog.AllCategories;

    public static IReadOnlyList<TroubleshootingCategorySnapshot> CreateTroubleshootingCategories() =>
    [
        new("thermal", "Overheating & Thermal Throttling", "Inspect sustained CPU/GPU package temperatures against thermal limits and airflow.", "\uE9CA", "Compare idle vs under-load temperatures before attributing throttling."),
        new("high-cpu", "High CPU Usage", "Identify sustained background CPU load competing with active games.", "\uE950", "Check Task Manager / recorded session background processes without stopping Windows services."),
        new("high-gpu", "High GPU Usage", "Distinguish expected 3D gaming load from stuck background GPU consumers.", "\uE7F4", "Confirm active resolution, frame cap and driver state."),
        new("low-memory", "Low Memory / Stuttering", "Evaluate physical RAM pressure, paging spikes and heavy browser helpers.", "\uE964", "Inspect available physical memory and working set trends during sessions."),
        new("low-storage", "Low Storage Space", "Check low free capacity on OS and game library drives affecting shader caches.", "\uEDA2", "Keep at least 10–15% free space on SSD volumes."),
        new("fan-cooling", "Fan & Cooling Problems", "Verify fan RPM sensor availability, BIOS curves and FanControl hand-off status.", "\uE9CA", "Separate missing RPM sensors from genuine cooling faults."),
        new("game-crashes", "Game Crashes & Exit Codes", "Review non-zero process exit events and permitted Windows Event Log crash entries.", "\uE7FC", "Collect exact event timestamps and driver version before changing settings."),
        new("stutter", "Frametime Jitter & Micro-Stutter", "Investigate frame-time spikes when a verified PresentMon provider is connected.", "\uE9D9", "Compare CPU/GPU utilization spikes alongside frame-time percentiles."),
        new("low-fps", "Low or Unstable FPS", "Check power plan, thermal state, GPU utilization and PresentMon availability.", "\uE9D9", "Never trust unmeasured FPS estimates; verify PresentMon connection first."),
        new("rgb-sync", "RGB Devices Not Syncing", "Diagnose OpenRGB SDK connection, unsupported strips or vendor app conflicts.", "\uE781", "Check whether iCUE, Armoury Crate or another RGB service holds exclusive control."),
        new("missing-sensors", "Missing Hardware Sensors", "Understand why laptops, integrated GPUs or locked EC controllers omit certain sensors.", "\uE95E", "Review Hardware > Sensor Compatibility for exact availability categories."),
        new("game-detection", "Game Detection & Launch Issues", "Resolve custom launcher folders, multi-executable games and ambiguous process matches.", "\uE7FC", "Configure manual executable mapping in Game Library > Add Game (Phase 07)."),
    ];

    public static IReadOnlyList<TroubleshootingWizardStep> CreateDefaultWizardSteps() =>
    [
        new(1, "Symptom Select", "Select the symptom category you want to investigate. No system settings are changed during selection.",
            ["Selected workflow: Non-destructive guided diagnostic checklist", "Scope: Local read-only telemetry, logs and configuration only"],
            "Awaiting symptom confirmation and live evidence collection (Phase 10).",
            "Proceed to Step 2 to review which local data sources will be checked."),
        new(2, "Live Check", "Inspect supported read-only sensors, app logs and permitted Windows Event Log records.",
            ["Sensor Provider: Not connected yet (Phase 05)", "Windows Event Log Reader: Scheduled for Phase 10", "Registry / BIOS / Kernel writes: Permanently disabled"],
            "No live hardware evidence collected in Phase 03 UI preview.",
            "Continue to Step 3 to inspect the evidence summary template."),
        new(3, "Evidence Collected", "Review verified local observations separately from suspected causes.",
            ["Observation: Local-first configuration verified (zero telemetry upload)", "Observation: Sensor provider not connected — thermal & fan readings unavailable", "Thermal Throttling Flag: Unavailable (insufficient evidence)"],
            "No fault is claimed without measured sensor or log evidence.",
            "Continue to Step 4 for safe, non-destructive next checks."),
        new(4, "Recommendations", "Every recommendation shows exact scope, risk and avoids destructive one-click repairs.",
            ["Connect read-only hardware provider in Phase 05 to enable live thermal baselines", "Verify OS and GPU driver versions through official vendor installers", "Inspect Windows Event Viewer for display driver recovery (Event ID 4101) if crashes occur"],
            "Recommendations remain advisory unless you explicitly approve a reversible action.",
            "Continue to Step 5 to review summary and export options."),
        new(5, "Review & Apply", "Review collected observations before saving a local redacted report.",
            ["System modifications pending: 0 (read-only checklist)", "Data upload: Disabled (local-first storage only)", "Troubleshooting wizard never overclocks, edits registry tweaks or disables Defender"],
            "Session ready for local completion summary.",
            "Save or copy report locally once Phase 10 diagnostics persistence is connected."),
    ];
}
