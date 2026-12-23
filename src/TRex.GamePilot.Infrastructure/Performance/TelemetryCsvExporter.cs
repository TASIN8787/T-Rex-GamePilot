using System.Globalization;
using System.Text;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Performance;

/// <summary>
/// Exports persisted gaming sessions to RFC-4180 CSV with schema metadata, explicit measurement units,
/// UTC ISO-8601 timestamps, explicit UNAVAILABLE markers for missing readings, and CSV formula protection.
/// </summary>
public sealed class TelemetryCsvExporter : ITelemetryCsvExporter
{
    public const int CsvSchemaVersion = 1;
    public const string MissingValueToken = "UNAVAILABLE";

    private readonly IAppPaths _paths;

    public TelemetryCsvExporter(IAppPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public string BuildSessionCsv(
        PersistedGamingSessionRecord session,
        IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(snapshots);

        var sb = new StringBuilder(1024 + (snapshots.Count * 96));

        sb.AppendLine(CultureInfo.InvariantCulture, $"# schema_version={CsvSchemaVersion}");
        sb.AppendLine("# product=T-Rex GamePilot");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# session_id={SanitizeCommentValue(session.Id)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# game_title={SanitizeCommentValue(session.GameTitle)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# profile_id={SanitizeCommentValue(session.ProfileId ?? MissingValueToken)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# started_utc={session.StartedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# ended_utc={(session.EndedUtc.HasValue ? session.EndedUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : MissingValueToken)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# exit_reason={SanitizeCommentValue(session.ExitReason)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# metrics_provider={SanitizeCommentValue(string.IsNullOrWhiteSpace(session.MetricsProvider) ? MissingValueToken : session.MetricsProvider)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# avg_cpu_percent={FormatNullableNumber(session.AvgCpuPercent)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# avg_gpu_percent={FormatNullableNumber(session.AvgGpuPercent)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# max_temp_celsius={FormatNullableNumber(session.MaxTempCelsius)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# avg_fps={FormatNullableNumber(session.AvgFps)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# one_percent_low_fps={FormatNullableNumber(session.OnePercentLowFps)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# missing_value_token={MissingValueToken}");
        sb.AppendLine("timestamp_utc,elapsed_seconds,cpu_load_percent,gpu_load_percent,memory_used_gb,cpu_temp_celsius,gpu_temp_celsius,fps");

        foreach (var snap in snapshots)
        {
            var elapsed = Math.Max(0.0, (snap.TimestampUtc - session.StartedUtc).TotalSeconds);
            sb.Append(EscapeCsvField(snap.TimestampUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
            sb.Append(',');
            sb.Append(elapsed.ToString("0.0", CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(FormatNullableNumber(snap.CpuPercent));
            sb.Append(',');
            sb.Append(FormatNullableNumber(snap.GpuPercent));
            sb.Append(',');
            sb.Append(FormatNullableNumber(snap.MemoryUsedGb));
            sb.Append(',');
            sb.Append(FormatNullableNumber(snap.CpuTempCelsius));
            sb.Append(',');
            sb.Append(FormatNullableNumber(snap.GpuTempCelsius));
            sb.Append(',');
            sb.AppendLine(FormatNullableNumber(snap.Fps));
        }

        return sb.ToString();
    }

    public async Task<OperationResult<SessionExportResult>> ExportSessionAsync(
        PersistedGamingSessionRecord session,
        IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(snapshots);
        cancellationToken.ThrowIfCancellationRequested();

        _paths.EnsureDirectoriesExist();

        var resolvedPathResult = ResolveDestinationPath(session, destinationFilePath);
        if (resolvedPathResult.IsFailure || string.IsNullOrWhiteSpace(resolvedPathResult.Value))
        {
            return OperationResult.Failure<SessionExportResult>(
                resolvedPathResult.Error?.Code ?? "CSV_EXPORT_PATH_INVALID",
                resolvedPathResult.Error?.Message ?? "Invalid CSV export destination path.",
                resolvedPathResult.Error?.Detail);
        }

        var targetPath = resolvedPathResult.Value;
        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var csvContent = BuildSessionCsv(session, snapshots);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(csvContent);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
            return OperationResult.Success(new SessionExportResult(targetPath, snapshots.Count, bytes.LongLength));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of temp export file.
            }

            return OperationResult.Failure<SessionExportResult>(
                "CSV_EXPORT_WRITE_FAILED",
                $"Could not write CSV export to '{targetPath}'.",
                ex.Message);
        }
    }

    public static string BuildSuggestedFileName(PersistedGamingSessionRecord session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var slug = BuildSafeFileSlug(session.GameTitle);
        var stamp = session.StartedUtc.ToUniversalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return $"gamepilot-session-{slug}-{stamp}.csv";
    }

    public static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sanitized = value;
        var first = sanitized[0];
        if (first is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            sanitized = "'" + sanitized;
        }

        if (sanitized.Contains(',', StringComparison.Ordinal) ||
            sanitized.Contains('"', StringComparison.Ordinal) ||
            sanitized.Contains('\n', StringComparison.Ordinal) ||
            sanitized.Contains('\r', StringComparison.Ordinal))
        {
            return $"\"{sanitized.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return sanitized;
    }

    private OperationResult<string> ResolveDestinationPath(PersistedGamingSessionRecord session, string? destinationFilePath)
    {
        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            var suggested = BuildSuggestedFileName(session);
            return _paths.ResolveSafeSubPath(_paths.ExportsDirectory, suggested);
        }

        var trimmed = destinationFilePath.Trim();
        if (!trimmed.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<string>(
                "CSV_EXTENSION_REQUIRED",
                "Telemetry export destination must use a '.csv' file extension.");
        }

        if (!Path.IsPathRooted(trimmed))
        {
            return _paths.ResolveSafeSubPath(_paths.ExportsDirectory, trimmed);
        }

        try
        {
            if (trimmed.Contains("..", StringComparison.Ordinal))
            {
                return OperationResult.Failure<string>(
                    "PATH_TRAVERSAL_BLOCKED",
                    "Destination file path cannot contain parent directory traversal segments.");
            }

            var fullPath = Path.GetFullPath(trimmed);
            return OperationResult.Success(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return OperationResult.Failure<string>("CSV_EXPORT_PATH_INVALID", "Destination file path is invalid.", ex.Message);
        }
    }

    private static string FormatNullableNumber(double? value)
    {
        if (value is { } v && double.IsFinite(v))
        {
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }

        return MissingValueToken;
    }

    private static string SanitizeCommentValue(string raw)
    {
        var singleLine = raw
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        if (singleLine.Length == 0)
        {
            return MissingValueToken;
        }

        var first = singleLine[0];
        if (first is '=' or '+' or '-' or '@')
        {
            return "'" + singleLine;
        }

        return singleLine;
    }

    private static string BuildSafeFileSlug(string title)
    {
        var sb = new StringBuilder(32);
        var lastDash = false;
        foreach (var ch in title.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }

            if (sb.Length >= 36)
            {
                break;
            }
        }

        var slug = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(slug) ? "session" : slug;
    }
}
