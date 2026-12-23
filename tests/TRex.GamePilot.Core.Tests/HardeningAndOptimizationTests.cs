using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Hardware;
using TRex.GamePilot.Infrastructure.Games;
using TRex.GamePilot.Infrastructure.Performance;
using TRex.GamePilot.Infrastructure.Persistence;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class HardeningAndOptimizationTests
{
    private sealed class FakeClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class TempAppPaths : IAppPaths, IDisposable
    {
        public TempAppPaths()
        {
            RootDirectory = Path.Combine(Path.GetTempPath(), "TRexGamePilotHardeningTests", Guid.NewGuid().ToString("N"));
            EnsureDirectoriesExist();
        }

        public string RootDirectory { get; }
        public string DataDirectory => Path.Combine(RootDirectory, "data");
        public string LogsDirectory => Path.Combine(RootDirectory, "logs");
        public string ExportsDirectory => Path.Combine(RootDirectory, "exports");
        public string CacheDirectory => Path.Combine(RootDirectory, "cache");
        public string DatabaseFilePath => Path.Combine(DataDirectory, "gamepilot.db");

        public OperationResult<string> ResolveSafeSubPath(string baseDirectory, string relativePath) =>
            OperationResult.Success(Path.GetFullPath(Path.Combine(baseDirectory, relativePath)));

        public void EnsureDirectoriesExist()
        {
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogsDirectory);
            Directory.CreateDirectory(ExportsDirectory);
            Directory.CreateDirectory(CacheDirectory);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootDirectory))
                {
                    Directory.Delete(RootDirectory, recursive: true);
                }
            }
            catch
            {
                // Best effort temp cleanup.
            }
        }
    }

    [Fact]
    public void HwInfoSharedMemoryReader_ParsesValidSm2Buffer_AndRejectsMalformedInputs()
    {
        var capturedUtc = new DateTimeOffset(2026, 12, 24, 1, 0, 0, TimeSpan.Zero);
        var validBuffer = BuildSyntheticHwInfoSm2Buffer();

        var parsed = HwInfoSharedMemoryReader.ParseBuffer(validBuffer, capturedUtc);

        Assert.True(parsed.IsMapped);
        Assert.Equal(1u, parsed.Version);
        Assert.Equal(2u, parsed.Revision);
        Assert.Equal(2u, parsed.SensorCount);
        Assert.Equal(4u, parsed.ReadingCount);
        Assert.Equal(2, parsed.Devices.Count);
        Assert.Equal(4, parsed.Readings.Count);

        var cpuTemp = Assert.Single(parsed.Readings, r => r.Name == "CPU Package");
        Assert.Equal(HardwareCategory.Processor, cpuTemp.Category);
        Assert.Equal(HardwareSensorType.Temperature, cpuTemp.SensorType);
        Assert.NotNull(cpuTemp.Value);
        Assert.InRange(cpuTemp.Value!.Value, 67.4, 67.6);
        Assert.Equal(HwInfoSharedMemoryReader.ProviderDisplayName, cpuTemp.ProviderName);

        // Verify Fahrenheit -> Celsius conversion (140 F == 60 C).
        var gpuTemp = Assert.Single(parsed.Readings, r => r.Name == "GPU Temperature");
        Assert.Equal(HardwareCategory.Graphics, gpuTemp.Category);
        Assert.NotNull(gpuTemp.Value);
        Assert.InRange(gpuTemp.Value!.Value, 59.9, 60.1);

        // Verify mV -> V conversion (1250 mV == 1.25 V).
        var cpuVolt = Assert.Single(parsed.Readings, r => r.Name == "Core VID");
        Assert.Equal(HardwareSensorType.Voltage, cpuVolt.SensorType);
        Assert.NotNull(cpuVolt.Value);
        Assert.InRange(cpuVolt.Value!.Value, 1.24, 1.26);

        var fan = Assert.Single(parsed.Readings, r => r.Name == "GPU Fan");
        Assert.Equal(HardwareSensorType.Fan, fan.SensorType);
        Assert.Equal(1650.0, fan.Value);

        // Bad signature rejected safely.
        var badSig = (byte[])validBuffer.Clone();
        badSig[0] = 0x00;
        Assert.False(HwInfoSharedMemoryReader.ParseBuffer(badSig, capturedUtc).IsMapped);

        // Truncated buffer rejected safely.
        Assert.False(HwInfoSharedMemoryReader.ParseBuffer(validBuffer.AsSpan(0, 100), capturedUtc).IsMapped);
    }

    [Fact]
    public async Task CompositeHardwareTelemetryProvider_MergesHwInfoSupplement_WhenPrimaryLacksTempsAndFans()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 5, 0, TimeSpan.Zero));
        await using var primary = new SimulatedHardwareProvider(clock);
        primary.SetSensorFactory((_, ts) =>
        [
            SensorReadingNormalizer.Normalize("sim:cpu/load", "sim:cpu/0", "Simulated CPU", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 28.0, ts, "SimulatedProvider"),
            SensorReadingNormalizer.Normalize("sim:cpu/temp", "sim:cpu/0", "Simulated CPU", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Temperature, null, ts, "SimulatedProvider"),
        ]);

        var hwInfoSnap = HwInfoSharedMemoryReader.ParseBuffer(BuildSyntheticHwInfoSm2Buffer(), clock.UtcNow);
        var composite = new CompositeHardwareTelemetryProvider(
            primary,
            new WindowsNetworkTelemetryProvider(),
            new HwInfoSharedMemoryReader(),
            clock,
            customHwInfoProbe: _ => hwInfoSnap);

        await composite.InitializeAsync();
        var read = await composite.ReadSensorsAsync();

        Assert.True(read.IsSuccess);
        Assert.True(composite.IsHwInfoSupplementActive);
        Assert.Contains("HWiNFO64", composite.Capabilities.ProviderName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(read.Value!, r => r.ProviderName == HwInfoSharedMemoryReader.ProviderDisplayName && r.Name == "CPU Package" && r.Quality == SensorQuality.Valid);
        Assert.Contains(read.Value!, r => r.ProviderName == HwInfoSharedMemoryReader.ProviderDisplayName && r.Name == "GPU Fan" && r.Value == 1650.0);
    }

    [Fact]
    public void HardwareSensorHelper_FiltersPseudoAdapters_AndConvertsThroughputAccurately()
    {
        Assert.True(HardwareSensorHelper.IsPseudoNetworkAdapter("WFP 802.3 MAC Layer LightWeight Filter-0000"));
        Assert.True(HardwareSensorHelper.IsPseudoNetworkAdapter("QoS Packet Scheduler-0000"));
        Assert.True(HardwareSensorHelper.IsPseudoNetworkAdapter("WAN Miniport (IKEv2)"));
        Assert.True(HardwareSensorHelper.IsPseudoNetworkAdapter("Microsoft Kernel Debug Network Adapter"));
        Assert.True(HardwareSensorHelper.IsPseudoNetworkAdapter("vEthernet (WSL)"));
        Assert.False(HardwareSensorHelper.IsPseudoNetworkAdapter("Intel(R) Wi-Fi 6 AX201 160MHz"));
        Assert.False(HardwareSensorHelper.IsPseudoNetworkAdapter("Realtek PCIe 2.5GbE Family Controller"));

        Assert.Equal(100.0, HardwareSensorHelper.ConvertThroughputToMbps(12.5, "MB/s"), precision: 3);
        Assert.Equal(8.389, HardwareSensorHelper.ConvertThroughputToMbps(1.0, "MiB/s"), precision: 3);
        Assert.Equal(8.0, HardwareSensorHelper.ConvertThroughputToMbps(1_000_000.0, "B/s"), precision: 3);
    }

    [Fact]
    public async Task GameProcessMonitorService_CachesLibraryAndSkipsSqliteAndProcessScan_WhenLibraryEmpty()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 10, 0, TimeSpan.Zero));
        var fakeLibrary = new CountingGameLibraryService();
        var fakeEnum = new CountingProcessEnumerator();

        await using var monitor = new GameProcessMonitorService(
            fakeEnum,
            fakeLibrary,
            clock,
            NullLogger<GameProcessMonitorService>.Instance);

        // 5 consecutive polls with an empty library should query SQLite only ONCE and run 0 OS process enumerations.
        for (var i = 0; i < 5; i++)
        {
            Assert.Null(await monitor.PollOnceAsync());
        }

        Assert.Equal(1, fakeLibrary.GetAllCallCount);
        Assert.Equal(0, fakeEnum.EnumerateCallCount);

        // Firing LibraryChanged invalidates the cache on the next poll.
        fakeLibrary.RaiseLibraryChanged();
        Assert.Null(await monitor.PollOnceAsync());
        Assert.Equal(2, fakeLibrary.GetAllCallCount);
    }

    [Fact]
    public async Task SqliteDatabase_HonorsBusyTimeoutCacheSizeRetentionCap_AndDirectSessionQueries()
    {
        using var paths = new TempAppPaths();
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 15, 0, TimeSpan.Zero));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance, busyTimeoutMs: 2_250);
        var init = await db.InitializeAsync();
        Assert.True(init.IsSuccess);

        await using (var conn = await db.OpenConnectionAsync())
        {
            await using var btCmd = conn.CreateCommand();
            btCmd.CommandText = "PRAGMA busy_timeout;";
            Assert.Equal(2_250L, Convert.ToInt64(await btCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture));

            await using var cacheCmd = conn.CreateCommand();
            cacheCmd.CommandText = "PRAGMA cache_size;";
            Assert.Equal(-512L, Convert.ToInt64(await cacheCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
        }

        // Retention max now strictly aligned with AppOptions.MaxRetentionDays (365).
        var invalidRetention = await db.PruneExpiredDataAsync(AppOptions.MaxRetentionDays + 1);
        Assert.True(invalidRetention.IsFailure);
        Assert.Equal("DB_INVALID_RETENTION", invalidRetention.Error?.Code);

        var sessionRepo = new SqliteGamingSessionRepository(db);
        var openSession = new PersistedGamingSessionRecord(
            "sess-open", null, "Open Game", null, clock.UtcNow.AddMinutes(-10), null, "Recording",
            null, null, null, null, null, null);
        var closedSession = new PersistedGamingSessionRecord(
            "sess-closed", null, "Closed Game", null, clock.UtcNow.AddHours(-2), clock.UtcNow.AddHours(-1), "ManualStop",
            45.0, 70.0, 68.0, null, null, null);

        Assert.True((await sessionRepo.UpsertSessionAsync(openSession)).IsSuccess);
        Assert.True((await sessionRepo.UpsertSessionAsync(closedSession)).IsSuccess);

        var byId = await sessionRepo.GetByIdAsync("sess-closed");
        Assert.NotNull(byId);
        Assert.Equal("Closed Game", byId!.GameTitle);

        var openOnly = await sessionRepo.GetOpenSessionsAsync();
        var singleOpen = Assert.Single(openOnly);
        Assert.Equal("sess-open", singleOpen.Id);
    }

    [Fact]
    public void PresentMonFrameRateProvider_CachesStatus_RespectsCustomOverride_AndDelegatesVerifiedStream()
    {
        var scmCalls = 0;
        var provider = new PresentMonFrameRateProvider(
            candidateLibraryPaths: [@"C:\Missing\PresentMonAPI2Loader.dll"],
            fileExists: p => string.Equals(p, @"D:\Custom\PresentMonAPI2Loader.dll", StringComparison.OrdinalIgnoreCase),
            isServiceRunning: () =>
            {
                scmCalls++;
                return true;
            },
            verifyDllExports: _ => true,
            streamClient: null);

        // Multiple InspectStatus calls within cache TTL hit SCM only once.
        var s1 = provider.InspectStatus();
        var s2 = provider.InspectStatus();
        Assert.Equal(1, scmCalls);
        Assert.False(s1.IsAvailable);
        Assert.Equal(s1.StatusMessage, s2.StatusMessage);

        // Setting a custom path invalidates cache and detects the DLL + verifies exports cleanly.
        var s3 = provider.RefreshStatus(@"D:\Custom\PresentMonAPI2Loader.dll");
        Assert.Equal(2, scmCalls);
        Assert.Equal(@"D:\Custom\PresentMonAPI2Loader.dll", s3.DetectedPath);
        Assert.Contains("exports verified", s3.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(provider.TryReadSample(1234));

        // When a verified IPresentMonStreamClient is attached, live samples flow cleanly without fabrication.
        using var fakeStream = new FakeStreamClient();
        var connectedProvider = new PresentMonFrameRateProvider(
            candidateLibraryPaths: [@"D:\Custom\PresentMonAPI2Loader.dll"],
            fileExists: _ => true,
            isServiceRunning: () => true,
            verifyDllExports: _ => true,
            streamClient: fakeStream);

        Assert.True(connectedProvider.InspectStatus().IsAvailable);
        var sample = connectedProvider.TryReadSample(4321);
        Assert.NotNull(sample);
        Assert.Equal(144.0, sample!.AverageFps);
    }

    private sealed class FakeStreamClient : IPresentMonStreamClient
    {
        public bool IsConnected => true;

        public FrameRateSample? TryReadSample(int targetProcessId) =>
            new(DateTimeOffset.UtcNow, targetProcessId, 144.0, 118.0, 6.94, "Verified Test PresentMon API2");

        public void Dispose()
        {
        }
    }

    private sealed class CountingGameLibraryService : IGameLibraryService
    {
        public int GetAllCallCount { get; private set; }
        public GameDiscoveryScanReport? LastScanReport => null;
        public event EventHandler? LibraryChanged;

        public void RaiseLibraryChanged() => LibraryChanged?.Invoke(this, EventArgs.Empty);

        public Task<IReadOnlyList<PersistedGameRecord>> GetAllGamesAsync(CancellationToken cancellationToken = default)
        {
            GetAllCallCount++;
            return Task.FromResult<IReadOnlyList<PersistedGameRecord>>([]);
        }

        public Task<GameDiscoveryScanReport> RefreshLibraryAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<PersistedGameRecord>> AddManualGameAsync(string title, string executablePath, string? installDirectory = null, GameLauncherType launcher = GameLauncherType.Manual, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<PersistedGameRecord>> AddManualFolderAsync(string title, string installDirectory, GameLauncherType launcher = GameLauncherType.Manual, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<PersistedGameRecord>> UpdateGameTitleAsync(string gameId, string newTitle, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<PersistedGameRecord>> AddExecutableMappingAsync(string gameId, string executablePath, bool makePrimary, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<PersistedGameRecord>> SetPrimaryExecutableAsync(string gameId, string executablePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<PersistedGameRecord>> RemoveExecutableMappingAsync(string gameId, string executablePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<PersistedGameRecord>> SetIgnoredAsync(string gameId, bool isIgnored, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<bool>> RemoveGameAsync(string gameId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IReadOnlyList<GameExecutableMapping> ParseExecutableMappings(PersistedGameRecord game) => [];
    }

    private sealed class CountingProcessEnumerator : IProcessEnumerator
    {
        public int EnumerateCallCount { get; private set; }

        public IReadOnlyList<RunningProcessSnapshot> EnumerateProcesses()
        {
            EnumerateCallCount++;
            return [];
        }
    }

    private static byte[] BuildSyntheticHwInfoSm2Buffer()
    {
        const uint sensorSize = HwInfoSharedMemoryReader.MinSensorElementSizeBytes;
        const uint readingSize = HwInfoSharedMemoryReader.MinReadingElementSizeBytes;
        const uint sensorCount = 2;
        const uint readingCount = 4;
        const uint sensorOffset = HwInfoSharedMemoryReader.HeaderSizeBytes;
        const uint readingOffset = sensorOffset + (sensorCount * sensorSize);
        const uint totalSize = readingOffset + (readingCount * readingSize);

        var buffer = new byte[totalSize];
        var span = buffer.AsSpan();

        // Header (44 bytes)
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0, 4), HwInfoSharedMemoryReader.ExpectedSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), 1); // Version
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8, 4), 2); // Revision
        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(12, 8), 1_766_500_000L);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(20, 4), sensorOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(24, 4), sensorSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(28, 4), sensorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(32, 4), readingOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(36, 4), readingSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(40, 4), readingCount);

        WriteSensor(span.Slice((int)sensorOffset, (int)sensorSize), 0x1001, 0, "CPU [#0]: Intel Core i7-1185G7", string.Empty);
        WriteSensor(span.Slice((int)(sensorOffset + sensorSize), (int)sensorSize), 0x2001, 0, "GPU [#0]: NVIDIA GeForce RTX 4070", string.Empty);

        WriteReading(span.Slice((int)readingOffset, (int)readingSize), dwType: 1, sensorIndex: 0, readingId: 1, "CPU Package", string.Empty, "°C", 67.5);
        WriteReading(span.Slice((int)(readingOffset + readingSize), (int)readingSize), dwType: 1, sensorIndex: 1, readingId: 2, "GPU Temperature", string.Empty, "°F", 140.0);
        WriteReading(span.Slice((int)(readingOffset + (2 * readingSize)), (int)readingSize), dwType: 2, sensorIndex: 0, readingId: 3, "Core VID", string.Empty, "mV", 1250.0);
        WriteReading(span.Slice((int)(readingOffset + (3 * readingSize)), (int)readingSize), dwType: 3, sensorIndex: 1, readingId: 4, "GPU Fan", string.Empty, "RPM", 1650.0);

        return buffer;
    }

    private static void WriteSensor(Span<byte> slice, uint id, uint inst, string orig, string user)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(slice.Slice(0, 4), id);
        BinaryPrimitives.WriteUInt32LittleEndian(slice.Slice(4, 4), inst);
        WriteAscii(slice.Slice(8, 128), orig);
        WriteAscii(slice.Slice(136, 128), user);
    }

    private static void WriteReading(Span<byte> slice, uint dwType, uint sensorIndex, uint readingId, string orig, string user, string unit, double value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(slice.Slice(0, 4), dwType);
        BinaryPrimitives.WriteUInt32LittleEndian(slice.Slice(4, 4), sensorIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(slice.Slice(8, 4), readingId);
        WriteAscii(slice.Slice(12, 128), orig);
        WriteAscii(slice.Slice(140, 128), user);
        WriteAscii(slice.Slice(268, 16), unit);
        BinaryPrimitives.WriteDoubleLittleEndian(slice.Slice(284, 8), value);
        BinaryPrimitives.WriteDoubleLittleEndian(slice.Slice(292, 8), value);
        BinaryPrimitives.WriteDoubleLittleEndian(slice.Slice(300, 8), value);
        BinaryPrimitives.WriteDoubleLittleEndian(slice.Slice(308, 8), value);
    }

    private static void WriteAscii(Span<byte> dest, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var bytes = Encoding.Latin1.GetBytes(value);
        bytes.AsSpan(0, Math.Min(bytes.Length, dest.Length - 1)).CopyTo(dest);
    }
}
