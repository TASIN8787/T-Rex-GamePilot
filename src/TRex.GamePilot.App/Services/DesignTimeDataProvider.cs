#if DEBUG
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Infrastructure.Data;

namespace TRex.GamePilot.App.Services;

/// <summary>
/// Strictly DEBUG-only design preview data provider matching reference Boards 01–08.
/// Compiled out of Release builds so production startup can never select sample data.
/// </summary>
internal sealed class DesignTimeDataProvider : IWorkspacePageDataProvider
{
    private static readonly double[] SampleCpuCurve = [22, 18, 25, 31, 20, 27, 42, 68, 29, 24, 38, 26, 21, 23];
    private static readonly double[] SampleGpuCurve = [34, 41, 29, 36, 44, 38, 52, 74, 46, 51, 67, 45, 48, 42];
    private static readonly double[] SampleCpuTempCurve = [44, 43, 42, 45, 48, 52, 50, 49, 47, 48, 51, 50, 48, 48];
    private static readonly double[] SampleGpuTempCurve = [52, 51, 50, 53, 56, 61, 59, 58, 56, 57, 60, 58, 57, 57];

    public bool IsDesignPreviewMode => true;

    public OverviewSnapshot GetOverview() => new(
        Header: new(
            DataAvailabilityState.Normal,
            "DESIGN PREVIEW • SAMPLE BOARD DATA",
            "DesignTimeDataProvider (DEBUG ONLY)",
            "Displaying clearly labelled design-time layout preview values derived from Boards 01–08. Not live hardware readings.",
            IsDesignPreview: true),
        BannerTitle: "System Status: Running Optimally (Design Preview)",
        BannerDescription: "Sample layout preview from Board 01 — all 4 hardware categories shown for layout QA only; switch off --design-preview for honest production states.",
        BannerChipText: "DESIGN PREVIEW • SAMPLE DATA",
        KpiMetrics:
        [
            new("cpu", "CPU", "Sample CPU (Board 01)", "\uE950", "23", "%", "48°C • 3.60 GHz • 65 W", "Sample preview • Not live PC telemetry", "PREVIEW", DataAvailabilityState.Normal, SampleCpuCurve),
            new("gpu", "GPU", "Sample GPU (Board 01)", "\uE7F4", "42", "%", "57°C • 6.2/12 GB VRAM", "Sample preview • Not live PC telemetry", "PREVIEW", DataAvailabilityState.Normal, SampleGpuCurve),
            new("ram", "Memory", "32 GB DDR5 (Sample)", "\uE964", "12.4", "GB", "39% used • 32 GB total", "Speed: 6000 MHz (Design preview)", "PREVIEW", DataAvailabilityState.Normal, [36, 37, 38, 39, 38, 39, 39]),
            new("storage", "Storage", "NVMe SSD (Sample)", "\uEDA2", "1.2", "TB", "60% of 2.0 TB used", "Read: 240 MB/s • Write: 18 MB/s", "PREVIEW", DataAvailabilityState.Normal, [12, 18, 22, 14, 19, 15, 16]),
        ],
        UtilizationChart: new("CPU & GPU Utilization (Last 60s — Preview)", "CPU: 23% (Sample)", "GPU: 42% (Sample)", "%", SampleCpuCurve, SampleGpuCurve, ""),
        ThermalChart: new("System Temperatures & Fans (Preview)", "CPU: 48°C • 1240 RPM", "GPU: 57°C • 1100 RPM", "°C", SampleCpuTempCurve, SampleGpuTempCurve, ""),
        ActiveGameTitle: "Sample Title (Board 01 Preview)",
        ActiveGameProfile: "Balanced Gaming (Preview)",
        ActiveGameDuration: "Running: 01h 42m (Sample)",
        HealthRows:
        [
            new("h-temp", "Preview", "Temperatures", "48°C / 57°C", "", "Design preview sample", DataAvailabilityState.Normal, "\uE9CA"),
            new("h-ram", "Preview", "Memory", "39%", "", "Design preview sample", DataAvailabilityState.Normal, "\uE964"),
            new("h-disk", "Preview", "Storage", "60%", "", "Design preview sample", DataAvailabilityState.Normal, "\uEDA2"),
            new("h-prov", "Preview", "Monitoring", "Preview", "", "DEBUG-only DesignTimeDataProvider", DataAvailabilityState.Normal, "\uE95E"),
        ],
        RecentActivity:
        [
            new("Design preview mode active", "Using DEBUG-only sample fixtures from Boards 01–08.", "Preview", DiagnosticSeverity.Information),
            new("Sample session started", "Illustrative entry for layout verification.", "1h 42m ago", DiagnosticSeverity.Healthy),
            new("Sample diagnostic scan complete", "0 critical issues (sample fixture).", "2h ago", DiagnosticSeverity.Healthy),
        ]);

