using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Integrations;

namespace TRex.GamePilot.Infrastructure.Integrations;

/// <summary>
/// Clean-room TCP socket client implementing the documented OpenRGB SDK binary wire protocol
/// ("ORGB" 16-byte little-endian header, default localhost:6742, protocol v0–v3).
/// Zero GPL libraries linked or bundled. Enforces strict packet size and timeout bounds.
/// </summary>
public sealed class OpenRgbSdkClient : IDisposable
{
    public const int DefaultPort = 6742;
    public const string DefaultHost = "127.0.0.1";
    public const uint MaxSupportedClientProtocolVersion = 3;

    public const uint PacketRequestControllerCount = 0;
    public const uint PacketRequestControllerData = 1;
    public const uint PacketRequestProtocolVersion = 40;
    public const uint PacketSetClientName = 50;
    public const uint PacketRgbControllerUpdateLeds = 1050;
    public const uint PacketRgbControllerSetCustomMode = 1100;
    public const uint PacketRgbControllerUpdateMode = 1101;

    private const int HeaderSize = 16;
    private const int MaxPayloadBytes = 262_144;
    private const int MaxControllerCount = 64;
    private const int MaxElementsPerList = 2048;

    private static readonly byte[] MagicBytes = "ORGB"u8.ToArray();

    private TcpClient? _tcpClient;
    private NetworkStream? _stream;
    private bool _disposed;

    public bool IsConnected => _tcpClient is { Connected: true } && _stream is not null;

    public int NegotiatedProtocolVersion { get; private set; }

    public string ConnectedEndpoint { get; private set; } = $"{DefaultHost}:{DefaultPort}";

