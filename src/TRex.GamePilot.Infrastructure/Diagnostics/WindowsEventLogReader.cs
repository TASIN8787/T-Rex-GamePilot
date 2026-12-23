using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TRex.GamePilot.Core.Diagnostics;

namespace TRex.GamePilot.Infrastructure.Diagnostics;

/// <summary>
/// Standard-user read-only Windows Event Log collector using documented wevtapi.dll APIs.
/// Strictly allowlists Application and System channels and filters server-side by selected Event IDs.
/// Degrades gracefully if Windows policy restricts access (never requests elevation).
/// </summary>
public sealed class WindowsEventLogReader : IWindowsEventLogReader
{
    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;
    private const int ErrorAccessDenied = 5;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorNoMoreItems = 259;

    private static readonly HashSet<string> AllowedChannels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Application",
        "System",
    };

    private readonly IPathRedactor _redactor;

    public WindowsEventLogReader(IPathRedactor redactor)
    {
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
    }

    public Task<WindowsEventLogQueryResult> QueryRelevantEventsAsync(
        string channelName,
        IReadOnlyCollection<int> eventIds,
        TimeSpan lookback,
        int maxEntries,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentNullException.ThrowIfNull(eventIds);
        cancellationToken.ThrowIfCancellationRequested();

        if (!AllowedChannels.Contains(channelName))
        {
            return Task.FromResult(new WindowsEventLogQueryResult(
                channelName,
                AccessPermitted: false,
                Entries: [],
                StatusNote: $"Channel '{channelName}' is excluded by GamePilot's read-only minimal-evidence policy."));
        }

        if (eventIds.Count == 0)
        {
            return Task.FromResult(new WindowsEventLogQueryResult(
                channelName,
                AccessPermitted: true,
                Entries: [],
                StatusNote: "No event IDs requested."));
        }

        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new WindowsEventLogQueryResult(
                channelName,
                AccessPermitted: false,
                Entries: [],
                StatusNote: "Windows Event Log collection is available on Windows only."));
        }

        var boundedMax = Math.Clamp(maxEntries, 1, 50);
        var boundedLookbackMs = (long)Math.Clamp(lookback.TotalMilliseconds, 60_000, TimeSpan.FromDays(30).TotalMilliseconds);
        var query = BuildProviderScopedXPathQuery(channelName, eventIds, boundedLookbackMs);

        return Task.Run(() => ExecuteQuery(channelName, query, boundedMax, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Builds a provider- and severity-scoped XPath query for known System/Application diagnostic events
    /// so unrelated informational events sharing an Event ID (e.g. UserModePowerService ID 51, Kernel-Boot ID 153,
    /// or .NET Runtime Info ID 1000) never crowd out or false-positive against real crash/storage/TDR events.
    /// </summary>
    public static string BuildProviderScopedXPathQuery(
        string channelName,
        IReadOnlyCollection<int> eventIds,
        long lookbackMilliseconds)
    {
        var clauses = new List<string>(6);
        var idSet = new HashSet<int>(eventIds);

        if (string.Equals(channelName, "System", StringComparison.OrdinalIgnoreCase))
        {
            if (idSet.Remove(4101))
            {
                clauses.Add("(Provider[@Name='Display'] and EventID=4101)");
            }

            if (idSet.Remove(41))
            {
                clauses.Add("(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41 and Level<=2)");
            }

            if (idSet.Remove(6008))
            {
                clauses.Add("(Provider[@Name='EventLog'] and EventID=6008 and Level<=2)");
            }

            var diskIds = new List<int>(3);
            if (idSet.Remove(7))
            {
                diskIds.Add(7);
            }

            if (idSet.Remove(51))
            {
                diskIds.Add(51);
            }

            if (idSet.Remove(153))
            {
                diskIds.Add(153);
            }

            if (diskIds.Count > 0)
            {
                var idExpr = string.Join(" or ", diskIds.Select(id => $"EventID={id}"));
                clauses.Add($"((Provider[@Name='disk'] or Provider[@Name='stornvme'] or Provider[@Name='storahci'] or Provider[@Name='storport'] or Provider[@Name='Ntfs']) and ({idExpr}) and Level<=3)");
            }
        }
        else if (string.Equals(channelName, "Application", StringComparison.OrdinalIgnoreCase))
        {
            if (idSet.Remove(1000))
            {
                clauses.Add("(Provider[@Name='Application Error'] and EventID=1000 and Level<=2)");
            }

            if (idSet.Remove(1002))
            {
                clauses.Add("(Provider[@Name='Application Hang'] and EventID=1002 and Level<=2)");
            }
        }

        foreach (var remainingId in idSet)
        {
            if (remainingId > 0)
            {
                clauses.Add($"(EventID={remainingId} and Level<=3)");
            }
        }

        if (clauses.Count == 0)
        {
            return BuildSafeXPathQuery(eventIds, lookbackMilliseconds);
        }

        var combined = string.Join(" or ", clauses);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"*[System[({combined}) and TimeCreated[timediff(@SystemTime) <= {lookbackMilliseconds}]]]");
    }

    public static string BuildSafeXPathQuery(IReadOnlyCollection<int> eventIds, long lookbackMilliseconds)
    {
        var sb = new StringBuilder(128);
        sb.Append("*[System[(");
        var first = true;
        foreach (var id in eventIds)
        {
            if (id <= 0)
            {
                continue;
            }

            if (!first)
            {
                sb.Append(" or ");
            }

            sb.Append(CultureInfo.InvariantCulture, $"EventID={id}");
            first = false;
        }

        if (first)
        {
            sb.Append("EventID=-1");
        }

        sb.Append(CultureInfo.InvariantCulture, $") and TimeCreated[timediff(@SystemTime) <= {lookbackMilliseconds}]]]");
        return sb.ToString();
    }

    private WindowsEventLogQueryResult ExecuteQuery(
        string channelName,
        string xPathQuery,
        int maxEntries,
        CancellationToken cancellationToken)
    {
        var queryHandle = NativeMethods.EvtQuery(
            IntPtr.Zero,
            channelName,
            xPathQuery,
            EvtQueryChannelPath | EvtQueryReverseDirection);

        if (queryHandle == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == ErrorAccessDenied)
            {
                return new WindowsEventLogQueryResult(
                    channelName,
                    AccessPermitted: false,
                    Entries: [],
                    StatusNote: $"Read access to '{channelName}' Event Log was restricted under standard-user policy (Win32 {err}).");
            }

            return new WindowsEventLogQueryResult(
                channelName,
                AccessPermitted: false,
                Entries: [],
                StatusNote: $"Could not open '{channelName}' Event Log (Win32 {err}).");
        }

        var entries = new List<WindowsEventLogEntry>(Math.Min(maxEntries, 25));
        try
        {
            var batch = new IntPtr[Math.Min(maxEntries, 16)];
            while (entries.Count < maxEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var remaining = Math.Min(batch.Length, maxEntries - entries.Count);
                var ok = NativeMethods.EvtNext(queryHandle, (uint)remaining, batch, 2000, 0, out var returned);
                if (!ok)
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == ErrorNoMoreItems || returned == 0)
                    {
                        break;
                    }

                    break;
                }

                for (var i = 0; i < returned; i++)
                {
                    var evtHandle = batch[i];
                    try
                    {
                        var xml = RenderEventXml(evtHandle);
                        if (!string.IsNullOrWhiteSpace(xml))
                        {
                            var parsed = ParseEventXml(channelName, xml);
                            if (parsed is not null)
                            {
                                entries.Add(parsed);
                            }
                        }
                    }
                    finally
                    {
                        if (evtHandle != IntPtr.Zero)
                        {
                            _ = NativeMethods.EvtClose(evtHandle);
                        }
                    }
                }
            }

            return new WindowsEventLogQueryResult(
                channelName,
                AccessPermitted: true,
                Entries: entries,
                StatusNote: $"Inspected '{channelName}' Event Log cleanly ({entries.Count} matching entry/entries).");
        }
        finally
        {
            _ = NativeMethods.EvtClose(queryHandle);
        }
    }

    private static string? RenderEventXml(IntPtr eventHandle)
    {
        var bufferSize = 4096;
        var buffer = new byte[bufferSize];

        if (!NativeMethods.EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, (uint)buffer.Length, buffer, out var used, out _))
        {
            var err = Marshal.GetLastWin32Error();
            if (err != ErrorInsufficientBuffer || used == 0 || used > 262_144)
            {
                return null;
            }

            buffer = new byte[used];
            if (!NativeMethods.EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, (uint)buffer.Length, buffer, out used, out _))
            {
                return null;
            }
        }

        if (used < 2)
        {
            return null;
        }

        // UTF-16LE null-terminated XML string returned by EvtRender.
        var str = Encoding.Unicode.GetString(buffer, 0, (int)used);
        return str.TrimEnd('\0');
    }

    private WindowsEventLogEntry? ParseEventXml(string channelName, string xml)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };

            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var doc = XDocument.Load(reader);
            var root = doc.Root;
            if (root is null)
            {
                return null;
            }

            var ns = root.Name.Namespace;
            var sys = root.Element(ns + "System");
            if (sys is null)
            {
                return null;
            }

            var idText = sys.Element(ns + "EventID")?.Value;
            if (!int.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var eventId))
            {
                return null;
            }

            var provider = sys.Element(ns + "Provider")?.Attribute("Name")?.Value ?? "Windows";
            var levelCode = int.TryParse(sys.Element(ns + "Level")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lvl)
                ? lvl
                : 4;
            var levelDisplay = levelCode switch
            {
                1 => "Critical",
                2 => "Error",
                3 => "Warning",
                _ => "Information",
            };

            var timeAttr = sys.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
            var timeUtc = DateTimeOffset.TryParse(timeAttr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedTs)
                ? parsedTs.ToUniversalTime()
                : DateTimeOffset.UtcNow;

            var dataParts = new List<string>(4);
            var eventData = root.Element(ns + "EventData");
            if (eventData is not null)
            {
                foreach (var d in eventData.Elements(ns + "Data"))
                {
                    var val = d.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        var name = d.Attribute("Name")?.Value;
                        dataParts.Add(string.IsNullOrWhiteSpace(name) ? val : $"{name}={val}");
                        if (dataParts.Count >= 4)
                        {
                            break;
                        }
                    }
                }
            }

            var rawSummary = dataParts.Count > 0
                ? string.Join(" | ", dataParts)
                : $"Event ID {eventId} from {provider}";

            if (rawSummary.Length > 240)
            {
                rawSummary = rawSummary[..240] + "...";
            }

            return new WindowsEventLogEntry(
                Channel: channelName,
                EventId: eventId,
                ProviderName: provider,
                LevelDisplay: levelDisplay,
                TimeCreatedUtc: timeUtc,
                MessageSummary: _redactor.RedactPersonalPaths(rawSummary));
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static class NativeMethods
    {
        [DllImport("wevtapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr EvtQuery(
            IntPtr session,
            string path,
            string? query,
            uint flags);

        [DllImport("wevtapi.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EvtNext(
            IntPtr resultSet,
            uint eventArraySize,
            [Out] IntPtr[] eventArray,
            uint timeout,
            uint flags,
            out uint returned);

        [DllImport("wevtapi.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EvtRender(
            IntPtr context,
            IntPtr fragment,
            uint flags,
            uint bufferSize,
            [Out] byte[] buffer,
            out uint bufferUsed,
            out uint propertyCount);

        [DllImport("wevtapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EvtClose(IntPtr handle);
    }
}
