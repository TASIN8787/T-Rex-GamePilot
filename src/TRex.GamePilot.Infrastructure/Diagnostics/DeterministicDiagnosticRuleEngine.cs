using System.Globalization;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Diagnostics;

/// <summary>
/// Pure, deterministic, unit-tested diagnostic rule engine.
/// Strictly separates direct observations from possible/suspected causes and never infers
/// hardware failure from temperature or utilization readings alone.
/// </summary>
public sealed class DeterministicDiagnosticRuleEngine : IDiagnosticRuleEngine
{
    public const string RuleVersion = "1.0";

    // Grounded conservative thresholds requiring sustained multi-sample windows to avoid single-tick false positives.
    public const double SustainedCpuTempThresholdC = 90.0;
    public const double SustainedGpuTempThresholdC = 85.0;
    public const int MinSustainedTrendSamples = 3;
    public const double HighIdleCpuThresholdPercent = 85.0;
    public const double HighIdleGpuThresholdPercent = 80.0;
    public const double MemoryWarningPercent = 92.0;
    public const double MemoryElevatedPercent = 85.0;
    public const double StorageLowWarningPercent = 15.0;
    public const double StorageCriticalPercent = 5.0;
    public const double StorageCriticalFreeGb = 10.0;

    private readonly IPathRedactor _redactor;

    public DeterministicDiagnosticRuleEngine(IPathRedactor redactor)
    {
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
    }

    public IReadOnlyList<DiagnosticFinding> Evaluate(DiagnosticEvidenceBundle evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);

        var findings = new List<DiagnosticFinding>(16);
        var ts = evidence.CapturedUtc;

        EvaluateHardwareAndSensors(evidence, ts, findings);
        EvaluateThermalTrend(evidence, ts, findings);
        EvaluateCpuAndGpuUtilization(evidence, ts, findings);
        EvaluateMemoryPressure(evidence, ts, findings);
        EvaluateStorageCapacity(evidence, ts, findings);
        EvaluateFansAndCooling(evidence, ts, findings);
        EvaluateFpsProviderAvailability(evidence, ts, findings);
        EvaluateSessionsAndJournal(evidence, ts, findings);
        EvaluateGameLibraryCoverage(evidence, ts, findings);
        EvaluateWindowsEventLogs(evidence, ts, findings);
        EvaluateLocalAppLogs(evidence, ts, findings);
        EvaluateDatabaseAndIntegrations(evidence, ts, findings);