    public async Task<OperationResult<int>> ConnectAsync(
        string host,
        int port,
        string clientName = "T-Rex GamePilot",
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Disconnect();

        var effectiveHost = string.IsNullOrWhiteSpace(host) ? DefaultHost : host.Trim();
        if (port is < 1 or > 65535)
        {
            return OperationResult.Failure<int>("OPENRGB_INVALID_PORT", $"Port {port} is outside the valid TCP range (1–65535).");
        }

        if (!TryResolveLoopbackAddress(effectiveHost, out var loopbackAddress, out var normalizedHost))
        {
            return OperationResult.Failure<int>(
                "OPENRGB_LOOPBACK_ONLY",
                "OpenRGB SDK connections are restricted to local loopback addresses (127.0.0.1, ::1, or localhost) to enforce local-only privacy.");
        }

        var opTimeout = timeout ?? TimeSpan.FromMilliseconds(2500);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(opTimeout);

        var client = new TcpClient(loopbackAddress.AddressFamily) { NoDelay = true };
        try
        {
            await client.ConnectAsync(loopbackAddress, port, timeoutCts.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            stream.ReadTimeout = (int)opTimeout.TotalMilliseconds;
            stream.WriteTimeout = (int)opTimeout.TotalMilliseconds;

            _tcpClient = client;
            _stream = stream;
            ConnectedEndpoint = loopbackAddress.AddressFamily == AddressFamily.InterNetworkV6
                ? $"[{normalizedHost}]:{port}"
                : $"{normalizedHost}:{port}";

            // Negotiate protocol version (OpenRGB SDK v1+ supports packet 40; fallback to v0 cleanly).
            var negotiated = await NegotiateProtocolVersionAsync(stream, timeoutCts.Token).ConfigureAwait(false);
            NegotiatedProtocolVersion = negotiated;

            // Identify client so it appears clearly inside OpenRGB's SDK Clients tab.
            var nameBytes = Encoding.UTF8.GetBytes($"{clientName}\0");
            await SendPacketAsync(stream, 0, PacketSetClientName, nameBytes, timeoutCts.Token).ConfigureAwait(false);

            return OperationResult.Success(negotiated);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            Disconnect();
            return OperationResult.Failure<int>(
                "OPENRGB_CONNECT_TIMEOUT",
                $"Timed out connecting to OpenRGB SDK server at {effectiveHost}:{port}. Ensure OpenRGB is running with the SDK Server enabled.");
        }
        catch (SocketException ex)
        {
            client.Dispose();
            Disconnect();
            return OperationResult.Failure<int>(
                "OPENRGB_UNREACHABLE",
                $"Could not connect to OpenRGB SDK server at {effectiveHost}:{port} ({ex.SocketErrorCode}). Start OpenRGB and enable its SDK Server.",
                ex.Message);
        }
        catch (IOException ex)
        {
            client.Dispose();
            Disconnect();
            return OperationResult.Failure<int>(
                "OPENRGB_IO_ERROR",
                $"OpenRGB SDK handshake failed at {effectiveHost}:{port}.",
                ex.Message);
        }
    }

    public async Task<OperationResult<IReadOnlyList<RgbControllerDevice>>> GetControllersAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_stream is null || !IsConnected)
        {
            return OperationResult.Failure<IReadOnlyList<RgbControllerDevice>>("OPENRGB_NOT_CONNECTED", "OpenRGB SDK client is not connected.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            await SendPacketAsync(_stream, 0, PacketRequestControllerCount, [], timeoutCts.Token).ConfigureAwait(false);
            var (_, countPayload) = await ReceivePacketAsync(_stream, timeoutCts.Token).ConfigureAwait(false);
            if (countPayload.Length < 4)
            {
                return OperationResult.Failure<IReadOnlyList<RgbControllerDevice>>("OPENRGB_BAD_COUNT", "OpenRGB returned an invalid controller count payload.");
            }

            var rawCount = BinaryPrimitives.ReadUInt32LittleEndian(countPayload);
            var count = (int)Math.Min(rawCount, MaxControllerCount);
            var devices = new List<RgbControllerDevice>(count);

            for (uint i = 0; i < count; i++)
            {
                byte[] reqPayload = NegotiatedProtocolVersion >= 1
                    ? BuildUInt32Payload((uint)NegotiatedProtocolVersion)
                    : [];

                await SendPacketAsync(_stream, i, PacketRequestControllerData, reqPayload, timeoutCts.Token).ConfigureAwait(false);
                var (_, dataPayload) = await ReceivePacketAsync(_stream, timeoutCts.Token).ConfigureAwait(false);

                var parsed = ParseControllerData((int)i, dataPayload, NegotiatedProtocolVersion);
                if (parsed is not null)
                {
                    devices.Add(parsed);
                }
            }

            return OperationResult.Success<IReadOnlyList<RgbControllerDevice>>(devices);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            Disconnect();
            return OperationResult.Failure<IReadOnlyList<RgbControllerDevice>>(
                "OPENRGB_QUERY_FAILED",
                "Lost connection while reading RGB devices from OpenRGB SDK server.",
                ex.Message);
        }
    }

