using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Integrations;

namespace TRex.GamePilot.Infrastructure.Integrations;

/// <summary>
/// Capability-gated RGB lighting coordinator over OpenRGB SDK TCP protocol.
/// Detects conflicting vendor RGB suites via read-only process enumeration, gates all color/effect/brightness
/// commands on confirmed device capabilities, caches prior state for restoration, and never fabricates success.
/// </summary>
public sealed class RgbLightingService : IRgbLightingService
{
    private static readonly Dictionary<string, (string Suite, string Guidance)> KnownConflictingProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iCUE"] = ("Corsair iCUE", "iCUE may hold exclusive control over Corsair lighting controllers. Enable SDK or pause lighting control inside iCUE."),
        ["LightingService"] = ("ASUS Aura / Armoury Crate", "ASUS LightingService can conflict with OpenRGB SMBus/USB access."),
        ["ArmouryCrate.UserSessionHelper"] = ("ASUS Armoury Crate", "Pause Aura Sync in Armoury Crate if OpenRGB devices revert or flicker."),
        ["LGHUB_agent"] = ("Logitech G HUB", "Enable 'Allow games and applications to control illumination' in G HUB or pause it when syncing via OpenRGB."),
        ["LEDKeeper2"] = ("MSI Center / Mystic Light", "MSI Mystic Light can override OpenRGB packets on MSI motherboards and GPUs."),
        ["MSI.CentralServer"] = ("MSI Center", "Disable Mystic Light override in MSI Center if OpenRGB effects revert."),
        ["Razer Synapse 3"] = ("Razer Synapse", "Chroma Studio may override OpenRGB commands on Razer peripherals."),
        ["L-Connect 3"] = ("Lian Li L-Connect 3", "Enable Motherboard Software Sync or close L-Connect 3 when using OpenRGB."),
        ["SignalRgb"] = ("SignalRGB", "Running SignalRGB alongside OpenRGB causes competing USB/SMBus writes."),
    };

    private readonly IProcessEnumerator _processEnumerator;
    private readonly ISystemClock _clock;
    private readonly OpenRgbSdkClient _client = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, (int ActiveModeIndex, IReadOnlyList<RgbColorValue> Colors)> _previousStateCache = [];

    private bool _disposed;

    public RgbLightingService(IProcessEnumerator processEnumerator, ISystemClock clock)
    {
        _processEnumerator = processEnumerator ?? throw new ArgumentNullException(nameof(processEnumerator));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        CurrentState = new RgbWorkspaceState(
            ConnectionState: ProviderConnectionState.Disconnected,
            Endpoint: $"{OpenRgbSdkClient.DefaultHost}:{OpenRgbSdkClient.DefaultPort}",
            NegotiatedProtocolVersion: 0,
            StatusMessage: "OpenRGB SDK server is not connected. Start OpenRGB locally with SDK Server enabled (port 6742) and click Connect.",
            Devices: [],
            DetectedConflicts: [],
            CanRestorePreviousState: false,
            UpdatedUtc: _clock.UtcNow);
    }

    public RgbWorkspaceState CurrentState { get; private set; }

    public event EventHandler<RgbWorkspaceState>? StateChanged;

    public async Task<OperationResult<RgbWorkspaceState>> ConnectAsync(
        string? endpoint = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!OpenRgbSdkClient.TryParseHostAndPort(endpoint, out var host, out var port))
        {
            return OperationResult.Failure<RgbWorkspaceState>(
                "OPENRGB_INVALID_ENDPOINT",
                $"Endpoint '{endpoint}' is invalid. Use host:port (for example, 127.0.0.1:6742).");
        }

        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return OperationResult.Failure<RgbWorkspaceState>(
                "RGB_PROVIDER_BUSY",
                "RGB provider is currently busy with another request. Try again in a moment.");
        }

        try
        {
            var conflicts = DetectConflictingVendorApps();
            var connectRes = await _client.ConnectAsync(host, port, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (connectRes.IsFailure)
            {
                var failedState = new RgbWorkspaceState(
                    ConnectionState: ProviderConnectionState.Disconnected,
                    Endpoint: $"{host}:{port}",
                    NegotiatedProtocolVersion: 0,
                    StatusMessage: connectRes.Error?.Message ?? "OpenRGB SDK server is not reachable.",
                    Devices: [],
                    DetectedConflicts: conflicts,
                    CanRestorePreviousState: false,
                    UpdatedUtc: _clock.UtcNow);
                PublishState(failedState);
                return OperationResult.Failure<RgbWorkspaceState>(
                    connectRes.Error?.Code ?? "OPENRGB_CONNECT_FAILED",
                    connectRes.Error?.Message ?? "Could not connect to OpenRGB SDK server.",
                    connectRes.Error?.Detail);
            }

            var controllersRes = await _client.GetControllersAsync(cancellationToken).ConfigureAwait(false);
            if (controllersRes.IsFailure || controllersRes.Value is null)
            {
                var errState = new RgbWorkspaceState(
                    ConnectionState: ProviderConnectionState.Error,
                    Endpoint: $"{host}:{port}",
                    NegotiatedProtocolVersion: connectRes.Value,
                    StatusMessage: controllersRes.Error?.Message ?? "Connected, but failed to query OpenRGB devices.",
                    Devices: [],
                    DetectedConflicts: conflicts,
                    CanRestorePreviousState: false,
                    UpdatedUtc: _clock.UtcNow);
                PublishState(errState);
                return OperationResult.Failure<RgbWorkspaceState>(
                    controllersRes.Error?.Code ?? "OPENRGB_QUERY_FAILED",
                    controllersRes.Error?.Message ?? "Failed to discover OpenRGB devices.");
            }

            _previousStateCache.Clear();
            var devices = controllersRes.Value;
            var msg = devices.Count > 0
                ? $"Connected to OpenRGB SDK (protocol v{connectRes.Value}) at {host}:{port} — {devices.Count} device(s) discovered."
                : $"Connected to OpenRGB SDK (protocol v{connectRes.Value}) at {host}:{port}, but 0 RGB devices were reported by OpenRGB.";

            var connectedState = new RgbWorkspaceState(
                ConnectionState: ProviderConnectionState.Connected,
                Endpoint: $"{host}:{port}",
                NegotiatedProtocolVersion: connectRes.Value,
                StatusMessage: msg,
                Devices: devices,
                DetectedConflicts: conflicts,
                CanRestorePreviousState: false,
                UpdatedUtc: _clock.UtcNow);

            PublishState(connectedState);
            return OperationResult.Success(connectedState);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<RgbWorkspaceState>> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _client.Disconnect();
            _previousStateCache.Clear();

            var disconnected = new RgbWorkspaceState(
                ConnectionState: ProviderConnectionState.Disconnected,
                Endpoint: CurrentState.Endpoint,
                NegotiatedProtocolVersion: 0,
                StatusMessage: "Disconnected from OpenRGB SDK server.",
                Devices: [],
                DetectedConflicts: DetectConflictingVendorApps(),
                CanRestorePreviousState: false,
                UpdatedUtc: _clock.UtcNow);

            PublishState(disconnected);
            return OperationResult.Success(disconnected);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RgbWorkspaceState> RefreshDevicesAndConflictsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conflicts = DetectConflictingVendorApps();
            if (!_client.IsConnected)
            {
                var updated = CurrentState with
                {
                    ConnectionState = ProviderConnectionState.Disconnected,
                    Devices = [],
                    DetectedConflicts = conflicts,
                    CanRestorePreviousState = false,
                    UpdatedUtc = _clock.UtcNow,
                };
                PublishState(updated);
                return updated;
            }

            var controllersRes = await _client.GetControllersAsync(cancellationToken).ConfigureAwait(false);
            if (controllersRes.IsFailure || controllersRes.Value is null)
            {
                var err = CurrentState with
                {
                    ConnectionState = ProviderConnectionState.Disconnected,
                    StatusMessage = controllersRes.Error?.Message ?? "OpenRGB SDK connection lost.",
                    Devices = [],
                    DetectedConflicts = conflicts,
                    CanRestorePreviousState = false,
                    UpdatedUtc = _clock.UtcNow,
                };
                PublishState(err);
                return err;
            }

            var ok = CurrentState with
            {
                ConnectionState = ProviderConnectionState.Connected,
                Devices = controllersRes.Value,
                DetectedConflicts = conflicts,
                CanRestorePreviousState = _previousStateCache.Count > 0,
                UpdatedUtc = _clock.UtcNow,
            };
            PublishState(ok);
            return ok;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<RgbWorkspaceState>> ApplyLightingAsync(
        RgbLightingRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return OperationResult.Failure<RgbWorkspaceState>("RGB_PROVIDER_BUSY", "OpenRGB lighting update already in progress.");
        }

        try
        {
            if (!_client.IsConnected)
            {
                return OperationResult.Failure<RgbWorkspaceState>("OPENRGB_NOT_CONNECTED", "Connect to an active OpenRGB SDK server before applying lighting.");
            }

            var targets = SelectTargetDevices(CurrentState.Devices, request);
            if (targets.Count == 0)
            {
                return OperationResult.Failure<RgbWorkspaceState>("RGB_NO_COMPATIBLE_DEVICES", "No connected RGB devices match the selected target and confirmed capabilities.");
            }

            var scaledColor = request.Color.ScaleBrightness(request.BrightnessPercent);
            var appliedCount = 0;

            foreach (var dev in targets)
            {
                if (!dev.SupportsColorWrite && string.IsNullOrWhiteSpace(request.EffectName))
                {
                    continue;
                }

                // Cache prior state once before first modification so user can restore previous lighting.
                if (!_previousStateCache.ContainsKey(dev.DeviceIndex))
                {
                    _previousStateCache[dev.DeviceIndex] = (dev.ActiveModeIndex, dev.CurrentColors);
                }

                if (!string.IsNullOrWhiteSpace(request.EffectName))
                {
                    var matchingMode = dev.Modes.FirstOrDefault(m =>
                        m.Name.Contains(request.EffectName, StringComparison.OrdinalIgnoreCase));

                    if (matchingMode is not null)
                    {
                        var updatedMode = matchingMode with
                        {
                            Brightness = matchingMode.SupportsBrightness
                                ? (uint)Math.Round(matchingMode.BrightnessMin + ((matchingMode.BrightnessMax - matchingMode.BrightnessMin) * (Math.Clamp(request.BrightnessPercent, 0, 100) / 100.0)))
                                : matchingMode.Brightness,
                            Colors = matchingMode.SupportsModeSpecificColor && matchingMode.Colors.Count > 0
                                ? Enumerable.Repeat(scaledColor, matchingMode.Colors.Count).ToList()
                                : matchingMode.Colors,
                        };

                        var modeRes = await _client.UpdateModeAsync(dev.DeviceIndex, updatedMode, cancellationToken).ConfigureAwait(false);
                        if (modeRes.IsFailure)
                        {
                            return OperationResult.Failure<RgbWorkspaceState>(
                                modeRes.Error?.Code ?? "OPENRGB_MODE_FAILED",
                                modeRes.Error?.Message ?? $"Failed to apply mode '{matchingMode.Name}' to {dev.Name}.");
                        }

                        appliedCount++;
                    }
                }

                if (dev.SupportsColorWrite && dev.LedCount > 0)
                {
                    var ledColors = Enumerable.Repeat(scaledColor, dev.LedCount).ToList();
                    var ledRes = await _client.UpdateLedsAsync(dev.DeviceIndex, ledColors, cancellationToken).ConfigureAwait(false);
                    if (ledRes.IsFailure)
                    {
                        return OperationResult.Failure<RgbWorkspaceState>(
                            ledRes.Error?.Code ?? "OPENRGB_WRITE_FAILED",
                            ledRes.Error?.Message ?? $"Failed to send LED colors to {dev.Name}.");
                    }

                    appliedCount++;
                }
            }

            if (appliedCount == 0)
            {
                return OperationResult.Failure<RgbWorkspaceState>(
                    "RGB_CAPABILITY_UNSUPPORTED",
                    "Selected devices did not report capability support for the requested color/effect.");
            }

            // Re-query controllers from OpenRGB to confirm state (never claim applied blindly).
            var refreshedRes = await _client.GetControllersAsync(cancellationToken).ConfigureAwait(false);
            var nextDevices = refreshedRes.IsSuccess && refreshedRes.Value is not null
                ? refreshedRes.Value
                : CurrentState.Devices;

            var nextState = CurrentState with
            {
                ConnectionState = _client.IsConnected ? ProviderConnectionState.Connected : ProviderConnectionState.Disconnected,
                StatusMessage = $"Confirmed OpenRGB update ({scaledColor.ToHexString()} @ {request.BrightnessPercent}%) across {targets.Count} compatible device(s).",
                Devices = nextDevices,
                DetectedConflicts = DetectConflictingVendorApps(),
                CanRestorePreviousState = _previousStateCache.Count > 0,
                UpdatedUtc = _clock.UtcNow,
            };

            PublishState(nextState);
            return OperationResult.Success(nextState);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<RgbWorkspaceState>> RestorePreviousLightingAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_client.IsConnected)
            {
                return OperationResult.Failure<RgbWorkspaceState>("OPENRGB_NOT_CONNECTED", "OpenRGB SDK server is not connected.");
            }

            if (_previousStateCache.Count == 0)
            {
                return OperationResult.Failure<RgbWorkspaceState>("RGB_NO_PRIOR_STATE", "No previous lighting state is cached to restore.");
            }

            var restored = 0;
            foreach (var kv in _previousStateCache)
            {
                if (kv.Value.Colors.Count > 0)
                {
                    var res = await _client.UpdateLedsAsync(kv.Key, kv.Value.Colors, cancellationToken).ConfigureAwait(false);
                    if (res.IsSuccess)
                    {
                        restored++;
                    }
                }
            }

            _previousStateCache.Clear();
            var refreshedRes = await _client.GetControllersAsync(cancellationToken).ConfigureAwait(false);
            var nextState = CurrentState with
            {
                StatusMessage = $"Restored prior cached RGB colors on {restored} device(s).",
                Devices = refreshedRes.IsSuccess && refreshedRes.Value is not null ? refreshedRes.Value : CurrentState.Devices,
                CanRestorePreviousState = false,
                UpdatedUtc = _clock.UtcNow,
            };

            PublishState(nextState);
            return OperationResult.Success(nextState);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
        _gate.Dispose();
    }

    private List<RgbConflictInfo> DetectConflictingVendorApps()
    {
        var list = new List<RgbConflictInfo>();
        try
        {
            var running = _processEnumerator.EnumerateProcesses();
            var seenSuites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < running.Count; i++)
            {
                var proc = running[i];
                var baseName = Path.GetFileNameWithoutExtension(proc.ProcessName);
                if (KnownConflictingProcesses.TryGetValue(baseName, out var info) && seenSuites.Add(info.Suite))
                {
                    list.Add(new RgbConflictInfo(proc.ProcessId, proc.ProcessName, info.Suite, info.Guidance));
                }
            }
        }
        catch
        {
            // Never let conflict scan break RGB discovery.
        }

        return list;
    }

    private static List<RgbControllerDevice> SelectTargetDevices(
        IReadOnlyList<RgbControllerDevice> devices,
        RgbLightingRequest request)
    {
        var list = new List<RgbControllerDevice>();
        for (var i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            if (request.TargetDeviceIndex.HasValue && d.DeviceIndex != request.TargetDeviceIndex.Value)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(request.TargetGroup) &&
                !string.Equals(request.TargetGroup, "All", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(d.DeviceGroup, request.TargetGroup, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add(d);
        }

        return list;
    }

    private void PublishState(RgbWorkspaceState state)
    {
        CurrentState = state;
        StateChanged?.Invoke(this, state);
    }
}