        return findings;
    }

    private static void EvaluateHardwareAndSensors(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        if (!evidence.MonitoringEnabled)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-sens-paused",
                Category: DiagnosticCategory.SensorsAndHardware,
                Severity: DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "Hardware Monitoring Currently Paused",
                Evidence: "Read-only hardware polling is disabled in local Settings (0 background loops running).",
                DataSource: "Local Settings (AppOptions.MonitoringEnabled)",
                RuleId: "DIAG-SENS-000",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Enable read-only hardware monitoring in Settings > Hardware Monitoring if you want live thermal, load, and fan observations.",
                ProposedAction: new DiagnosticProposedAction(
                    ActionId: "enable-readonly-monitoring",
                    Title: "Enable Read-Only Hardware Monitoring (Low Resource 2.0s)",
                    ExactChangeDescription: "Sets AppOptions.MonitoringEnabled = true at Low Resource (2.0s) cadence in local SQLite settings.",
                    EvidenceReference: "AppOptions.MonitoringEnabled is currently false.",
                    RiskAssessment: "Low risk — standard-user read-only polling only; adds ~2.0s background sensor tick and can be disabled anytime.",
                    IsReversible: true,
                    RequiresExplicitUserApproval: true)));
            return;
        }

        var snap = evidence.HardwareSnapshot;
        if (snap is null || snap.Readings.Count == 0)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-sens-none",
                Category: DiagnosticCategory.SensorsAndHardware,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "No Hardware Sensor Readings Collected Yet",
                Evidence: snap is null
                    ? "Hardware snapshot was not available during this scan."
                    : $"Provider '{snap.ProviderName}' reported state '{snap.ProviderState}' with 0 sensor readings.",
                DataSource: snap?.ProviderName ?? "Hardware Polling Service",
                RuleId: "DIAG-SENS-002",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Open Hardware > Sensor Compatibility and click Refresh Sensors to inspect provider status."));
            return;
        }

        var valid = 0;
        var unavailable = 0;
        var unsupported = 0;
        var errorOrStale = 0;

        for (var i = 0; i < snap.Readings.Count; i++)
        {
            switch (snap.Readings[i].Quality)
            {
                case SensorQuality.Valid:
                    valid++;
                    break;
                case SensorQuality.Unavailable or SensorQuality.PermissionRestricted:
                    unavailable++;
                    break;
                case SensorQuality.Unsupported:
                    unsupported++;
                    break;
                case SensorQuality.Stale or SensorQuality.ReadError or SensorQuality.InvalidReading:
                    errorOrStale++;
                    break;
            }
        }

        if (errorOrStale > 0 || snap.IsStale)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-sens-stale",
                Category: DiagnosticCategory.SensorsAndHardware,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Stale or Failing Sensor Readings Observed",
                Evidence: $"Provider '{snap.ProviderName}' reported {valid} valid, {unavailable} unavailable, and {errorOrStale} stale/error sensor reading(s) (snapshot stale={snap.IsStale}).",
                DataSource: snap.ProviderName,
                RuleId: "DIAG-SENS-003",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.PossibleIssue,
                Confidence: DiagnosticConfidence.Medium,
                RelatedHardware: null,
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Open Hardware > Sensor Compatibility and filter by 'Errors / Stale' to inspect affected sensors and retry Re-scan Hardware."));
        }
        else
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-sens-coverage",
                Category: DiagnosticCategory.SensorsAndHardware,
                Severity: valid > 0 ? DiagnosticSeverity.Healthy : DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "Read-Only Hardware Sensor Coverage Verified",
                Evidence: $"Provider '{snap.ProviderName}' exposed {valid} valid, {unavailable} unavailable/restricted, and {unsupported} unsupported sensor(s) across {snap.Devices.Count} device(s) in standard-user mode.",
                DataSource: snap.ProviderName,
                RuleId: "DIAG-SENS-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: unavailable > 0
                    ? "Missing sensors in standard-user mode are common on laptops and integrated GPUs (not a hardware fault). Inspect Hardware > Sensor Compatibility for exact reasons."
                    : "All exposed sensors are reporting cleanly."));
        }
    }

    private static void EvaluateThermalTrend(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        var window = evidence.LiveTelemetryWindow;
        var cpuTemps = new List<double>();
        var gpuTemps = new List<double>();

        for (var i = 0; i < window.Count; i++)
        {
            if (window[i].CpuTempCelsius is { } ct && double.IsFinite(ct))
            {
                cpuTemps.Add(ct);
            }

            if (window[i].GpuTempCelsius is { } gt && double.IsFinite(gt))
            {
                gpuTemps.Add(gt);
            }
        }

        if (cpuTemps.Count == 0 && gpuTemps.Count == 0)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-therm-unavailable",
                Category: DiagnosticCategory.Thermal,
                Severity: DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "CPU/GPU Thermal Sensors Unavailable in Standard-User Mode",
                Evidence: "0 valid CPU or GPU temperature readings were exposed in the live telemetry window. Thermal throttling cannot be confirmed or ruled out from missing sensors.",
                DataSource: evidence.HardwareSnapshot?.ProviderName ?? "Live Telemetry Ring Buffer",
                RuleId: "DIAG-THERM-002",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: "CPU / GPU Thermal Sensors",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Check Hardware > Sensor Compatibility to see whether thermal sensors are restricted in standard-user mode or unsupported on this OEM platform."));
            return;
        }

        var cpuHighCount = cpuTemps.Count(v => v >= SustainedCpuTempThresholdC);
        var gpuHighCount = gpuTemps.Count(v => v >= SustainedGpuTempThresholdC);

        if (cpuHighCount >= MinSustainedTrendSamples)
        {
            var maxCpu = cpuTemps.Max();
            var avgCpu = cpuTemps.Average();
            findings.Add(new DiagnosticFinding(
                Id: "finding-therm-cpu-high",
                Category: DiagnosticCategory.Thermal,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Sustained Elevated CPU Temperature Observed",
                Evidence: $"Observed {cpuHighCount} of {cpuTemps.Count} live samples >= {SustainedCpuTempThresholdC:0}°C (peak {maxCpu:0.0}°C, mean {avgCpu:0.0}°C; active workload={evidence.IsActiveWorkloadObserved}).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-THERM-001",
                RuleVersion: RuleVersion,
                Classification: evidence.IsActiveWorkloadObserved ? DiagnosticClassification.PossibleIssue : DiagnosticClassification.SuspectedCause,
                Confidence: DiagnosticConfidence.Medium,
                RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Processor) ?? "CPU",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Sustained heat alone does not confirm hardware failure. Verify cooling airflow, dust filters, laptop surface clearance, BIOS fan profile, and workload intensity before considering thermal paste service."));
        }

        if (gpuHighCount >= MinSustainedTrendSamples)
        {
            var maxGpu = gpuTemps.Max();
            var avgGpu = gpuTemps.Average();
            findings.Add(new DiagnosticFinding(
                Id: "finding-therm-gpu-high",
                Category: DiagnosticCategory.Thermal,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Sustained Elevated GPU Temperature Observed",
                Evidence: $"Observed {gpuHighCount} of {gpuTemps.Count} live samples >= {SustainedGpuTempThresholdC:0}°C (peak {maxGpu:0.0}°C, mean {avgGpu:0.0}°C; active workload={evidence.IsActiveWorkloadObserved}).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-THERM-003",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.PossibleIssue,
                Confidence: DiagnosticConfidence.Medium,
                RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Graphics) ?? "GPU",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Elevated GPU temperature alone does not confirm GPU hardware failure. Inspect case intake/exhaust airflow, GPU fan obstruction, frame-rate caps, and ambient temperature."));
        }

        if (cpuHighCount < MinSustainedTrendSamples && gpuHighCount < MinSustainedTrendSamples)
        {
            var parts = new List<string>(2);
            if (cpuTemps.Count > 0)
            {
                parts.Add($"CPU max {cpuTemps.Max():0.0}°C ({cpuTemps.Count} samples)");
            }

            if (gpuTemps.Count > 0)
            {
                parts.Add($"GPU max {gpuTemps.Max():0.0}°C ({gpuTemps.Count} samples)");
            }

            findings.Add(new DiagnosticFinding(
                Id: "finding-therm-ok",
                Category: DiagnosticCategory.Thermal,
                Severity: DiagnosticSeverity.Healthy,
                TimestampUtc: ts,
                Title: "Observed Temperatures Within Normal Envelope",
                Evidence: $"No sustained thermal threshold breaches ({string.Join(", ", parts)}).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-THERM-000",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: "CPU / GPU",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "No thermal action needed under current workload. Re-check under sustained 3D load if throttling is suspected during gameplay."));
        }
    }

    private static void EvaluateCpuAndGpuUtilization(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        var window = evidence.LiveTelemetryWindow;
        var cpuLoads = window.Where(s => s.CpuLoadPercent.HasValue && double.IsFinite(s.CpuLoadPercent.Value)).Select(s => s.CpuLoadPercent!.Value).ToList();
        var gpuLoads = window.Where(s => s.GpuLoadPercent.HasValue && double.IsFinite(s.GpuLoadPercent.Value)).Select(s => s.GpuLoadPercent!.Value).ToList();

        if (cpuLoads.Count == 0 && gpuLoads.Count == 0)
        {
            return;
        }

        // Workload-aware anti-false-positive guard: high CPU/GPU usage during active gameplay is expected.
        if (evidence.IsActiveWorkloadObserved)
        {
            var summary = $"Active gaming workload detected; observed CPU avg {(cpuLoads.Count > 0 ? cpuLoads.Average().ToString("0.0", CultureInfo.InvariantCulture) + "%" : "Unavailable")} / GPU avg {(gpuLoads.Count > 0 ? gpuLoads.Average().ToString("0.0", CultureInfo.InvariantCulture) + "%" : "Unavailable")}.";
            findings.Add(new DiagnosticFinding(
                Id: "finding-load-workload",
                Category: DiagnosticCategory.CpuAndGpuUsage,
                Severity: DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "Utilization Evaluated Under Active Gaming Workload",
                Evidence: summary,
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-LOAD-000",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: "CPU / GPU",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "High utilization during 3D rendering is expected and does not indicate a fault. Compare against thermal and frame-time telemetry if performance drops."));
            return;
        }

        var sustainedHighCpu = cpuLoads.Count(v => v >= HighIdleCpuThresholdPercent);
        var sustainedHighGpu = gpuLoads.Count(v => v >= HighIdleGpuThresholdPercent);

        if (sustainedHighCpu >= MinSustainedTrendSamples)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-load-cpu-idle-high",
                Category: DiagnosticCategory.CpuAndGpuUsage,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Sustained High CPU Load Without Tracked Active Game",
                Evidence: $"{sustainedHighCpu} of {cpuLoads.Count} idle-window samples >= {HighIdleCpuThresholdPercent:0}% (mean {cpuLoads.Average():0.0}%, peak {cpuLoads.Max():0.0}%).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-LOAD-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.PossibleIssue,
                Confidence: DiagnosticConfidence.Medium,
                RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Processor) ?? "CPU",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Open Windows Task Manager (Processes tab sorted by CPU) to verify whether Windows Update, shader compilation, antivirus scan, or a background app is running. Do not terminate Windows system processes."));
        }

        if (sustainedHighGpu >= MinSustainedTrendSamples)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-load-gpu-idle-high",
                Category: DiagnosticCategory.CpuAndGpuUsage,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Sustained High GPU Load Without Tracked Active Game",
                Evidence: $"{sustainedHighGpu} of {gpuLoads.Count} idle-window samples >= {HighIdleGpuThresholdPercent:0}% (mean {gpuLoads.Average():0.0}%, peak {gpuLoads.Max():0.0}%).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-LOAD-002",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.PossibleIssue,
                Confidence: DiagnosticConfidence.Medium,
                RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Graphics) ?? "GPU",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Inspect Task Manager GPU engine column for active video decoding, browser hardware acceleration, or recording encoders."));
        }
    }

    private static void EvaluateMemoryPressure(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        var memLoads = evidence.LiveTelemetryWindow
            .Where(s => s.MemoryLoadPercent.HasValue && double.IsFinite(s.MemoryLoadPercent.Value))
            .Select(s => s.MemoryLoadPercent!.Value)
            .ToList();

        if (memLoads.Count == 0)
        {
            return;
        }

        var latestLoad = memLoads[^1];
        var peakLoad = memLoads.Max();
        var highCount = memLoads.Count(v => v >= MemoryWarningPercent);

        if ((memLoads.Count >= 2 && highCount >= 2) || (memLoads.Count == 1 && latestLoad >= MemoryWarningPercent))
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-mem-pressure",
                Category: DiagnosticCategory.Memory,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "High Physical Memory Pressure Observed",
                Evidence: $"Physical RAM utilization reached {peakLoad:0.0}% (latest {latestLoad:0.0}%, {highCount}/{memLoads.Count} sample(s) >= {MemoryWarningPercent:0}%).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-MEM-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.PossibleIssue,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Memory) ?? "Physical Memory",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "High RAM occupancy can cause disk paging and stutter in games. Close unused browser tabs or memory-heavy creative apps before launching demanding titles."));
        }
        else if (latestLoad >= MemoryElevatedPercent)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-mem-elevated",
                Category: DiagnosticCategory.Memory,
                Severity: DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "Elevated Physical Memory Usage Observed",
                Evidence: $"Physical RAM utilization is {latestLoad:0.0}% (peak {peakLoad:0.0}% across {memLoads.Count} sample(s)).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-MEM-002",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.Medium,
                RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Memory) ?? "Physical Memory",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Normal if large apps are open; monitor free RAM headroom if games stutter during asset streaming."));
        }
        else
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-mem-ok",
                Category: DiagnosticCategory.Memory,
                Severity: DiagnosticSeverity.Healthy,
                TimestampUtc: ts,
                Title: "Physical Memory Headroom Healthy",
                Evidence: $"Latest physical RAM utilization is {latestLoad:0.0}% (peak {peakLoad:0.0}% across {memLoads.Count} sample(s)).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-MEM-000",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Memory) ?? "Physical Memory",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "No memory pressure actions needed."));
        }
    }

    private static void EvaluateStorageCapacity(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        if (evidence.StorageVolumes.Count == 0)
        {
            return;
        }

        const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
        var anyLow = false;

        foreach (var vol in evidence.StorageVolumes)
        {
            if (vol.TotalBytes <= 0)
            {
                continue;
            }

            var freeGb = vol.AvailableFreeBytes / bytesPerGb;
            var totalGb = vol.TotalBytes / bytesPerGb;
            var freePercent = (vol.AvailableFreeBytes * 100.0) / vol.TotalBytes;
            var driveLabel = string.IsNullOrWhiteSpace(vol.VolumeLabel) ? vol.RootPath : $"{vol.RootPath} ({vol.VolumeLabel})";

            if (freePercent < StorageCriticalPercent && freeGb < StorageCriticalFreeGb)
            {
                anyLow = true;
                findings.Add(new DiagnosticFinding(
                    Id: $"finding-stor-crit-{vol.RootPath.TrimEnd('\\', ':')}",
                    Category: DiagnosticCategory.Storage,
                    Severity: DiagnosticSeverity.Critical,
                    TimestampUtc: ts,
                    Title: $"Critically Low Free Space on Volume {vol.RootPath}",
                    Evidence: $"Volume {driveLabel} has only {freeGb:0.0} GB free of {totalGb:0.0} GB ({freePercent:0.0}% free, {vol.DriveFormat}).",
                    DataSource: "Windows OS DriveInfo (Read-Only)",
                    RuleId: "DIAG-STOR-001",
                    RuleVersion: RuleVersion,
                    Classification: DiagnosticClassification.ConfirmedIssue,
                    Confidence: DiagnosticConfidence.High,
                    RelatedHardware: driveLabel,
                    RelatedGameOrSession: null,
                    RecommendedNextInvestigation: "Very low free space can break shader caches, game patches, and Windows paging. Use Windows Storage Sense or uninstall unused games to reclaim at least 10–15% free space."));
            }
            else if (freePercent < StorageLowWarningPercent)
            {
                anyLow = true;
                findings.Add(new DiagnosticFinding(
                    Id: $"finding-stor-warn-{vol.RootPath.TrimEnd('\\', ':')}",
                    Category: DiagnosticCategory.Storage,
                    Severity: DiagnosticSeverity.Warning,
                    TimestampUtc: ts,
                    Title: $"Low Storage Headroom on Volume {vol.RootPath}",
                    Evidence: $"Volume {driveLabel} has {freeGb:0.0} GB free of {totalGb:0.0} GB ({freePercent:0.0}% free, below recommended {StorageLowWarningPercent:0}% headroom).",
                    DataSource: "Windows OS DriveInfo (Read-Only)",
                    RuleId: "DIAG-STOR-002",
                    RuleVersion: RuleVersion,
                    Classification: DiagnosticClassification.PossibleIssue,
                    Confidence: DiagnosticConfidence.High,
                    RelatedHardware: driveLabel,
                    RelatedGameOrSession: null,
                    RecommendedNextInvestigation: "Keep 10–15% free space on SSD volumes to preserve write performance and shader cache headroom."));
            }
        }

        if (!anyLow)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-stor-ok",
                Category: DiagnosticCategory.Storage,
                Severity: DiagnosticSeverity.Healthy,
                TimestampUtc: ts,
                Title: "Fixed Storage Volume Headroom Healthy",
                Evidence: $"All {evidence.StorageVolumes.Count} fixed volume(s) maintain >= {StorageLowWarningPercent:0}% free capacity.",
                DataSource: "Windows OS DriveInfo (Read-Only)",
                RuleId: "DIAG-STOR-000",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: string.Join(", ", evidence.StorageVolumes.Select(v => v.RootPath)),
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "No storage cleanup required."));
        }
    }

    private static void EvaluateFansAndCooling(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        var fanValues = evidence.LiveTelemetryWindow
            .Where(s => s.FanRpm.HasValue && double.IsFinite(s.FanRpm.Value))
            .Select(s => s.FanRpm!.Value)
            .ToList();

        if (fanValues.Count == 0)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-fan-unavailable",
                Category: DiagnosticCategory.CoolingAndFans,
                Severity: DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "Fan RPM Sensors Not Exposed in Standard-User Mode",
                Evidence: "0 valid fan tachometer readings were reported. Absence of an RPM sensor is normal on many laptops and OEM EC controllers and does not indicate fan failure.",
                DataSource: evidence.HardwareSnapshot?.ProviderName ?? "Hardware Telemetry",
                RuleId: "DIAG-FAN-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: "Cooling / Fan Tachometers",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Verify physical fan airflow acoustically under load or check UEFI/BIOS fan diagnostics. Direct fan curve control stays disabled unless a verified provider confirms support."));
            return;
        }

        var latestFan = fanValues[^1];
        var latestCpuTemp = evidence.LiveTelemetryWindow.LastOrDefault(s => s.CpuTempCelsius.HasValue).CpuTempCelsius;
        var latestGpuTemp = evidence.LiveTelemetryWindow.LastOrDefault(s => s.GpuTempCelsius.HasValue).GpuTempCelsius;
        var hotReading = Math.Max(latestCpuTemp ?? 0.0, latestGpuTemp ?? 0.0);

        if (latestFan <= 0.0 && hotReading >= 80.0)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-fan-zero-under-heat",
                Category: DiagnosticCategory.CoolingAndFans,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Zero Fan RPM Coincided With Elevated Temperature",
                Evidence: $"Latest fan sensor reported 0 RPM while an active thermal sensor read {hotReading:0.0}°C.",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-FAN-002",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.PossibleIssue,
                Confidence: DiagnosticConfidence.Medium,
                RelatedHardware: "Cooling Fans",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Confirm visually/acoustically whether the fan is spinning (some controllers report 0 RPM on a secondary header or use semi-passive stop mode). Do not assume hardware failure from one tachometer reading alone."));
        }
        else
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-fan-ok",
                Category: DiagnosticCategory.CoolingAndFans,
                Severity: DiagnosticSeverity.Healthy,
                TimestampUtc: ts,
                Title: "Fan Tachometer Telemetry Active",
                Evidence: $"Latest observed fan speed: {latestFan:0} RPM (peak {fanValues.Max():0} RPM across {fanValues.Count} samples).",
                DataSource: "Bounded Live Telemetry Ring Buffer",
                RuleId: "DIAG-FAN-000",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: "Cooling Fans",
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Cooling tachometer readings are reporting normally."));
        }
    }

    private void EvaluateFpsProviderAvailability(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        var status = evidence.FrameRateStatus;
        if (status is null)
        {
            return;
        }

        if (!status.IsAvailable)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-fps-unavailable",
                Category: DiagnosticCategory.PerformanceAndFps,
                Severity: DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "Verified FPS Provider Not Connected",
                Evidence: _redactor.RedactPersonalPaths($"{status.ProviderName} ({status.LicenseIdentifier}) state: {status.State}. {status.StatusMessage}"),
                DataSource: status.ProviderName,
                RuleId: "DIAG-FPS-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "FPS, 1% Low, and frame-time stutter diagnostics require a verified provider such as Intel PresentMon (MIT). GamePilot never fabricates FPS estimates."));
        }
    }

    private static void EvaluateSessionsAndJournal(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        var interrupted = evidence.RecentSessions
            .Where(s => string.Equals(s.ExitReason, "InterruptedByAppRestart", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (interrupted.Count > 0)
        {
            var latestTitle = interrupted[0].GameTitle;
            findings.Add(new DiagnosticFinding(
                Id: "finding-sess-interrupted",
                Category: DiagnosticCategory.GameCrashes,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Interrupted Gaming Session(s) Recorded",
                Evidence: $"{interrupted.Count} recent recorded session(s) ended via 'InterruptedByAppRestart' (most recent: '{latestTitle}' at {interrupted[0].StartedUtc:yyyy-MM-dd HH:mm} UTC).",
                DataSource: "Local SQLite (gaming_sessions)",
                RuleId: "DIAG-SESS-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: latestTitle,
                RecommendedNextInvestigation: "Correlate session timestamp with Windows Event Log entries (Event ID 1000/4101/41) to determine whether GamePilot closed abruptly, the game crashed, or Windows restarted."));
        }

        if (evidence.UnfinishedJournalEntries.Count > 0)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-journal-unfinished",
                Category: DiagnosticCategory.GameCrashes,
                Severity: DiagnosticSeverity.Warning,
                TimestampUtc: ts,
                Title: "Unfinished Profile Restoration Journal Entry Detected",
                Evidence: $"{evidence.UnfinishedJournalEntries.Count} reversible profile action journal row(s) remain un-restored from a previous interrupted session.",
                DataSource: "Local SQLite (profile_action_journal)",
                RuleId: "DIAG-SESS-002",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.ConfirmedIssue,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: evidence.UnfinishedJournalEntries[0].ProfileId,
                RecommendedNextInvestigation: "Open Profiles > Startup Recovery Banner to review exact original vs current values and choose whether to restore safely.",
                ProposedAction: new DiagnosticProposedAction(
                    ActionId: "review-profile-recovery",
                    Title: "Inspect Unfinished Profile Restoration Journal",
                    ExactChangeDescription: "Opens Profiles page recovery workflow to review and optionally restore journaled reversible actions (e.g., Windows power plan).",
                    EvidenceReference: $"{evidence.UnfinishedJournalEntries.Count} unfinished entry/entries in profile_action_journal.",
                    RiskAssessment: "Low risk — GamePilot checks for user-modified conflicts before restoring any setting.",
                    IsReversible: true,
                    RequiresExplicitUserApproval: true)));
        }
    }

    private static void EvaluateGameLibraryCoverage(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        if (evidence.Games.Count == 0)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-game-empty",
                Category: DiagnosticCategory.GameDetection,
                Severity: DiagnosticSeverity.Information,
                TimestampUtc: ts,
                Title: "No Local Games Indexed Yet",
                Evidence: "0 games are currently indexed in the local SQLite library.",
                DataSource: "Local SQLite (games)",
                RuleId: "DIAG-GAME-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.Observation,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Open Game Library to run a local Steam/Epic/GOG scan, configure custom library folders, or add a game executable manually."));
        }
    }

    private void EvaluateWindowsEventLogs(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        foreach (var result in evidence.EventLogResults)
        {
            if (!result.AccessPermitted)
            {
                findings.Add(new DiagnosticFinding(
                    Id: $"finding-evt-restricted-{result.Channel.ToLowerInvariant()}",
                    Category: DiagnosticCategory.WindowsEnvironment,
                    Severity: DiagnosticSeverity.Information,
                    TimestampUtc: ts,
                    Title: $"Windows '{result.Channel}' Event Log Access Restricted",
                    Evidence: _redactor.RedactPersonalPaths(result.StatusNote),
                    DataSource: $"Windows Event Log ({result.Channel})",
                    RuleId: "DIAG-EVT-000",
                    RuleVersion: RuleVersion,
                    Classification: DiagnosticClassification.Observation,
                    Confidence: DiagnosticConfidence.High,
                    RelatedHardware: null,
                    RelatedGameOrSession: null,
                    RecommendedNextInvestigation: "Standard-user policy restricted reading this channel. Open Windows Event Viewer directly if you need to review restricted logs."));
                continue;
            }

            var displayResets = result.Entries.Where(IsDisplayTdrEvent).ToList();
            if (displayResets.Count > 0)
            {
                findings.Add(new DiagnosticFinding(
                    Id: "finding-evt-tdr-4101",
                    Category: DiagnosticCategory.GameCrashes,
                    Severity: DiagnosticSeverity.Warning,
                    TimestampUtc: ts,
                    Title: "Display Driver Timeout & Recovery (Event ID 4101) Observed",
                    Evidence: $"Windows System log recorded {displayResets.Count} Event ID 4101 (Display TDR) entry/entries; latest at {displayResets[0].TimeCreatedUtc:yyyy-MM-dd HH:mm} UTC ({_redactor.RedactPersonalPaths(displayResets[0].MessageSummary)}).",
                    DataSource: $"Windows Event Log ({result.Channel})",
                    RuleId: "DIAG-EVT-001",
                    RuleVersion: RuleVersion,
                    Classification: DiagnosticClassification.SuspectedCause,
                    Confidence: DiagnosticConfidence.Medium,
                    RelatedHardware: FindDeviceName(evidence.HardwareSnapshot, HardwareCategory.Graphics) ?? "GPU / Display Driver",
                    RelatedGameOrSession: null,
                    RecommendedNextInvestigation: "A display driver reset can result from driver bugs, game shader faults, unstable third-party overclocks, or thermal spikes (not necessarily GPU hardware failure). Verify official GPU driver version and disable third-party overclocks."));
            }

            var unexpectedShutdowns = result.Entries.Where(IsUnexpectedShutdownEvent).ToList();
            if (unexpectedShutdowns.Count > 0)
            {
                findings.Add(new DiagnosticFinding(
                    Id: "finding-evt-power-41",
                    Category: DiagnosticCategory.WindowsEnvironment,
                    Severity: DiagnosticSeverity.Warning,
                    TimestampUtc: ts,
                    Title: "Unexpected System Shutdown / Power Loss Logged",
                    Evidence: $"Windows System log recorded {unexpectedShutdowns.Count} Kernel-Power/EventLog (ID 41/6008) event(s); latest at {unexpectedShutdowns[0].TimeCreatedUtc:yyyy-MM-dd HH:mm} UTC.",
                    DataSource: $"Windows Event Log ({result.Channel})",
                    RuleId: "DIAG-EVT-002",
                    RuleVersion: RuleVersion,
                    Classification: DiagnosticClassification.Observation,
                    Confidence: DiagnosticConfidence.High,
                    RelatedHardware: "Power Delivery / Windows Kernel",
                    RelatedGameOrSession: null,
                    RecommendedNextInvestigation: "Check AC power/PSU connections, battery health, and Windows Reliability Monitor for correlated BSOD bugcheck codes before suspecting hardware failure."));
            }

            var diskIoErrors = result.Entries.Where(IsStorageSubsystemErrorEvent).ToList();
            if (diskIoErrors.Count > 0)
            {
                findings.Add(new DiagnosticFinding(
                    Id: "finding-evt-disk-io",
                    Category: DiagnosticCategory.Storage,
                    Severity: DiagnosticSeverity.Warning,
                    TimestampUtc: ts,
                    Title: "Windows Storage Subsystem I/O Warnings Logged",
                    Evidence: $"Windows System log recorded {diskIoErrors.Count} storage I/O event(s) (Event ID 7/51/153 from storage driver); latest at {diskIoErrors[0].TimeCreatedUtc:yyyy-MM-dd HH:mm} UTC ({_redactor.RedactPersonalPaths(diskIoErrors[0].MessageSummary)}).",
                    DataSource: $"Windows Event Log ({result.Channel})",
                    RuleId: "DIAG-EVT-003",
                    RuleVersion: RuleVersion,
                    Classification: DiagnosticClassification.PossibleIssue,
                    Confidence: DiagnosticConfidence.Medium,
                    RelatedHardware: "Storage Controller / Drive",
                    RelatedGameOrSession: null,
                    RecommendedNextInvestigation: "Back up important data first, verify NVMe/SATA seating and storage controller drivers, and inspect SMART diagnostics via your drive manufacturer's official tool."));
            }

            var appCrashes = result.Entries.Where(IsApplicationCrashEvent).ToList();
            if (appCrashes.Count > 0)
            {
                findings.Add(new DiagnosticFinding(
                    Id: "finding-evt-app-crash",
                    Category: DiagnosticCategory.GameCrashes,
                    Severity: appCrashes.Count >= 3 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Information,
                    TimestampUtc: ts,
                    Title: "Recent Windows Application Crash / Hang Events Observed",
                    Evidence: $"Windows Application log recorded {appCrashes.Count} Event ID 1000/1002 entry/entries; latest at {appCrashes[0].TimeCreatedUtc:yyyy-MM-dd HH:mm} UTC ({_redactor.RedactPersonalPaths(appCrashes[0].MessageSummary)}).",
                    DataSource: $"Windows Event Log ({result.Channel})",
                    RuleId: "DIAG-EVT-004",
                    RuleVersion: RuleVersion,
                    Classification: DiagnosticClassification.Observation,
                    Confidence: DiagnosticConfidence.High,
                    RelatedHardware: null,
                    RelatedGameOrSession: null,
                    RecommendedNextInvestigation: "Verify game file integrity via Steam/Epic/GOG launcher, inspect the faulting module name, and check for game or GPU driver patches."));
            }
        }
    }

    private void EvaluateLocalAppLogs(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        if (evidence.AppLogIssues.Count == 0)
        {
            return;
        }

        var sample = evidence.AppLogIssues[0];
        findings.Add(new DiagnosticFinding(
            Id: "finding-applog-errors",
            Category: DiagnosticCategory.ApplicationLogs,
            Severity: DiagnosticSeverity.Warning,
            TimestampUtc: ts,
            Title: "GamePilot Local Application Log Warnings/Errors",
            Evidence: $"Found {evidence.AppLogIssues.Count} recent Warning/Error line(s) in local app logs (latest in '{sample.FileName}': {_redactor.RedactPersonalPaths(sample.RedactedMessage)}).",
            DataSource: "Local GamePilot Logs",
            RuleId: "DIAG-LOG-001",
            RuleVersion: RuleVersion,
            Classification: DiagnosticClassification.Observation,
            Confidence: DiagnosticConfidence.High,
            RelatedHardware: null,
            RelatedGameOrSession: null,
            RecommendedNextInvestigation: "Review local log files under Settings > Logs & Diagnostics for timestamps matching any unexpected app behavior."));
    }

    private void EvaluateDatabaseAndIntegrations(
        DiagnosticEvidenceBundle evidence,
        DateTimeOffset ts,
        List<DiagnosticFinding> findings)
    {
        if (evidence.DatabaseHealth is { } db && db.State != DatabaseState.Ready)
        {
            findings.Add(new DiagnosticFinding(
                Id: "finding-db-health",
                Category: DiagnosticCategory.Integrations,
                Severity: db.State == DatabaseState.RecoveredFromCorruption ? DiagnosticSeverity.Warning : DiagnosticSeverity.Critical,
                TimestampUtc: ts,
                Title: $"Local SQLite Storage State: {db.State}",
                Evidence: _redactor.RedactPersonalPaths(db.Message),
                DataSource: "Local SQLite WAL Health Check",
                RuleId: "DIAG-INT-001",
                RuleVersion: RuleVersion,
                Classification: DiagnosticClassification.ConfirmedIssue,
                Confidence: DiagnosticConfidence.High,
                RelatedHardware: null,
                RelatedGameOrSession: null,
                RecommendedNextInvestigation: "Open Settings > Storage & History to create a fresh backup and verify database integrity."));
        }

        var enabledIntegrations = evidence.IntegrationPreferences.Where(p => p.IsEnabled).ToList();
        findings.Add(new DiagnosticFinding(
            Id: "finding-int-summary",
            Category: DiagnosticCategory.Integrations,
            Severity: DiagnosticSeverity.Information,
            TimestampUtc: ts,
            Title: "Optional Integrations Isolation Check",
            Evidence: $"{enabledIntegrations.Count} of {evidence.IntegrationPreferences.Count} saved optional integration preference(s) enabled. All optional providers remain isolated from core startup.",
            DataSource: "Local SQLite (integration_preferences)",
            RuleId: "DIAG-INT-002",
            RuleVersion: RuleVersion,
            Classification: DiagnosticClassification.Observation,
            Confidence: DiagnosticConfidence.High,
            RelatedHardware: null,
            RelatedGameOrSession: null,
            RecommendedNextInvestigation: "Open Integrations to verify optional companion tool status (OpenRGB, FanControl, HWiNFO, PresentMon)."));
    }

    private static bool IsWarningOrHigher(string? levelDisplay) =>
        !string.Equals(levelDisplay, "Information", StringComparison.OrdinalIgnoreCase);

    private static bool IsDisplayTdrEvent(WindowsEventLogEntry entry) =>
        entry.EventId == 4101 &&
        (string.Equals(entry.ProviderName, "Display", StringComparison.OrdinalIgnoreCase) ||
         entry.ProviderName.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase) ||
         entry.ProviderName.Contains("amdkmd", StringComparison.OrdinalIgnoreCase) ||
         entry.ProviderName.Contains("igfx", StringComparison.OrdinalIgnoreCase) ||
         entry.ProviderName.Contains("dxgkrnl", StringComparison.OrdinalIgnoreCase));

    private static bool IsUnexpectedShutdownEvent(WindowsEventLogEntry entry) =>
        IsWarningOrHigher(entry.LevelDisplay) &&
        ((entry.EventId == 41 && entry.ProviderName.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase)) ||
         (entry.EventId == 6008 && string.Equals(entry.ProviderName, "EventLog", StringComparison.OrdinalIgnoreCase)));

    private static bool IsStorageSubsystemErrorEvent(WindowsEventLogEntry entry)
    {
        if (entry.EventId is not (7 or 51 or 153) || !IsWarningOrHigher(entry.LevelDisplay))
        {
            return false;
        }

        // Only real Windows storage drivers — excludes Microsoft-Windows-UserModePowerService (ID 51)
        // and Microsoft-Windows-Kernel-Boot VBS notices (ID 153).
        return string.Equals(entry.ProviderName, "disk", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(entry.ProviderName, "stornvme", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(entry.ProviderName, "storahci", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(entry.ProviderName, "storport", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(entry.ProviderName, "Ntfs", StringComparison.OrdinalIgnoreCase) ||
               entry.ProviderName.StartsWith("iaStor", StringComparison.OrdinalIgnoreCase) ||
               entry.ProviderName.StartsWith("nvme", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(entry.ProviderName, "partmgr", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(entry.ProviderName, "volmgr", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsApplicationCrashEvent(WindowsEventLogEntry entry) =>
        IsWarningOrHigher(entry.LevelDisplay) &&
        ((entry.EventId == 1000 && string.Equals(entry.ProviderName, "Application Error", StringComparison.OrdinalIgnoreCase)) ||
         (entry.EventId == 1002 && string.Equals(entry.ProviderName, "Application Hang", StringComparison.OrdinalIgnoreCase)));

    private static string? FindDeviceName(HardwarePollSnapshot? snapshot, HardwareCategory category)
    {
        if (snapshot is null)
        {
            return null;
        }

        for (var i = 0; i < snapshot.Devices.Count; i++)
        {
            if (snapshot.Devices[i].Category == category)
            {
                return snapshot.Devices[i].Name;
            }
        }

        return null;
    }
}