    public async Task<OperationResult<bool>> UpdateLedsAsync(
        int deviceIndex,
        IReadOnlyList<RgbColorValue> colors,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(colors);

        if (_stream is null || !IsConnected)
        {
            return OperationResult.Failure<bool>("OPENRGB_NOT_CONNECTED", "OpenRGB SDK client is not connected.");
        }

        if (deviceIndex < 0 || colors.Count == 0 || colors.Count > MaxElementsPerList)
        {
            return OperationResult.Failure<bool>("OPENRGB_INVALID_LED_PAYLOAD", "Invalid device index or LED color count.");
        }

        try
        {
            var payload = BuildUpdateLedsPayload(colors);
            await SendPacketAsync(_stream, (uint)deviceIndex, PacketRgbControllerUpdateLeds, payload, cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(true);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            Disconnect();
            return OperationResult.Failure<bool>("OPENRGB_WRITE_FAILED", "OpenRGB SDK connection dropped while updating LED colors.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> SetCustomModeAsync(int deviceIndex, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_stream is null || !IsConnected)
        {
            return OperationResult.Failure<bool>("OPENRGB_NOT_CONNECTED", "OpenRGB SDK client is not connected.");
        }

        try
        {
            await SendPacketAsync(_stream, (uint)deviceIndex, PacketRgbControllerSetCustomMode, [], cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(true);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            Disconnect();
            return OperationResult.Failure<bool>("OPENRGB_MODE_FAILED", "Failed to set custom RGB mode on OpenRGB device.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> UpdateModeAsync(
        int deviceIndex,
        RgbModeInfo mode,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(mode);

        if (_stream is null || !IsConnected)
        {
            return OperationResult.Failure<bool>("OPENRGB_NOT_CONNECTED", "OpenRGB SDK client is not connected.");
        }

        try
        {
            var payload = BuildUpdateModePayload(mode, NegotiatedProtocolVersion);
            await SendPacketAsync(_stream, (uint)deviceIndex, PacketRgbControllerUpdateMode, payload, cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(true);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            Disconnect();
            return OperationResult.Failure<bool>("OPENRGB_MODE_FAILED", "Failed to update RGB effect mode on OpenRGB device.", ex.Message);
        }
    }

    public void Disconnect()
    {
        try
        {
            _stream?.Dispose();
        }
        catch
        {
            // Ignore cleanup errors.
        }

        try
        {
            _tcpClient?.Dispose();
        }
        catch
        {
            // Ignore cleanup errors.
        }

        _stream = null;
        _tcpClient = null;
        NegotiatedProtocolVersion = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();
    }

    public static byte[] SerializeHeader(uint deviceIndex, uint packetId, uint payloadSize)
    {
        var header = new byte[HeaderSize];
        MagicBytes.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), deviceIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), packetId);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), payloadSize);
        return header;
    }

    public static byte[] BuildUpdateLedsPayload(IReadOnlyList<RgbColorValue> colors)
    {
        var totalSize = 4 + 2 + (colors.Count * 4);
        var buf = new byte[totalSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)totalSize);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), (ushort)colors.Count);

        var offset = 6;
        for (var i = 0; i < colors.Count; i++)
        {
            buf[offset] = colors[i].R;
            buf[offset + 1] = colors[i].G;
            buf[offset + 2] = colors[i].B;
            buf[offset + 3] = 0;
            offset += 4;
        }

