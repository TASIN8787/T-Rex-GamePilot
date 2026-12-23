using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Hardware;
using TRex.GamePilot.Infrastructure.Diagnostics;
using TRex.GamePilot.Infrastructure.Games;
using TRex.GamePilot.Infrastructure.Integrations;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Storage;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class Phase13HardeningTests
{
    private sealed class MutableClock(DateTimeOffset startUtc) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = startUtc;
    }

    private sealed class TempAppPaths : IAppPaths, IDisposable
    {
        public TempAppPaths()
        {
            RootDirectory = Path.Combine(Path.GetTempPath(), $"trex-p13-{Guid.NewGuid():N}");
            DataDirectory = Path.Combine(RootDirectory, "data");
            LogsDirectory = Path.Combine(RootDirectory, "logs");
            ExportsDirectory = Path.Combine(RootDirectory, "exports");
            CacheDirectory = Path.Combine(RootDirectory, "cache");
            DatabaseFilePath = Path.Combine(DataDirectory, "gamepilot.db");
            EnsureDirectoriesExist();
        }

        public string RootDirectory { get; }
        public string DataDirectory { get; }
        public string LogsDirectory { get; }
        public string ExportsDirectory { get; }
        public string CacheDirectory { get; }
        public string DatabaseFilePath { get; }

        public void EnsureDirectoriesExist()
        {
            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogsDirectory);
            Directory.CreateDirectory(ExportsDirectory);
            Directory.CreateDirectory(CacheDirectory);
        }

        public OperationResult<string> ResolveSafeSubPath(string baseDirectory, string relativePath)
        {
            var full = Path.GetFullPath(Path.Combine(baseDirectory, relativePath));
            return full.StartsWith(Path.GetFullPath(baseDirectory), StringComparison.OrdinalIgnoreCase)
                ? OperationResult.Success(full)
                : OperationResult.Failure<string>("PATH_TRAVERSAL", "Path traversal blocked.");
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(RootDirectory))
                {
                    Directory.Delete(RootDirectory, recursive: true);
                }
            }
            catch
            {
                // Ignore transient cleanup lock.
            }
        }
    }

    private sealed class FaultInjectableHardwareProvider : IHardwareTelemetryProvider
    {
        public bool ThrowOnDiscover { get; set; }
        public bool ThrowOnRefresh { get; set; }
        public bool ReturnReadFailure { get; set; }
        public IReadOnlyList<HardwareDeviceInfo> Devices { get; set; } = [];
        public IReadOnlyList<HardwareSensorReading> Readings { get; set; } = [];

        public HardwareProviderCapabilities Capabilities => new(
            ProviderName: "FaultTestProvider",
            ProviderVersion: "1.0",
            SupportsReadOnlyMonitoring: true,
            SupportsDirectControl: false,
            RequiresElevationForFullCoverage: false,
            LicenseIdentifier: "MIT");

        public ProviderConnectionState State { get; private set; } = ProviderConnectionState.NotConfigured;

        public Task<OperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default)
        {
            State = ProviderConnectionState.Connected;
            return Task.FromResult(OperationResult.Success(true));
        }

        public Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> DiscoverDevicesAsync(CancellationToken cancellationToken = default)
        {
            if (ThrowOnDiscover)
            {
                throw new InvalidOperationException("Simulated discovery crash");
            }

            return Task.FromResult(OperationResult.Success(Devices));
        }

        public Task<OperationResult<IReadOnlyList<HardwareSensorReading>>> ReadSensorsAsync(CancellationToken cancellationToken = default)
        {
            if (ReturnReadFailure)
            {
                State = ProviderConnectionState.Error;
                return Task.FromResult(OperationResult.Failure<IReadOnlyList<HardwareSensorReading>>("READ_FAIL", "Primary provider crashed"));
            }

            State = ProviderConnectionState.Connected;
            return Task.FromResult(OperationResult.Success(Readings));
        }

        public Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshHardwareAsync(CancellationToken cancellationToken = default)
        {
            if (ThrowOnRefresh)
            {
                throw new InvalidOperationException("Simulated refresh crash");
            }

            return Task.FromResult(OperationResult.Success(Devices));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubStorageVolumes : IStorageVolumeProvider
    {
        public IReadOnlyList<StorageVolumeInfo> GetFixedVolumes() => [];
    }

    [Fact]
    public async Task SensorPollingService_SurvivesDiscoveryAndRefreshExceptionsAndRecovers()
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 24, 3, 0, 0, TimeSpan.Zero));
        var provider = new FaultInjectableHardwareProvider
        {
            ThrowOnDiscover = true,
            Devices = [new HardwareDeviceInfo("cpu0", null, "Test CPU", HardwareCategory.Processor, "FaultTestProvider", true, clock.UtcNow)],
            Readings = [new HardwareSensorReading("cpu-load", "cpu0", "Test CPU", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 25.0, "%", clock.UtcNow, "FaultTestProvider", SensorQuality.Valid)],
        };

        await using var polling = new SensorPollingService(provider, clock, NullLogger<SensorPollingService>.Instance);

        // Discovery crash must NOT throw out of PollOnceAsync — returns error snapshot cleanly.
        var failedSnap = await polling.PollOnceAsync();
        Assert.Equal("Simulated discovery crash", failedSnap.ErrorMessage);

        // Next tick recovers cleanly once provider stabilizes.
        provider.ThrowOnDiscover = false;
        clock.UtcNow = clock.UtcNow.AddSeconds(2);
        var okSnap = await polling.PollOnceAsync();
        Assert.False(okSnap.IsStale);
        Assert.Single(okSnap.Readings);

        // RefreshDevicesAsync crash must also be isolated.
        provider.ThrowOnRefresh = true;
        var refreshRes = await polling.RefreshDevicesAsync();
        Assert.True(refreshRes.IsFailure);
        Assert.Equal("PROVIDER_REFRESH_ERROR", refreshRes.Error?.Code);
    }

    [Fact]
    public async Task SensorPollingService_DetectsMidSessionGpuRemovalAndAllReadingsVanishing()
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 24, 3, 5, 0, TimeSpan.Zero));
        var provider = new FaultInjectableHardwareProvider
        {
            Devices =
            [
                new HardwareDeviceInfo("cpu0", null, "Intel i7", HardwareCategory.Processor, "FaultTestProvider", true, clock.UtcNow),
                new HardwareDeviceInfo("gpu0", null, "RTX 4070", HardwareCategory.Graphics, "FaultTestProvider", true, clock.UtcNow),
                new HardwareDeviceInfo("mb0", null, "Dell 054CCV", HardwareCategory.Motherboard, "FaultTestProvider", true, clock.UtcNow),
            ],
            Readings =
            [
                new HardwareSensorReading("cpu-load", "cpu0", "Intel i7", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 20.0, "%", clock.UtcNow, "FaultTestProvider", SensorQuality.Valid),
                new HardwareSensorReading("gpu-load", "gpu0", "RTX 4070", HardwareCategory.Graphics, "GPU Core", HardwareSensorType.Load, 65.0, "%", clock.UtcNow, "FaultTestProvider", SensorQuality.Valid),
            ],
        };

        await using var polling = new SensorPollingService(provider, clock, NullLogger<SensorPollingService>.Instance);

        var snap1 = await polling.PollOnceAsync();
        Assert.All(snap1.Devices, d => Assert.True(d.IsAvailable));

        // Tick 2: GPU removed/reset (GPU readings vanish), while sensor-less motherboard remains stable.
        clock.UtcNow = clock.UtcNow.AddSeconds(2);
        provider.Readings = [provider.Readings[0]];
        var snap2 = await polling.PollOnceAsync();
        Assert.True(snap2.Devices.Single(d => d.DeviceId == "cpu0").IsAvailable);
        Assert.False(snap2.Devices.Single(d => d.DeviceId == "gpu0").IsAvailable);
        Assert.True(snap2.Devices.Single(d => d.DeviceId == "mb0").IsAvailable);

        // Tick 3: All readings vanish (total driver crash) -> previously reporting CPU flips unavailable.
        clock.UtcNow = clock.UtcNow.AddSeconds(2);
        provider.Readings = [];
        var snap3 = await polling.PollOnceAsync();
        Assert.False(snap3.Devices.Single(d => d.DeviceId == "cpu0").IsAvailable);
    }

    [Fact]
    public void MultiGpuProjection_SelectsDiscreteGpuAndNeverMixesSensorsAcrossGpus()
    {
        var now = new DateTimeOffset(2026, 12, 24, 3, 10, 0, TimeSpan.Zero);
        var devices = new List<HardwareDeviceInfo>
        {
            new("gpu-igpu", null, "Intel(R) Iris(R) Xe Graphics", HardwareCategory.Graphics, "LHM", true, now),
            new("gpu-dgpu", null, "NVIDIA GeForce RTX 4070", HardwareCategory.Graphics, "LHM", true, now),
        };
        var readings = new List<HardwareSensorReading>
        {
            // iGPU sensors
            new("igpu-load", "gpu-igpu", "Intel(R) Iris(R) Xe Graphics", HardwareCategory.Graphics, "D3D 3D", HardwareSensorType.Load, 4.0, "%", now, "LHM", SensorQuality.Valid),
            new("igpu-temp", "gpu-igpu", "Intel(R) Iris(R) Xe Graphics", HardwareCategory.Graphics, "GPU Core", HardwareSensorType.Temperature, 41.0, "°C", now, "LHM", SensorQuality.Valid),
            // dGPU sensors
            new("dgpu-load", "gpu-dgpu", "NVIDIA GeForce RTX 4070", HardwareCategory.Graphics, "GPU Core", HardwareSensorType.Load, 88.0, "%", now, "LHM", SensorQuality.Valid),
            new("dgpu-temp", "gpu-dgpu", "NVIDIA GeForce RTX 4070", HardwareCategory.Graphics, "GPU Core", HardwareSensorType.Temperature, 71.0, "°C", now, "LHM", SensorQuality.Valid),
        };

        var snap = new HardwarePollSnapshot(now, "LHM", ProviderConnectionState.Connected, devices, readings);
        var projection = new HardwareProjectionService(new StubStorageVolumes());
        var overview = projection.ProjectOverview(snap, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), true);
        var hardware = projection.ProjectHardware(snap, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), true);

        var gpuTile = overview.KpiMetrics.Single(k => k.Id == "gpu");
        Assert.Equal("NVIDIA GeForce RTX 4070", gpuTile.Subtitle);
        Assert.Equal("88", gpuTile.PrimaryValue);
        Assert.Contains("71°C", gpuTile.FooterLine, StringComparison.Ordinal);
        Assert.DoesNotContain("41°C", gpuTile.FooterLine, StringComparison.Ordinal);
        Assert.Equal("NVIDIA GeForce RTX 4070", hardware.GpuName);
    }

    [Fact]
    public async Task CompositeProvider_PreservesHwInfoWhenPrimaryFailsAndDeduplicatesIdenticalSensors()
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 24, 3, 15, 0, TimeSpan.Zero));
        var primary = new FaultInjectableHardwareProvider
        {
            Readings =
            [
                new HardwareSensorReading("lhm-cpu-temp", "cpu0", "Intel i7", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Temperature, 62.0, "°C", clock.UtcNow, "LHM", SensorQuality.Valid),
            ],
        };

        var hwInfoSnap = new HwInfoSharedMemorySnapshot(
            IsMapped: true,
            Version: 1,
            Revision: 0,
            SensorCount: 1,
            ReadingCount: 2,
            Devices: [new HardwareDeviceInfo("hwinfo:0", null, "HWiNFO CPU", HardwareCategory.Processor, "HWiNFO64", true, clock.UtcNow)],
            Readings:
            [
                // Duplicate name of valid LHM sensor -> must be deduplicated
                new HardwareSensorReading("hwinfo:dup", "hwinfo:0", "HWiNFO CPU", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Temperature, 63.0, "°C", clock.UtcNow, "HWiNFO64", SensorQuality.Valid),
                // Distinct fan sensor -> must be included
                new HardwareSensorReading("hwinfo:fan", "hwinfo:0", "HWiNFO EC", HardwareCategory.Cooling, "CPU Fan", HardwareSensorType.Fan, 1450.0, "RPM", clock.UtcNow, "HWiNFO64", SensorQuality.Valid),
            ]);

        await using var composite = new CompositeHardwareTelemetryProvider(
            primary,
            new WindowsNetworkTelemetryProvider(),
            new HwInfoSharedMemoryReader(),
            clock,
            customHwInfoProbe: _ => hwInfoSnap);

        // 1. Deduplication when primary succeeds.
        var merged = await composite.ReadSensorsAsync();
        Assert.True(merged.IsSuccess);
        Assert.Single(merged.Value!, r => r.Name == "CPU Package");
        Assert.Single(merged.Value!, r => r.Name == "CPU Fan" && r.ProviderName == "HWiNFO64");

        // 2. Fallback preservation when primary fails.
        primary.ReturnReadFailure = true;
        var fallback = await composite.ReadSensorsAsync();
        Assert.True(fallback.IsSuccess);
        Assert.Contains(fallback.Value!, r => r.Name == "CPU Fan" && r.ProviderName == "HWiNFO64");
    }

    [Fact]
    public async Task SecurityGuards_EnforceLoopbackOpenRgb_RejectUncAndAds_AndParsePeExportsWithoutExecution()
    {
        // 1. OpenRGB loopback-only enforcement
        Assert.True(OpenRgbSdkClient.TryParseHostAndPort("127.0.0.1:6742", out var h1, out var p1));
        Assert.Equal("127.0.0.1", h1);
        Assert.Equal(6742, p1);
        Assert.True(OpenRgbSdkClient.TryParseHostAndPort("[::1]:6742", out var h2, out var p2));
        Assert.Equal("::1", h2);
        Assert.Equal(6742, p2);
        Assert.True(OpenRgbSdkClient.TryParseHostAndPort("localhost:6742", out _, out _));

        Assert.False(OpenRgbSdkClient.TryParseHostAndPort("192.168.1.50:6742", out _, out _));
        Assert.False(OpenRgbSdkClient.TryParseHostAndPort("example.com:6742", out _, out _));

        using var rgbClient = new OpenRgbSdkClient();
        var remoteAttempt = await rgbClient.ConnectAsync("192.168.1.50", 6742);
        Assert.True(remoteAttempt.IsFailure);
        Assert.Equal("OPENRGB_LOOPBACK_ONLY", remoteAttempt.Error?.Code);

        // 2. LocalFileSecurityHelper strict checks
        Assert.False(LocalFileSecurityHelper.IsSafeLocalFilePath(@"\\attacker\share\FanControl.exe"));
        Assert.False(LocalFileSecurityHelper.IsSafeLocalFilePath(@"\\?\C:\Tools\FanControl.exe"));
        Assert.False(LocalFileSecurityHelper.IsSafeLocalFilePath(@"C:\Tools\FanControl.exe:hidden"));
        Assert.False(LocalFileSecurityHelper.IsSafeLocalFilePath(@"C:\Tools\CON.exe"));
        Assert.False(LocalFileSecurityHelper.IsSafeLocalFilePath("C:\\Tools\\bad\"quote.exe"));
        Assert.False(LocalFileSecurityHelper.IsSafeLocalFilePath(@"C:\Windows\System32\cmd.exe", requireFixedDrive: false, rejectProtectedSystemPaths: true));

        // 3. Managed PE export verification without NativeLibrary.TryLoad / DllMain
        Assert.False(LocalFileSecurityHelper.VerifyPeExportsWithoutExecution(@"\\attacker\share\evil.dll", ["pmOpenSession"]));
        if (OperatingSystem.IsWindows())
        {
            var kernel32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "kernel32.dll");
            Assert.True(LocalFileSecurityHelper.VerifyPeExportsWithoutExecution(kernel32, ["GetCurrentProcessId", "CloseHandle"]));
            Assert.False(LocalFileSecurityHelper.VerifyPeExportsWithoutExecution(kernel32, ["NonExistentExport_TRexTest"]));
        }

        // 4. PersonalPathRedactor handles usernames containing spaces
        var redactor = new PersonalPathRedactor(@"C:\Users\CurrentUser");
        var redacted = redactor.RedactPersonalPaths(@"Error opening C:\Users\Jane Doe\Documents\settings.json");
        Assert.DoesNotContain("Jane Doe", redacted, StringComparison.Ordinal);
        Assert.Contains("[USER_PROFILE]\\Documents\\settings.json", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SqliteDatabase_BackupRestore_CorruptionWalPreservation_AndActiveSessionPruneGuard()
    {
        using var paths = new TempAppPaths();
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 24, 3, 20, 0, TimeSpan.Zero));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        var settings = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        var sessionRepo = new SqliteGamingSessionRepository(db);

        Assert.True((await db.InitializeAsync()).IsSuccess);

        // Save custom ReducedMotion=true option & create backup.
        var saveRes = await settings.SaveAsync(new AppOptions { ReducedMotion = true, DataRetentionDays = 45 });
        Assert.True(saveRes.IsSuccess);
        var backupRes = await db.CreateBackupAsync("p13-test-backup.db");
        Assert.True(backupRes.IsSuccess);

        // Overwrite settings, then restore backup and confirm cache invalidation + restoration.
        Assert.True((await settings.SaveAsync(new AppOptions { ReducedMotion = false, DataRetentionDays = 7 })).IsSuccess);
        Assert.False((await settings.LoadAsync()).ReducedMotion);

        var restoreRes = await db.RestoreFromBackupAsync(backupRes.Value!);
        Assert.True(restoreRes.IsSuccess);
        var restoredOpts = await settings.LoadAsync();
        Assert.True(restoredOpts.ReducedMotion);
        Assert.Equal(45, restoredOpts.DataRetentionDays);

        // Active (unended) old gaming session must NOT be deleted by retention prune.
        var oldOpenSession = new PersistedGamingSessionRecord(
            "open-old", null, "Long Running Game", null,
            clock.UtcNow.AddDays(-10), EndedUtc: null, "Active",
            null, null, null, null, null, null);
        var oldClosedSession = new PersistedGamingSessionRecord(
            "closed-old", null, "Finished Game", null,
            clock.UtcNow.AddDays(-10), EndedUtc: clock.UtcNow.AddDays(-10).AddHours(1), "GameExited",
            50, 60, 70, null, null, null);
        Assert.True((await sessionRepo.UpsertSessionAsync(oldOpenSession)).IsSuccess);
        Assert.True((await sessionRepo.UpsertSessionAsync(oldClosedSession)).IsSuccess);

        var pruneRes = await db.PruneExpiredDataAsync(7);
        Assert.True(pruneRes.IsSuccess);
        Assert.Equal(1, pruneRes.Value!.PrunedSessions);
        Assert.NotNull(await sessionRepo.GetByIdAsync("open-old"));
        Assert.Null(await sessionRepo.GetByIdAsync("closed-old"));

        // Corrupt DB recovery must preserve WAL mode AND survive repeated InitializeAsync() calls.
        using var corruptPaths = new TempAppPaths();
        await File.WriteAllBytesAsync(corruptPaths.DatabaseFilePath, "NOT A VALID SQLITE FILE"u8.ToArray());
        using var corruptDb = new SqliteDatabaseService(corruptPaths, clock, NullLogger<SqliteDatabaseService>.Instance);

        var rec1 = await corruptDb.InitializeAsync();
        Assert.True(rec1.IsSuccess);
        Assert.Equal(DatabaseState.RecoveredFromCorruption, corruptDb.CurrentHealth.State);

        // Verify repeated InitializeAsync preserves RecoveredFromCorruption and WAL mode is active.
        var rec2 = await corruptDb.InitializeAsync();
        Assert.True(rec2.IsSuccess);
        Assert.Equal(DatabaseState.RecoveredFromCorruption, corruptDb.CurrentHealth.State);

        await using var conn = await corruptDb.OpenConnectionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        var journalMode = (await cmd.ExecuteScalarAsync())?.ToString();
        Assert.Equal("wal", journalMode, ignoreCase: true);
    }

    [Fact]
    public void TelemetryChartMath_StrictCelsiusDetection_NonFiniteSinglePoint_AndFixedThermalScale()
    {
        Assert.True(TelemetryChartMath.IsTemperatureUnit("°C"));
        Assert.True(TelemetryChartMath.IsTemperatureUnit("C"));
        Assert.False(TelemetryChartMath.IsTemperatureUnit("MB/sec"));
        Assert.False(TelemetryChartMath.IsTemperatureUnit("cycles"));
        Assert.False(TelemetryChartMath.IsTemperatureUnit("%"));

        // Non-finite single sample must return empty list (never fabricate minY baseline).
        var nanPlot = TelemetryChartMath.MapPointsToPlot([double.NaN], 400, 120, 8, 0, 100, 30, stretchToFill: false);
        Assert.Empty(nanPlot);

        // Fixed scale for Celsius covers up to 110°C without clipping hotspots.
        var (minC, maxC) = TelemetryChartMath.ComputeSmartRange([70, 104], [], "°C", autoScale: false);
        Assert.Equal(0.0, minC);
        Assert.Equal(110.0, maxC);
    }
}
