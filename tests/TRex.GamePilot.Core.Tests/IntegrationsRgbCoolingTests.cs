using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Infrastructure.Integrations;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Storage;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class IntegrationsRgbCoolingTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "TRexGamePilotPhase11Tests",
        Guid.NewGuid().ToString("N"));

    private sealed class FakeClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class FakeProcessEnumerator(IReadOnlyList<RunningProcessSnapshot> processes) : IProcessEnumerator
    {
        public IReadOnlyList<RunningProcessSnapshot> EnumerateProcesses() => processes;
    }

    private sealed class MockCapableCoolingProvider : ICoolingControlProvider
    {
        public bool FailApply { get; set; }
        public int ApplyCalls { get; private set; }
        public int RestoreCalls { get; private set; }

        public Task<CoolingControlCapability> InspectCapabilityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CoolingControlCapability(
                "Verified Mock Cooling Controller",
                DirectControlSupported: true,
                CompanionHandoffAvailable: false,
                DetectedCompanionPath: null,
                StatusMessage: "Mock provider confirms direct curve write support.",
                FailSafePolicy: "BIOS fallback",
                OfficialDocsUrl: "https://example.invalid/"));

        public Task<OperationResult<CoolingCurveProfile>> ApplyCurveAsync(CoolingCurveProfile profile, CancellationToken cancellationToken = default)
        {
            ApplyCalls++;
            if (FailApply)
            {
                return Task.FromResult(OperationResult.Failure<CoolingCurveProfile>("MOCK_APPLY_FAILED", "Controller rejected fan curve write."));
            }

            return Task.FromResult(OperationResult.Success(profile));
        }

        public Task<OperationResult<bool>> RestoreDefaultsAsync(CancellationToken cancellationToken = default)
        {
            RestoreCalls++;
            return Task.FromResult(OperationResult.Success(true));
        }

        public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Failure<bool>("NO_HANDOFF", "Not applicable."));
    }

    private sealed class ThrowingTestAdapter : IIntegrationAdapter
    {
        public IntegrationDescriptor Descriptor { get; } = new(
            "broken-plugin", "Broken Optional Tool", "Test", "Simulates broken external service",
            "MIT", "Test", "https://example.com/", "localhost:9999", false, true, IntegrationCapabilities.None, []);

        public IntegrationStatusReport CurrentStatus { get; } = new(
            "broken-plugin", "Broken Optional Tool", "Test", null, false,
            ProviderConnectionState.Error, "ERROR", IntegrationCapabilities.None,
            string.Empty, string.Empty, null, null, "https://example.com/", DateTimeOffset.UtcNow);

        public Task<IntegrationStatusReport> InspectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated external provider crash");

        public Task<OperationResult<IntegrationStatusReport>> ConnectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated connect crash");

        public Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Success(CurrentStatus));

        public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Failure<bool>("BROKEN", "Broken"));
    }

    [Fact]
    public async Task OpenRgbService_LoopbackMockServer_DiscoversCapabilitiesAppliesConfirmsRestoresAndDetectsConflicts()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 0, 0, TimeSpan.Zero));
        var procEnum = new FakeProcessEnumerator(
        [
            new(401, 4, "iCUE.exe", @"C:\Program Files\Corsair\iCUE.exe", false),
            new(402, 4, "LightingService.exe", @"C:\Program Files\ASUS\LightingService.exe", false),
        ]);

        using var server = new LoopbackMockOpenRgbServer();
        var port = server.Start();

        using var rgbService = new RgbLightingService(procEnum, clock);

        // Constructor stays lazy (no synchronous process enumeration at app startup); refresh detects conflicts prior to connecting.
        Assert.Empty(rgbService.CurrentState.DetectedConflicts);
        var refreshedState = await rgbService.RefreshDevicesAndConflictsAsync();
        Assert.Equal(2, refreshedState.DetectedConflicts.Count);
        Assert.Contains(refreshedState.DetectedConflicts, c => c.VendorSuiteName.Contains("iCUE", StringComparison.OrdinalIgnoreCase));

        // Connect to ephemeral loopback mock OpenRGB SDK v3 server.
        var connectRes = await rgbService.ConnectAsync($"127.0.0.1:{port}");
        Assert.True(connectRes.IsSuccess);
        Assert.Equal(ProviderConnectionState.Connected, connectRes.Value!.ConnectionState);
        Assert.Equal(3, connectRes.Value.NegotiatedProtocolVersion);
        Assert.Equal(2, connectRes.Value.Devices.Count);
        Assert.Equal("T-Rex GamePilot", server.ReceivedClientName);

        var writable = connectRes.Value.Devices[0];
        var unsupported = connectRes.Value.Devices[1];
        Assert.Equal("Memory", writable.DeviceGroup);
        Assert.True(writable.SupportsColorWrite);
        Assert.Equal(4, writable.LedCount);
        Assert.False(unsupported.SupportsColorWrite);
        Assert.Equal(ProviderConnectionState.Unsupported, unsupported.State);

        // Apply Electric Blue (#4169F5) at 100% brightness -> confirmed by server.
        var applyRes = await rgbService.ApplyLightingAsync(new RgbLightingRequest(
            new RgbColorValue(0x41, 0x69, 0xF5), 100, EffectName: "Direct"));
        Assert.True(applyRes.IsSuccess);
        Assert.True(applyRes.Value!.CanRestorePreviousState);
        Assert.True(server.UpdateLedsCallCount >= 1);
        Assert.Equal(0x41, server.LastUpdatedLedColors[0].R);
        Assert.Equal(0x69, server.LastUpdatedLedColors[0].G);
        Assert.Equal(0xF5, server.LastUpdatedLedColors[0].B);

        // Restore previous lighting -> sends original cached colors (0x10, 0x20, 0x30) back to server.
        var restoreRes = await rgbService.RestorePreviousLightingAsync();
        Assert.True(restoreRes.IsSuccess);
        Assert.False(restoreRes.Value!.CanRestorePreviousState);
        Assert.Equal(0x10, server.LastUpdatedLedColors[0].R);
        Assert.Equal(0x20, server.LastUpdatedLedColors[0].G);
        Assert.Equal(0x30, server.LastUpdatedLedColors[0].B);

        // Disconnect cleanly.
        var discRes = await rgbService.DisconnectAsync();
        Assert.True(discRes.IsSuccess);
        Assert.Equal(ProviderConnectionState.Disconnected, discRes.Value!.ConnectionState);
    }

    [Fact]
    public async Task OpenRgbService_UnreachableEndpointAndInvalidInput_DegradeGracefullyWithoutThrowing()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 5, 0, TimeSpan.Zero));
        using var rgbService = new RgbLightingService(new FakeProcessEnumerator([]), clock);

        var badPort = await rgbService.ConnectAsync("127.0.0.1:99999");
        Assert.True(badPort.IsFailure);
        Assert.Equal("OPENRGB_INVALID_ENDPOINT", badPort.Error?.Code);

        var applyWhileDisconnected = await rgbService.ApplyLightingAsync(new RgbLightingRequest(new RgbColorValue(255, 0, 0), 100));
        Assert.True(applyWhileDisconnected.IsFailure);
        Assert.Equal("OPENRGB_NOT_CONNECTED", applyWhileDisconnected.Error?.Code);
    }

    [Fact]
    public async Task CoolingControlService_SeparatesMonitoringFromControl_EnforcesPreviewApprovalRestoreAndHandoff()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 10, 0, TimeSpan.Zero));
        var paths = new WindowsAppPaths(_tempRoot);
        var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        Assert.True((await db.InitializeAsync()).IsSuccess);
        var prefRepo = new SqliteIntegrationPreferenceRepository(db);

        // 1. Default FanControl hand-off provider: direct control MUST stay disabled.
        var launchedPath = string.Empty;
        var handoffProvider = new FanControlHandoffCoolingProvider(
            prefRepo,
            [@"C:\FakeApps\FanControl\FanControl.exe"],
            p => string.Equals(p, @"C:\FakeApps\FanControl\FanControl.exe", StringComparison.OrdinalIgnoreCase),
            p =>
            {
                launchedPath = p;
                return OperationResult.Success(true);
            });

        var handoffService = new CoolingControlService(handoffProvider);
        var cap = await handoffService.InspectCapabilityAsync();
        Assert.False(cap.DirectControlSupported);
        Assert.True(cap.CompanionHandoffAvailable);

        var validCurve = new CoolingCurveProfile(
            "Balanced", [new(30, 30), new(60, 60), new(85, 100)], 30, 65, 100, 3, 2);

        var previewBlocked = handoffService.PreviewCurve(validCurve);
        Assert.False(previewBlocked.CanApplyDirectly);
        Assert.NotNull(previewBlocked.BlockedReason);

        var applyBlocked = await handoffService.ApplyCurveAsync(validCurve, explicitUserApproval: true);
        Assert.True(applyBlocked.IsFailure);
        Assert.Equal("COOLING_DIRECT_CONTROL_UNSUPPORTED", applyBlocked.Error?.Code);

        var launchOk = await handoffService.LaunchFanControlHandoffAsync();
        Assert.True(launchOk.IsSuccess);
        Assert.Equal(@"C:\FakeApps\FanControl\FanControl.exe", launchedPath);

        // 2. Capable verified cooling provider: enforces curve validation, explicit approval, apply, failure & restore.
        var mockProvider = new MockCapableCoolingProvider();
        var capableService = new CoolingControlService(mockProvider);
        await capableService.InspectCapabilityAsync();

        var nonMonotonicCurve = new CoolingCurveProfile(
            "Bad", [new(60, 50), new(40, 80)], 30, 60, 100, 3, 2);
        Assert.False(capableService.PreviewCurve(nonMonotonicCurve).CanApplyDirectly);

        var noApproval = await capableService.ApplyCurveAsync(validCurve, explicitUserApproval: false);
        Assert.True(noApproval.IsFailure);
        Assert.Equal("COOLING_APPROVAL_REQUIRED", noApproval.Error?.Code);

        var okApply = await capableService.ApplyCurveAsync(validCurve, explicitUserApproval: true);
        Assert.True(okApply.IsSuccess);
        Assert.Equal("Balanced", capableService.AppliedCurve?.Name);
        Assert.Equal(1, mockProvider.ApplyCalls);

        mockProvider.FailApply = true;
        var failApply = await capableService.ApplyCurveAsync(validCurve, explicitUserApproval: true);
        Assert.True(failApply.IsFailure);

        var restore = await capableService.RestoreDefaultsAsync();
        Assert.True(restore.IsSuccess);
        Assert.Null(capableService.AppliedCurve);
        Assert.Equal(1, mockProvider.RestoreCalls);
    }

    [Fact]
    public async Task HwInfoAdapter_ReportsAllThreeTruthfulStatesWith12HourFreewareNotice()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 20, 0, TimeSpan.Zero));

        var notInstalled = new HwInfoIntegrationAdapter(
            clock, [@"C:\Missing\HWiNFO64.EXE"], _ => false, () => default);
        Assert.Equal(ProviderConnectionState.NotInstalled, (await notInstalled.InspectAsync()).State);

        var installedInactive = new HwInfoIntegrationAdapter(
            clock, [@"C:\Program Files\HWiNFO64\HWiNFO64.EXE"], _ => true, () => default);
        var s2 = await installedInactive.InspectAsync();
        Assert.Equal(ProviderConnectionState.Disconnected, s2.State);
        Assert.Contains("12 hours", s2.CompatibilityNote, StringComparison.OrdinalIgnoreCase);

        var connected = new HwInfoIntegrationAdapter(
            clock, [@"C:\Program Files\HWiNFO64\HWiNFO64.EXE"], _ => true,
            () => new HwInfoIntegrationAdapter.HwInfoSharedMemoryProbe(true, 1, 1, 14, 92));
        var s3 = await connected.InspectAsync();
        Assert.Equal(ProviderConnectionState.Connected, s3.State);
        Assert.Contains("92 readings", s3.HealthMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IntegrationHubService_IsolatesAdapterErrorsFromStartupAndPeerAdapters()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 1, 30, 0, TimeSpan.Zero));
        var paths = new WindowsAppPaths(_tempRoot);
        var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        Assert.True((await db.InitializeAsync()).IsSuccess);

        var healthyHwInfo = new HwInfoIntegrationAdapter(clock, [], _ => false, () => default);
        var hub = new IntegrationHubService(
            [healthyHwInfo, new ThrowingTestAdapter()],
            new SqliteIntegrationPreferenceRepository(db),
            clock,
            NullLogger<IntegrationHubService>.Instance);

        var reports = await hub.RefreshAllStatusesAsync();
        Assert.Equal(2, reports.Count);
        Assert.Equal(ProviderConnectionState.NotInstalled, reports[0].State);
        Assert.Equal(ProviderConnectionState.Error, reports[1].State);
        Assert.Equal("ERROR (ISOLATED)", reports[1].StatusLabel);

        var connectErr = await hub.ConnectAsync("broken-plugin");
        Assert.True(connectErr.IsFailure);
        Assert.Equal("INTEGRATION_CONNECT_ERROR", connectErr.Error?.Code);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    /// <summary>
    /// Minimal loopback OpenRGB SDK v3 wire-protocol mock server for deterministic integration testing.
    /// </summary>
    private sealed class LoopbackMockOpenRgbServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private Task? _acceptTask;

        public string? ReceivedClientName { get; private set; }
        public int UpdateLedsCallCount { get; private set; }
        public List<RgbColorValue> LastUpdatedLedColors { get; } =
        [
            new(0x10, 0x20, 0x30),
            new(0x10, 0x20, 0x30),
            new(0x10, 0x20, 0x30),
            new(0x10, 0x20, 0x30),
        ];

        public int Start()
        {
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = Task.Run(AcceptLoopAsync);
            return port;
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    using var stream = client.GetStream();
                    await HandleClientAsync(stream).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private async Task HandleClientAsync(NetworkStream stream)
        {
            var header = new byte[16];
            while (!_cts.IsCancellationRequested)
            {
                if (!await TryReadExactAsync(stream, header).ConfigureAwait(false))
                {
                    return;
                }

                var devIdx = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
                var packetId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
                var payloadLen = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));

                var payload = payloadLen > 0 ? new byte[payloadLen] : [];
                if (payloadLen > 0 && !await TryReadExactAsync(stream, payload).ConfigureAwait(false))
                {
                    return;
                }

                switch (packetId)
                {
                    case OpenRgbSdkClient.PacketRequestProtocolVersion:
                        await WritePacketAsync(stream, 0, packetId, BuildUInt32(3)).ConfigureAwait(false);
                        break;
                    case OpenRgbSdkClient.PacketSetClientName:
                        ReceivedClientName = Encoding.UTF8.GetString(payload).TrimEnd('\0');
                        break;
                    case OpenRgbSdkClient.PacketRequestControllerCount:
                        await WritePacketAsync(stream, 0, packetId, BuildUInt32(2)).ConfigureAwait(false);
                        break;
                    case OpenRgbSdkClient.PacketRequestControllerData:
                        var ctrlBytes = devIdx == 0
                            ? BuildControllerDataBytes(1, "Test ARGB RAM", "TestVendor", writable: true, LastUpdatedLedColors)
                            : BuildControllerDataBytes(3, "Read-Only Vendor Strip", "OEM", writable: false, []);
                        await WritePacketAsync(stream, devIdx, packetId, ctrlBytes).ConfigureAwait(false);
                        break;
                    case OpenRgbSdkClient.PacketRgbControllerUpdateLeds:
                        if (payload.Length >= 6)
                        {
                            var count = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4, 2));
                            LastUpdatedLedColors.Clear();
                            for (var i = 0; i < count && (6 + (i * 4) + 3) < payload.Length; i++)
                            {
                                var off = 6 + (i * 4);
                                LastUpdatedLedColors.Add(new RgbColorValue(payload[off], payload[off + 1], payload[off + 2]));
                            }

                            UpdateLedsCallCount++;
                        }

                        break;
                }
            }
        }

        private static async Task<bool> TryReadExactAsync(NetworkStream stream, byte[] buffer)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset)).ConfigureAwait(false);
                if (read == 0)
                {
                    return false;
                }

                offset += read;
            }

            return true;
        }

        private static async Task WritePacketAsync(NetworkStream stream, uint devIdx, uint packetId, byte[] payload)
        {
            var hdr = OpenRgbSdkClient.SerializeHeader(devIdx, packetId, (uint)payload.Length);
            await stream.WriteAsync(hdr).ConfigureAwait(false);
            if (payload.Length > 0)
            {
                await stream.WriteAsync(payload).ConfigureAwait(false);
            }

            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static byte[] BuildUInt32(uint v)
        {
            var b = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
            return b;
        }

        private static byte[] BuildControllerDataBytes(int deviceType, string name, string vendor, bool writable, List<RgbColorValue> colors)
        {
            using var ms = new MemoryStream(256);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

            bw.Write(0u); // size placeholder
            bw.Write(deviceType);
            WriteString(bw, name);
            WriteString(bw, vendor);
            WriteString(bw, "Mock OpenRGB controller");
            WriteString(bw, "1.0");
            WriteString(bw, "SN-001");
            WriteString(bw, "I2C:0");

            if (writable)
            {
                bw.Write((ushort)1); // 1 mode ("Direct")
                bw.Write(0);         // active mode = 0
                WriteString(bw, "Direct");
                bw.Write(0u); // value
                bw.Write(RgbModeInfo.FlagHasPerLedColor | RgbModeInfo.FlagHasBrightness);
                bw.Write(0u); // speed_min
                bw.Write(0u); // speed_max
                bw.Write(0u); // brightness_min (v3)
                bw.Write(100u); // brightness_max (v3)
                bw.Write(0u); // colors_min
                bw.Write(0u); // colors_max
                bw.Write(0u); // speed
                bw.Write(100u); // brightness (v3)
                bw.Write(0u); // direction
                bw.Write(1u); // color_mode (per-LED)
                bw.Write((ushort)0); // mode colors
            }
            else
            {
                bw.Write((ushort)0); // 0 modes
                bw.Write(-1);
            }

            bw.Write((ushort)0); // 0 zones

            var ledCount = writable ? colors.Count : 0;
            bw.Write((ushort)ledCount);
            for (var i = 0; i < ledCount; i++)
            {
                WriteString(bw, $"LED {i}");
                bw.Write((uint)i);
            }

            bw.Write((ushort)ledCount);
            for (var i = 0; i < ledCount; i++)
            {
                bw.Write(colors[i].R);
                bw.Write(colors[i].G);
                bw.Write(colors[i].B);
                bw.Write((byte)0);
            }

            bw.Flush();
            var bytes = ms.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), (uint)bytes.Length);
            return bytes;
        }

        private static void WriteString(BinaryWriter bw, string value)
        {
            var utf8 = Encoding.UTF8.GetBytes($"{value}\0");
            bw.Write((ushort)utf8.Length);
            bw.Write(utf8);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                _acceptTask?.Wait(500);
            }
            catch
            {
            }

            _cts.Dispose();
        }
    }
}