    public HardwareSnapshot GetHardware() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 7 SAMPLE COMPONENTS", "DesignTimeDataProvider (DEBUG ONLY)", "Sample layout preview from Board 03. Not live PC sensors.", IsDesignPreview: true),
        InventoryCards:
        [
            new(HardwareCategory.Processor, "CPU", "Sample Desktop Processor", "23% Utilization • 48°C • 3.60 GHz • 65 W", "Sample 20 Cores / 28 Threads", "PREVIEW", DataAvailabilityState.Normal, "\uE950"),
            new(HardwareCategory.Graphics, "GPU", "Sample Discrete Graphics", "42% Utilization • 57°C • 6.2 GB VRAM • 215 W", "Sample PCIe 4.0 GPU", "PREVIEW", DataAvailabilityState.Normal, "\uE7F4"),
            new(HardwareCategory.Memory, "Memory", "32 GB DDR5 RAM (Sample)", "12.4 GB / 32 GB (39%) • 6000 MHz • Dual Channel", "CAS Latency CL36 (Sample)", "PREVIEW", DataAvailabilityState.Normal, "\uE964"),
            new(HardwareCategory.Storage, "Storage", "2 TB NVMe SSD (Sample)", "1.2 TB / 2.0 TB (60%) • 36°C • Health: 98%", "S.M.A.R.T. preview sample", "PREVIEW", DataAvailabilityState.Normal, "\uEDA2"),
            new(HardwareCategory.Motherboard, "Motherboard", "Sample ATX Motherboard", "BIOS v1601 • Chipset: 42°C • 6 Fan Headers", "Vcore 1.21V • VRM 46°C (Sample)", "PREVIEW", DataAvailabilityState.Normal, "\uE964"),
            new(HardwareCategory.Cooling, "Cooling", "Sample AIO + 4 Case Fans", "CPU Fan: 1240 RPM • Pump: 2400 RPM", "Read-only preview", "PREVIEW", DataAvailabilityState.Normal, "\uE9CA"),
            new(HardwareCategory.Network, "Network", "Wi-Fi 6E Adapter (Sample)", "Down: 42.1 Mbps • Ping: 12 ms", "Connected (Sample)", "PREVIEW", DataAvailabilityState.Normal, "\uE701"),
        ],
        CpuName: "Sample Desktop Processor (Board 03 Preview)",
        CpuKpis:
        [
            new("cpu-util", "Utilization", "Package total", "\uE950", "23", "%", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, SampleCpuCurve),
            new("cpu-temp", "Temperature", "Package sensor", "\uE9CA", "48", "°C", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, SampleCpuTempCurve),
            new("cpu-clock", "Clock", "Average core", "\uE916", "3.60", "GHz", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("cpu-power", "Package Power", "RAPL sensor", "\uE945", "65", "W", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("cpu-cores", "Core Count", "Topology", "\uE950", "20", "", "8 P / 12 E (Sample)", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("cpu-threads", "Threads", "Logical", "\uE950", "28", "", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
        ],
        CpuCoreLoads:
        [
            new(0, "C0", 14), new(1, "C1", 22), new(2, "C2", 31), new(3, "C3", 19),
            new(4, "C4", 28), new(5, "C5", 45), new(6, "C6", 18), new(7, "C7", 24),
        ],
        CpuLoadChart: new("CPU Load History (Last 60s — Preview)", "Package: 23%", "Avg: 23%", "%", SampleCpuCurve, [], ""),
        CpuTempChart: new("CPU Temperature History (Preview)", "Package: 48°C", "Core Max: 52°C", "°C", SampleCpuTempCurve, SampleGpuTempCurve, ""),
        CpuSensors:
        [
            new("s1", "CPU", "Package Temperature", "48", "°C", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("s2", "CPU", "Package Power", "65", "W", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("s3", "CPU", "Vcore", "1.21", "V", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("s4", "CPU", "Clock (P-Core Avg)", "3.60", "GHz", "DesignTimeDataProvider", DataAvailabilityState.Normal),
        ],
        GpuName: "Sample Discrete GPU (Board 03 Preview)",
        GpuKpis:
        [
            new("gpu-load", "GPU Load", "3D engine", "\uE7F4", "42", "%", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, SampleGpuCurve),
            new("gpu-temp", "Core Temp", "Die sensor", "\uE9CA", "57", "°C", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, SampleGpuTempCurve),
            new("gpu-vram", "Memory Load", "6.2 / 12 GB", "\uE964", "52", "%", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("gpu-clock", "GPU Clock", "Core frequency", "\uE916", "2.45", "GHz", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("gpu-power", "Power Draw", "Board power", "\uE945", "215", "W", "Sample", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("gpu-fan", "Fan Speed", "Dual fan", "\uE9CA", "1100", "RPM", "35% duty (Sample)", "Preview", "PREVIEW", DataAvailabilityState.Normal, []),
        ],
        GpuLoadVramChart: new("GPU Load & VRAM History (Preview)", "GPU: 42%", "VRAM: 52%", "%", SampleGpuCurve, [48, 50, 51, 52, 52, 53, 52], ""),
        GpuTempChart: new("GPU Temperature History (Preview)", "Core: 57°C", "Hotspot: 66°C", "°C", SampleGpuTempCurve, [60, 61, 62, 64, 65, 67, 66], ""),
        GpuSensors:
        [
            new("g1", "GPU", "GPU Core Temperature", "57", "°C", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("g2", "GPU", "Hotspot Temperature", "66", "°C", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("g3", "GPU", "Fan 1 RPM", "1100", "RPM", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("g4", "GPU", "PCIe Slot Power", "34", "W", "DesignTimeDataProvider", DataAvailabilityState.Normal),
        ],
        MemorySensors:
        [
            new("m1", "RAM", "Used Memory", "12.4", "GB", "32 GB DDR5 (Sample)", DataAvailabilityState.Normal, "\uE964"),
            new("m2", "RAM", "Available Memory", "19.6", "GB", "39% utilized (Sample)", DataAvailabilityState.Normal, "\uE964"),
            new("m3", "RAM", "Memory Clock", "6000", "MHz", "CAS Latency CL36 (Sample)", DataAvailabilityState.Normal, "\uE964"),
        ],
        StorageDrives:
        [
            new("d1", "NVMe 0", "Primary NVMe SSD 2 TB (Sample)", "36", "°C", "Used: 1.2 TB (60%) • Health: 98% S.M.A.R.T.", DataAvailabilityState.Normal, "\uEDA2"),
            new("d2", "NVMe 1", "Secondary NVMe SSD 1 TB (Sample)", "32", "°C", "Used: 450 GB (45%) • Health: 99% S.M.A.R.T.", DataAvailabilityState.Normal, "\uEDA2"),
        ],
        MotherboardSensors:
        [
            new("mb1", "Board", "Chipset Temperature", "42", "°C", "BIOS v1601 (Sample)", DataAvailabilityState.Normal),
            new("mb2", "Board", "VRM Temperature", "46", "°C", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("mb3", "Board", "+12V Rail", "12.08", "V", "DesignTimeDataProvider", DataAvailabilityState.Normal),
            new("mb4", "Board", "+5V / +3.3V Rails", "5.02 / 3.31", "V", "DesignTimeDataProvider", DataAvailabilityState.Normal),
        ],
        CompatibilityEntries:
        [
            new("c1", "Provider", "Available Sensors (Sample)", "42 of 42", "", "CPU, GPU, RAM, Motherboard, Fans, Drive S.M.A.R.T.", DataAvailabilityState.Normal, "\uE73E"),
            new("c2", "Cooling", "GPU Fan Direct Override", "Unsupported", "", "Managed by GPU VBIOS — read-only monitoring", DataAvailabilityState.Unsupported, "\uE7BA"),
            new("c3", "Laptop EC", "OEM Embedded Controller", "Unavailable", "", "Sample unavailable state for laptop EC sensors", DataAvailabilityState.Unavailable, "\uE946"),
        ]);

    public CoolingSnapshot GetCooling() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 5 SAMPLE FANS", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Cooling Centre layout from Board 03. Direct fan control remains disabled until Phase 11 verified capability.", IsDesignPreview: true),
        ActivePreset: "Balanced (Preview)",
        DirectControlSupported: false,
        ControlCapabilityMessage: "Design Preview: Fan curve visual layout shown below; direct hardware fan writes remain disabled until Phase 11 verified integration.",
        FailSafeDescription: "Fail-Safe Mode: BIOS Fallback — if GamePilot or a companion controller disconnects, hardware reverts to BIOS thermal curves.",
        Fans:
        [
            new("f1", "CPU Fan (AIO)", "1240 RPM", "45%", "CPU Core (48°C)", "Balanced (Preview)", false, DataAvailabilityState.Normal),
            new("f2", "AIO Pump", "2400 RPM", "100%", "Liquid (34°C)", "Fixed 100% (Preview)", false, DataAvailabilityState.Normal),
            new("f3", "GPU Fans 1 & 2", "1100 RPM", "35%", "GPU Core (57°C)", "VBIOS Auto (Read-Only)", false, DataAvailabilityState.Normal),
            new("f4", "Front Intake Fans", "980 RPM", "38%", "Motherboard VRM (46°C)", "Balanced (Preview)", false, DataAvailabilityState.Normal),
            new("f5", "Rear Exhaust Fan", "920 RPM", "35%", "Case Temp (38°C)", "Quiet (Preview)", false, DataAvailabilityState.Normal),
        ],
        CurvePoints: [new(20, 25), new(35, 30), new(50, 45), new(65, 72), new(80, 95), new(90, 100)],
        MinSpeedDisplay: "25%",
        TargetTempDisplay: "50°C",
        MaxSpeedDisplay: "100% @ 85°C",
        HysteresisDisplay: "3°C",
        ResponseTimeDisplay: "2.0s");

    public RgbSnapshot GetRgbLighting() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 6 SAMPLE RGB ZONES", "DesignTimeDataProvider (DEBUG ONLY)", "Sample RGB layout from Board 04. Real OpenRGB SDK communication connects in Phase 11.", IsDesignPreview: true),
        ProviderConnected: true,
        MasterEnabled: true,
        MasterBrightnessPercent: 80,
        ActiveEffect: "Wave",
        SelectedHexColor: "#4169F5",
        ConflictWarning: "Sample conflict banner (Board 04): Third-party vendor RGB services can interfere with OpenRGB SDK control.",
        Devices:
        [
            new("r1", "Sample Motherboard RGB", "Motherboard", "Wave (Preview)", "OpenRGB Compatible (Sample)", ProviderConnectionState.Connected, "Synced"),
            new("r2", "Sample DDR5 Memory (4 DIMMs)", "Memory", "Colour Cycle (Preview)", "4 Zones Detected (Sample)", ProviderConnectionState.Connected, "Synced"),
            new("r3", "Sample Fan Hub (3x Fans)", "Fans", "Breathing Lime (Preview)", "Connected (Sample)", ProviderConnectionState.Connected, "Synced"),
            new("r4", "Proprietary Strip on Header 3", "Peripherals", "Unsupported", "Proprietary protocol — not supported", ProviderConnectionState.Unsupported, "Unsupported"),
            new("r5", "Rear Exhaust LED Fan", "Fans", "Disconnected", "No controller response (Sample state)", ProviderConnectionState.Disconnected, "Disconnected"),
        ],
        Profiles:
        [
            new("rp1", "Default Global", "Static electric blue, 60% brightness (Sample)", false),
            new("rp2", "Gaming Sync", "Dynamic reactive wave • Auto-triggers on game launch (Sample)", true),
            new("rp3", "Stealth Mode", "LED Off (0%) • Low-light night profile (Sample)", false),
            new("rp4", "Temperature Map", "Maps color smoothly across CPU/GPU temperature band (Sample)", false),
        ]);

    public GameLibrarySnapshot GetGameLibrary() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 5 SAMPLE GAMES", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Game Library layout from Board 05. Real local Steam/Epic/GOG discovery connects in Phase 07.", IsDesignPreview: true),
        Games:
        [
            new("g1", "Sample Action RPG", "Sample Studio", "Steam", "Installed", "SampleRPG.exe", @"D:\SteamLibrary\steamapps\common\SampleRPG\", "Today", "124h total", "Ultra Performance", "High (Steam manifest preview)", "82 FPS Avg (Sample) • CPU: 23% • GPU: 42% • Max Temp: 62°C"),
            new("g2", "Sample Motorsport Sim", "Sample Racing", "Steam", "Installed", "MotorsportSim.exe", @"D:\SteamLibrary\steamapps\common\MotorsportSim\", "2d ago", "42h total", "Balanced Gaming", "High (Steam manifest preview)", "94 FPS Avg (Sample) • CPU: 22% • GPU: 48% • Max Temp: 60°C"),
            new("g3", "Sample Fantasy Saga", "Sample Interactive", "GOG", "Installed", "FantasySaga.exe", @"D:\GOG Games\FantasySaga\", "3d ago", "86h total", "Balanced Gaming", "High (GOG local metadata preview)", "78 FPS Avg (Sample) • CPU: 21% • GPU: 44% • Max Temp: 59°C"),
            new("g4", "Sample Survival Thriller", "Sample Works", "Epic Games", "Installed", "SurvivalThriller.exe", @"D:\EpicGames\SurvivalThriller\", "4d ago", "28h total", "Quality Preset", "High (Epic manifest preview)", "58 FPS Avg (Sample) • CPU: 25% • GPU: 52% • Max Temp: 64°C"),
            new("g5", "Sample Tactical Shooter", "Sample Games", "Manual", "Installed", "TacticalShooter.exe", @"C:\Games\TacticalShooter\", "1w ago", "12h total", "Global Default", "Manual executable mapping", "No session recorded yet"),
        ]);

    public ProfilesSnapshot GetProfiles() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 4 SAMPLE PROFILES", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Profiles & Restoration layout from Board 05. Durable journal and reversible actions connect in Phase 08.", IsDesignPreview: true),
        ActiveProfileBanner: "Design Preview Active Profile: Balanced Gaming (Sample layout state)",
        Profiles:
        [
            new("p0", "Global Default Profile", "Baseline monitoring, 2.0s low-resource sampling, system defaults.", "Low Resource (2.0s)", "Default fallback", true, false, "System unchanged", "None", "None"),
            new("p1", "Balanced Gaming (Preview)", "1.0s sampling, thermal alert notifications, auto session recording.", "Balanced (1.0s)", "Linked: 3 sample games", false, true, "Balanced (Explicit approval)", "None", "None"),
            new("p2", "High Responsiveness (Preview)", "0.5s detailed telemetry, explicit power-plan option, companion launch.", "Detailed (0.5s)", "Linked: 2 sample games", false, false, "High Performance (Requires approval)", "OBS Studio (Sample)", "Allowlisted non-essential helper only"),
            new("p3", "Quiet / Power Saving (Preview)", "2.0s sampling, quiet notification posture, minimal overhead.", "Low Resource (2.0s)", "Linked: 1 sample game", false, false, "Power Saver (Requires approval)", "None", "None"),
        ],
        RestorationHistory:
        [
            new("Windows Power Plan", "High Performance", "Restored: Balanced", "Completed (Preview)", "1h 42m ago", DiagnosticSeverity.Healthy),
            new("Companion Application", "Launched OBS Studio", "Closed on game exit", "Completed (Preview)", "1h 42m ago", DiagnosticSeverity.Healthy),
            new("RGB Lighting Profile", "Gaming Sync", "Restored: Default Global", "Completed (Preview)", "1h 42m ago", DiagnosticSeverity.Healthy),
        ]);

    public PerformanceSnapshot GetPerformance() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • SAMPLE TELEMETRY", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Performance & Sessions layout from Board 06. Real telemetry recording connects in Phase 09.", IsDesignPreview: true),
        ActiveTimeWindow: "1m",
        LiveMetrics:
        [
            new("perf-cpu", "CPU", "Sample CPU", "\uE950", "23", "%", "48°C • 3.60 GHz", "Sample preview", "PREVIEW", DataAvailabilityState.Normal, SampleCpuCurve),
            new("perf-gpu", "GPU", "Sample GPU", "\uE7F4", "42", "%", "57°C • 2.45 GHz", "Sample preview", "PREVIEW", DataAvailabilityState.Normal, SampleGpuCurve),
            new("perf-ram", "Memory", "32 GB DDR5", "\uE964", "12.4", "GB", "39% used", "Sample preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("perf-vram", "VRAM", "12 GB", "\uE7F4", "6.2", "GB", "52% used", "Sample preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("perf-fans", "Fan Speeds", "Cooling", "\uE9CA", "1240", "RPM", "GPU: 1100 RPM", "Sample preview", "PREVIEW", DataAvailabilityState.Normal, []),
            new("perf-net", "Network", "Wi-Fi 6E", "\uE701", "42.1", "Mbps", "Ping: 12 ms", "Sample preview", "PREVIEW", DataAvailabilityState.Normal, []),
        ],
        UtilizationChart: new("CPU & GPU Utilization (Last 60s — Preview)", "CPU: 23%", "GPU: 42%", "%", SampleCpuCurve, SampleGpuCurve, ""),
        ThermalChart: new("System Temperatures (Last 60s — Preview)", "CPU: 48°C", "GPU: 57°C", "°C", SampleCpuTempCurve, SampleGpuTempCurve, ""),
        PresentMonConnected: true,
        FpsDisplay: "84 FPS",
        OnePercentLowDisplay: "64 FPS",
        FrameTimeDisplay: "11.9 ms",
        PresentMonStatusMessage: "Design Preview: Sample PresentMon active state (Board 06). Production builds show unavailable until PresentMon is connected.",
        Sessions:
        [
            new("s1", "Sample Action RPG", "Today, 2:14 PM", "01h 42m", "Ultra Performance", "82 FPS", "64 FPS", "12.2 ms", "24%", "44%", "62°C", "12.6 GB", "None",
                [
                    new("Session started", "Profile 'Ultra Performance' activated (Sample).", "14:14", DiagnosticSeverity.Information),
                    new("Temporary CPU peak", "CPU temp reached 68°C (Within normal limits).", "14:42", DiagnosticSeverity.Warning),
                    new("Session ended", "Tracked settings restored cleanly (Sample).", "15:56", DiagnosticSeverity.Healthy),
                ]),
            new("s2", "Sample Action RPG", "Dec 14, 8:10 PM", "02h 15m", "Global Default", "74 FPS", "52 FPS", "13.5 ms", "28%", "46%", "72°C", "12.8 GB", "1 Notice",
                [
                    new("Session started", "Global Default profile active (Sample).", "20:10", DiagnosticSeverity.Information),
                    new("Session ended", "Recorded summary persisted locally.", "22:25", DiagnosticSeverity.Healthy),
                ]),
            new("s3", "Sample Motorsport Sim", "2 days ago", "01h 10m", "Balanced Gaming", "94 FPS", "72 FPS", "10.6 ms", "22%", "48%", "60°C", "11.4 GB", "None", []),
        ],
        DatabaseSizeDisplay: "12.4 MB",
        DatabaseCapDisplay: "500 MB allocated limit (Preview)",
        RecordedSessionCount: 24,
        RetentionPolicyLabel: "30 Days (Sample)");

    public DiagnosticsSnapshot GetDiagnostics() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • SAMPLE REPORT", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Diagnostics layout from Board 07. Deterministic local scan rules connect in Phase 10.", IsDesignPreview: true),
        OverallHealthSummary: "Sample Health: Operating Normally (Design Preview)",
        LastScanLabel: "Last scan: Today, 11:34 AM (Sample)",
        HealthCards:
        [
            new(HardwareCategory.Processor, "Hardware Telemetry", "Healthy (Preview)", "CPU 48°C • GPU 57°C • Storage 98%", "42 sample sensors", "PREVIEW", DataAvailabilityState.Normal, "\uE950"),
            new(HardwareCategory.Motherboard, "Windows Environment", "Normal (Preview)", "0 kernel crashes • 2 non-critical logs", "Event log preview", "PREVIEW", DataAvailabilityState.Normal, "\uE770"),
            new(HardwareCategory.Graphics, "Game Environment", "Healthy (Preview)", "5 sample games • 0 unfinished journals", "Recovery clean", "PREVIEW", DataAvailabilityState.Normal, "\uE7FC"),
            new(HardwareCategory.Cooling, "Monitoring Status", "Active (Preview)", "Bounded ring buffer verified", "Design preview", "PREVIEW", DataAvailabilityState.Normal, "\uE95E"),
        ],
        ConfirmedObservationsCount: 4,
        PotentialIssuesCount: 1,
        WarningsCount: 1,
        CriticalErrorsCount: 0,
        RecentReports:
        [
            new("DX-20261219-01", "Full Scan (Sample)", "Today, 11:34 AM", "Healthy", DiagnosticSeverity.Healthy),
            new("DX-20261218-02", "Quick Scan (Sample)", "Yesterday, 4:15 PM", "Healthy", DiagnosticSeverity.Healthy),
        ],
        ScanProgressPercent: 64,
        ScanStageLabel: "Sample Progress: Analyzing Windows Event Logs & Game Crashes (64%)",
        ScanMatrix:
        [
            new("Hardware Telemetry", "CPU, GPU, RAM, storage & fan sensors", "Completed", DataAvailabilityState.Normal),
            new("Cooling & Thermal", "Thermal delta & cooling provider status", "Completed", DataAvailabilityState.Normal),
            new("Windows Environment", "Event ID 10016, 4101 & system errors", "64% — Scanning", DataAvailabilityState.Loading),
            new("Game Processes", "Exit codes & crash records", "Pending", DataAvailabilityState.Empty),
            new("Integrations", "Provider heartbeat & API checks", "Pending", DataAvailabilityState.Empty),
        ],
        ScanLogLines:
        [
            "[Preview] Querying sensor telemetry...",
            "[Preview] CPU package: 48°C • GPU core: 57°C",
            "[Preview] Checking permitted Windows Event Log entries...",
        ],
        Findings:
        [
            new("F-001", "Temporary Thermal Peak (68°C — Sample)", "CPU (Sample)", "Confirmed Observation", DiagnosticSeverity.Information, "Today, 11:34 AM",
                "CPU package briefly reached 68°C during sample gameplay (Idle: 42°C; TJMax: 90°C; no thermal throttling flag).", "Rule THERM-001 v1.0", "High Confidence",
                "Operating well within safe limits. No action required."),
            new("F-002", "Display Driver Non-Critical Recovery (Event ID 4101 — Sample)", "GPU Driver (Sample)", "Potential Issue", DiagnosticSeverity.Warning, "Yesterday, 18:14",
                "Permitted Windows System log recorded a display driver timeout recovery (1.2s).", "Rule WIN-EVT-4101 v1.0", "Moderate Confidence",
                "Verify GPU driver version through the official vendor installer and inspect fullscreen Alt-Tab behaviour."),
        ]);

    public TroubleshootingSnapshot GetTroubleshooting() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 12 PLAYBOOKS", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Troubleshooting Centre & 5-Step Wizard preview from Board 07.", IsDesignPreview: true),
        Categories: ProductionUnavailableDataProvider.CreateTroubleshootingCategories(),
        WizardSteps: ProductionUnavailableDataProvider.CreateDefaultWizardSteps());

    public IntegrationsSnapshot GetIntegrations() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 3 OF 5 CONNECTED", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Integrations Catalogue from Board 04. Real optional adapters connect in Phase 11.", IsDesignPreview: true),
        Integrations:
        [
            new("librehardwaremonitor", "LibreHardwareMonitor", "Core Sensor Telemetry", "v0.9.3 (Sample)", ProviderConnectionState.Connected, "CONNECTED",
                "Read-only CPU, GPU, RAM, storage and motherboard sensors.", "In-process adapter", "MPL-2.0", ["42 sample sensors", "Read-only polling"]),
            new("openrgb", "OpenRGB", "RGB Lighting Integration", "v0.9.0 (Sample)", ProviderConnectionState.Connected, "CONNECTED",
                "Multi-vendor peripheral and component lighting sync.", "localhost:6742", "GPL-2.0 / SDK", ["6 sample RGB zones", "Per-game sync"]),
            new("fancontrol", "FanControl", "Cooling Companion Hand-Off", "v1.82 (Sample)", ProviderConnectionState.Connected, "CONNECTED",
                "Companion cooling curve manager hand-off.", "Companion IPC / Launch", "External user install", ["Safe companion launch", "BIOS fallback"]),
            new("hwinfo", "HWiNFO", "Extended Diagnostics", "—", ProviderConnectionState.NotInstalled, "NOT INSTALLED",
                "Optional extended hardware telemetry provider.", "Shared memory", "Review required", ["Optional extended sensors"]),
            new("presentmon", "Intel PresentMon", "Performance Analyzer", "v1.9.0 (Sample)", ProviderConnectionState.Disconnected, "DISCONNECTED",
                "Frame-time, 1% low FPS and live gaming session capture.", "localhost:1342", "MIT / Intel", ["Live FPS & 1% low", "No injection"]),
        ]);

    public NotificationsSnapshot GetNotifications() => new(
        Header: new(DataAvailabilityState.Normal, "DESIGN PREVIEW • 3 UNREAD SAMPLE ALERTS", "DesignTimeDataProvider (DEBUG ONLY)", "Sample Notification Centre layout from Board 08.", IsDesignPreview: true),
        Items:
        [
            new("n1", "CPU Temperature Peak (Sample)", "Sample peak of 84°C recorded during demo session.", "12m ago", DiagnosticSeverity.Warning, true),
            new("n2", "Hardware Discovery Complete (Sample)", "42 sample sensors mapped in design preview.", "2h ago", DiagnosticSeverity.Healthy, true),
            new("n3", "Game Profile Activated (Sample)", "Balanced Gaming profile applied (preview fixture).", "1h 42m ago", DiagnosticSeverity.Information, true),
            new("n4", "Fan Curve Preset Notice (Sample)", "Cooling preset set to Balanced (preview fixture).", "Today, 10:14 AM", DiagnosticSeverity.Information, false),
        ]);

    public IReadOnlyList<SettingsCategoryDescriptor> GetSettingsCategories() => SettingsCatalog.AllCategories;
}
#endif