        return buf;
    }

    public static byte[] BuildUpdateModePayload(RgbModeInfo mode, int protocolVersion)
    {
        var nameBytes = Encoding.UTF8.GetBytes($"{mode.Name}\0");
        using var ms = new MemoryStream(128);
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write(0u); // Placeholder for total size
        bw.Write(mode.Index);
        bw.Write((ushort)nameBytes.Length);
        bw.Write(nameBytes);
        bw.Write(mode.Value);
        bw.Write(mode.Flags);
        bw.Write(mode.SpeedMin);
        bw.Write(mode.SpeedMax);

        if (protocolVersion >= 3)
        {
            bw.Write(mode.BrightnessMin);
            bw.Write(mode.BrightnessMax);
        }

        bw.Write(mode.ColorsMin);
        bw.Write(mode.ColorsMax);
        bw.Write(mode.Speed);

        if (protocolVersion >= 3)
        {
            bw.Write(mode.Brightness);
        }

        bw.Write(mode.Direction);
        bw.Write(mode.ColorMode);
        bw.Write((ushort)mode.Colors.Count);
        for (var i = 0; i < mode.Colors.Count; i++)
        {
            bw.Write(mode.Colors[i].R);
            bw.Write(mode.Colors[i].G);
            bw.Write(mode.Colors[i].B);
            bw.Write((byte)0);
        }

        bw.Flush();
        var bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), (uint)bytes.Length);
        return bytes;
    }

    public static RgbControllerDevice? ParseControllerData(int deviceIndex, ReadOnlySpan<byte> payload, int protocolVersion)
    {
        if (payload.Length < 12)
        {
            return null;
        }

        var cursor = 0;
        if (!TryReadUInt32(payload, ref cursor, out _))
        {
            return null;
        }

        if (!TryReadInt32(payload, ref cursor, out var deviceType))
        {
            return null;
        }

        if (!TryReadOpenRgbString(payload, ref cursor, out var name))
        {
            return null;
        }

        var vendor = string.Empty;
        if (protocolVersion >= 1 && !TryReadOpenRgbString(payload, ref cursor, out vendor))
        {
            return null;
        }

        if (!TryReadOpenRgbString(payload, ref cursor, out var description) ||
            !TryReadOpenRgbString(payload, ref cursor, out _) || // version
            !TryReadOpenRgbString(payload, ref cursor, out _) || // serial
            !TryReadOpenRgbString(payload, ref cursor, out var location))
        {
            return null;
        }

        if (!TryReadUInt16(payload, ref cursor, out var numModes) ||
            !TryReadInt32(payload, ref cursor, out var activeModeIndex))
        {
            return null;
        }

        var safeModesCount = Math.Min((int)numModes, MaxElementsPerList);
        var modes = new List<RgbModeInfo>(safeModesCount);
        for (var m = 0; m < safeModesCount; m++)
        {
            if (!TryReadMode(payload, ref cursor, m, protocolVersion, out var modeInfo))
            {
                return null;
            }

            modes.Add(modeInfo);
        }

        if (!TryReadUInt16(payload, ref cursor, out var numZones))
        {
            return null;
        }

        var safeZoneCount = Math.Min((int)numZones, MaxElementsPerList);
        for (var z = 0; z < safeZoneCount; z++)
        {
            if (!SkipZone(payload, ref cursor, protocolVersion))
            {
                return null;
            }
        }

        if (!TryReadUInt16(payload, ref cursor, out var numLeds))
        {
            return null;
        }

        var safeLedCount = Math.Min((int)numLeds, MaxElementsPerList);
        for (var l = 0; l < safeLedCount; l++)
        {
            if (!TryReadOpenRgbString(payload, ref cursor, out _) || !TryReadUInt32(payload, ref cursor, out _))
            {
                return null;
            }
        }

        if (!TryReadUInt16(payload, ref cursor, out var numColors))
        {
            return null;
        }

        var safeColorCount = Math.Min((int)numColors, MaxElementsPerList);
        var colors = new List<RgbColorValue>(safeColorCount);
        for (var c = 0; c < safeColorCount; c++)
        {
            if (cursor + 4 > payload.Length)
            {
                return null;
            }

            colors.Add(new RgbColorValue(payload[cursor], payload[cursor + 1], payload[cursor + 2]));
            cursor += 4;
        }

        var supportsColor = safeLedCount > 0 && modes.Any(m => m.SupportsPerLedColor || m.SupportsModeSpecificColor);
        var supportsEffect = modes.Count > 0;
        var supportsBrightness = supportsColor || modes.Any(m => m.SupportsBrightness);
        var group = MapDeviceTypeToGroup(deviceType);

        var statusNote = supportsColor
            ? $"{safeLedCount} LED(s), {modes.Count} mode(s) confirmed by OpenRGB"
            : "Device discovered, but OpenRGB reports no writable color modes";

        return new RgbControllerDevice(
            DeviceIndex: deviceIndex,
            Name: string.IsNullOrWhiteSpace(name) ? $"RGB Controller #{deviceIndex}" : name,
            Vendor: vendor,
            Description: description,
            Location: location,
            DeviceGroup: group,
            LedCount: safeLedCount,
            ActiveModeIndex: activeModeIndex,
            Modes: modes,
            CurrentColors: colors,
            SupportsColorWrite: supportsColor,
            SupportsEffectWrite: supportsEffect,
            SupportsBrightnessWrite: supportsBrightness,
            State: supportsColor ? ProviderConnectionState.Connected : ProviderConnectionState.Unsupported,
            StatusNote: statusNote);
    }

    public static bool TryParseHostAndPort(string? rawEndpoint, out string host, out int port)
    {
        host = DefaultHost;
        port = DefaultPort;

        if (string.IsNullOrWhiteSpace(rawEndpoint))
        {
            return true;
        }

        var trimmed = rawEndpoint.Trim();
        string hostPart;
        if (trimmed.StartsWith('['))
        {
            var closeBracket = trimmed.IndexOf(']');
            if (closeBracket <= 1)
            {
                return false;
            }

            hostPart = trimmed[1..closeBracket].Trim();
            var remainder = trimmed[(closeBracket + 1)..].Trim();
            if (remainder.Length > 0)
            {
                if (!remainder.StartsWith(':') ||
                    !int.TryParse(remainder[1..], out var parsedBracketPort) ||
                    parsedBracketPort is < 1 or > 65535)
                {
                    return false;
                }

                port = parsedBracketPort;
            }
        }
        else
        {
            var firstColon = trimmed.IndexOf(':');
            var lastColon = trimmed.LastIndexOf(':');
            if (firstColon > 0 && firstColon == lastColon)
            {
                hostPart = trimmed[..lastColon].Trim();
                var portPart = trimmed[(lastColon + 1)..].Trim();
                if (!int.TryParse(portPart, out var parsedPort) || parsedPort is < 1 or > 65535)
                {
                    return false;
                }

                port = parsedPort;
            }
            else
            {
                hostPart = trimmed;
            }
        }

        if (!TryResolveLoopbackAddress(hostPart, out _, out var normalizedHost))
        {
            return false;
        }

        host = normalizedHost;
        return true;
    }

    public static bool TryResolveLoopbackAddress(string? rawHost, out IPAddress address, out string normalizedHost)
    {
        address = IPAddress.Loopback;
        normalizedHost = DefaultHost;

        if (string.IsNullOrWhiteSpace(rawHost))
        {
            return true;
        }

        var trimmed = rawHost.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length > 2)
        {
            trimmed = trimmed[1..^1];
        }

        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            address = IPAddress.Loopback;
            normalizedHost = "localhost";
            return true;
        }

        if (IPAddress.TryParse(trimmed, out var parsed) && IPAddress.IsLoopback(parsed))
        {
            address = parsed;
            normalizedHost = parsed.ToString();
            return true;
        }

        return false;
    }

    private static async Task<int> NegotiateProtocolVersionAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var req = BuildUInt32Payload(MaxSupportedClientProtocolVersion);
        await SendPacketAsync(stream, 0, PacketRequestProtocolVersion, req, cancellationToken).ConfigureAwait(false);
        var (_, respPayload) = await ReceivePacketAsync(stream, cancellationToken).ConfigureAwait(false);
        if (respPayload.Length < 4)
        {
            return 0;
        }

        var serverVersion = BinaryPrimitives.ReadUInt32LittleEndian(respPayload);
        return (int)Math.Min(serverVersion, MaxSupportedClientProtocolVersion);
    }

    private static async Task SendPacketAsync(
        NetworkStream stream,
        uint deviceIndex,
        uint packetId,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        var header = SerializeHeader(deviceIndex, packetId, (uint)payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        if (payload.Length > 0)
        {
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(uint PacketId, byte[] Payload)> ReceivePacketAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var header = new byte[HeaderSize];
        await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false);

        if (header[0] != MagicBytes[0] || header[1] != MagicBytes[1] || header[2] != MagicBytes[2] || header[3] != MagicBytes[3])
        {
            throw new IOException("Invalid OpenRGB packet magic header (expected 'ORGB').");
        }

        var packetId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
        var payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
        if (payloadSize > MaxPayloadBytes)
        {
            throw new IOException($"OpenRGB payload size {payloadSize} exceeds safety cap ({MaxPayloadBytes} bytes).");
        }

        if (payloadSize == 0)
        {
            return (packetId, []);
        }

        var payload = new byte[payloadSize];
        await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return (packetId, payload);
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("OpenRGB SDK server closed the connection unexpectedly.");
            }

            offset += read;
        }
    }

    private static byte[] BuildUInt32Payload(uint value)
    {
        var buf = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        return buf;
    }

    private static bool TryReadMode(
        ReadOnlySpan<byte> payload,
        ref int cursor,
        int modeIndex,
        int protocolVersion,
        out RgbModeInfo mode)
    {
        mode = null!;
        if (!TryReadOpenRgbString(payload, ref cursor, out var name) ||
            !TryReadUInt32(payload, ref cursor, out var value) ||
            !TryReadUInt32(payload, ref cursor, out var flags) ||
            !TryReadUInt32(payload, ref cursor, out var speedMin) ||
            !TryReadUInt32(payload, ref cursor, out var speedMax))
        {
            return false;
        }

        uint brightnessMin = 0;
        uint brightnessMax = 100;
        if (protocolVersion >= 3 &&
            (!TryReadUInt32(payload, ref cursor, out brightnessMin) ||
             !TryReadUInt32(payload, ref cursor, out brightnessMax)))
        {
            return false;
        }

        if (!TryReadUInt32(payload, ref cursor, out var colorsMin) ||
            !TryReadUInt32(payload, ref cursor, out var colorsMax) ||
            !TryReadUInt32(payload, ref cursor, out var speed))
        {
            return false;
        }

        uint brightness = brightnessMax;
        if (protocolVersion >= 3 && !TryReadUInt32(payload, ref cursor, out brightness))
        {
            return false;
        }

        if (!TryReadUInt32(payload, ref cursor, out var direction) ||
            !TryReadUInt32(payload, ref cursor, out var colorMode) ||
            !TryReadUInt16(payload, ref cursor, out var numColors))
        {
            return false;
        }

        var safeColors = Math.Min((int)numColors, MaxElementsPerList);
        var colors = new List<RgbColorValue>(safeColors);
        for (var i = 0; i < safeColors; i++)
        {
            if (cursor + 4 > payload.Length)
            {
                return false;
            }

            colors.Add(new RgbColorValue(payload[cursor], payload[cursor + 1], payload[cursor + 2]));
            cursor += 4;
        }

        mode = new RgbModeInfo(
            modeIndex, name, value, flags, speedMin, speedMax,
            brightnessMin, brightnessMax, colorsMin, colorsMax,
            speed, brightness, direction, colorMode, colors);
        return true;
    }

    private static bool SkipZone(ReadOnlySpan<byte> payload, ref int cursor, int protocolVersion)
    {
        if (!TryReadOpenRgbString(payload, ref cursor, out _) || // zone name
            !TryReadInt32(payload, ref cursor, out _) ||         // zone type
            !TryReadUInt32(payload, ref cursor, out _) ||        // leds_min
            !TryReadUInt32(payload, ref cursor, out _) ||        // leds_max
            !TryReadUInt32(payload, ref cursor, out _) ||        // leds_count
            !TryReadUInt16(payload, ref cursor, out var matrixLen))
        {
            return false;
        }

        if (cursor + matrixLen > payload.Length)
        {
            return false;
        }

        cursor += matrixLen;

        if (protocolVersion >= 4)
        {
            if (!TryReadUInt16(payload, ref cursor, out var segCount))
            {
                return false;
            }

            for (var s = 0; s < segCount; s++)
            {
                if (!TryReadOpenRgbString(payload, ref cursor, out _) ||
                    !TryReadInt32(payload, ref cursor, out _) ||
                    !TryReadUInt32(payload, ref cursor, out _) ||
                    !TryReadUInt32(payload, ref cursor, out _))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TryReadOpenRgbString(ReadOnlySpan<byte> payload, ref int cursor, out string value)
    {
        value = string.Empty;
        if (!TryReadUInt16(payload, ref cursor, out var len))
        {
            return false;
        }

        if (cursor + len > payload.Length)
        {
            return false;
        }

        if (len > 0)
        {
            value = Encoding.UTF8.GetString(payload.Slice(cursor, len)).TrimEnd('\0');
            cursor += len;
        }

        return true;
    }

    private static bool TryReadUInt16(ReadOnlySpan<byte> payload, ref int cursor, out ushort value)
    {
        value = 0;
        if (cursor + 2 > payload.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(cursor, 2));
        cursor += 2;
        return true;
    }

    private static bool TryReadUInt32(ReadOnlySpan<byte> payload, ref int cursor, out uint value)
    {
        value = 0;
        if (cursor + 4 > payload.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(cursor, 4));
        cursor += 4;
        return true;
    }

    private static bool TryReadInt32(ReadOnlySpan<byte> payload, ref int cursor, out int value)
    {
        value = 0;
        if (cursor + 4 > payload.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(cursor, 4));
        cursor += 4;
        return true;
    }

    private static string MapDeviceTypeToGroup(int openRgbDeviceType) => openRgbDeviceType switch
    {
        0 => "Motherboard",
        1 => "Memory",
        2 => "GPU",
        3 or 4 => "Fans", // Cooler / LED Strip
        _ => "Peripherals",
    };
}
