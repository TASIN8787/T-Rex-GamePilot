using System.Globalization;
using Microsoft.Data.Sqlite;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Persistence;

internal static class SqliteReadHelpers
{
    public static DateTimeOffset ParseUtc(string raw) =>
        DateTimeOffset.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public static DateTimeOffset? ParseNullableUtc(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ParseUtc(reader.GetString(ordinal));

    public static string? GetNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static double? GetNullableDouble(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);

    public static object ToDbValue(object? value) => value ?? DBNull.Value;

    public static string FormatUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}

public sealed class SqliteGameRepository(SqliteDatabaseService database) : IGameRepository
{
    private readonly SqliteDatabaseService _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<PersistedGameRecord>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<PersistedGameRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, launcher, executable_path, install_directory, detection_source,
                   detection_confidence, assigned_profile_id, is_ignored, last_played_utc,
                   total_playtime_minutes, updated_utc, external_app_id, launch_uri,
                   executable_mappings_json, discovery_notes, is_user_customized
            FROM games
            ORDER BY title COLLATE NOCASE ASC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadGame(reader));
        }

        return list;
    }

    public async Task<PersistedGameRecord?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, launcher, executable_path, install_directory, detection_source,
                   detection_confidence, assigned_profile_id, is_ignored, last_played_utc,
                   total_playtime_minutes, updated_utc, external_app_id, launch_uri,
                   executable_mappings_json, discovery_notes, is_user_customized
            FROM games
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadGame(reader) : null;
    }

    public async Task<OperationResult<PersistedGameRecord>> UpsertAsync(PersistedGameRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.Title))
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_INVALID", "Game ID and title are required.");
        }

        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO games (
                    id, title, launcher, executable_path, install_directory, detection_source,
                    detection_confidence, assigned_profile_id, is_ignored, last_played_utc,
                    total_playtime_minutes, updated_utc, external_app_id, launch_uri,
                    executable_mappings_json, discovery_notes, is_user_customized
                ) VALUES (
                    $id, $title, $launcher, $exePath, $installDir, $source,
                    $confidence, $profileId, $ignored, $lastPlayed, $playtime, $updated,
                    $externalAppId, $launchUri, $mappingsJson, $discoveryNotes, $isUserCustomized
                )
                ON CONFLICT(id) DO UPDATE SET
                    title = excluded.title,
                    launcher = excluded.launcher,
                    executable_path = excluded.executable_path,
                    install_directory = excluded.install_directory,
                    detection_source = excluded.detection_source,
                    detection_confidence = excluded.detection_confidence,
                    assigned_profile_id = excluded.assigned_profile_id,
                    is_ignored = excluded.is_ignored,
                    last_played_utc = excluded.last_played_utc,
                    total_playtime_minutes = excluded.total_playtime_minutes,
                    updated_utc = excluded.updated_utc,
                    external_app_id = excluded.external_app_id,
                    launch_uri = excluded.launch_uri,
                    executable_mappings_json = excluded.executable_mappings_json,
                    discovery_notes = excluded.discovery_notes,
                    is_user_customized = excluded.is_user_customized;
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$title", record.Title);
            cmd.Parameters.AddWithValue("$launcher", record.Launcher);
            cmd.Parameters.AddWithValue("$exePath", record.ExecutablePath);
            cmd.Parameters.AddWithValue("$installDir", record.InstallDirectory);
            cmd.Parameters.AddWithValue("$source", record.DetectionSource);
            cmd.Parameters.AddWithValue("$confidence", record.DetectionConfidence);
            cmd.Parameters.AddWithValue("$profileId", SqliteReadHelpers.ToDbValue(record.AssignedProfileId));
            cmd.Parameters.AddWithValue("$ignored", record.IsIgnored ? 1 : 0);
            cmd.Parameters.AddWithValue("$lastPlayed", record.LastPlayedUtc.HasValue ? SqliteReadHelpers.FormatUtc(record.LastPlayedUtc.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("$playtime", record.TotalPlaytimeMinutes);
            cmd.Parameters.AddWithValue("$updated", SqliteReadHelpers.FormatUtc(record.UpdatedUtc));
            cmd.Parameters.AddWithValue("$externalAppId", SqliteReadHelpers.ToDbValue(record.ExternalAppId));
            cmd.Parameters.AddWithValue("$launchUri", SqliteReadHelpers.ToDbValue(record.LaunchUri));
            cmd.Parameters.AddWithValue("$mappingsJson", string.IsNullOrWhiteSpace(record.ExecutableMappingsJson) ? "[]" : record.ExecutableMappingsJson);
            cmd.Parameters.AddWithValue("$discoveryNotes", SqliteReadHelpers.ToDbValue(record.DiscoveryNotes));
            cmd.Parameters.AddWithValue("$isUserCustomized", record.IsUserCustomized ? 1 : 0);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(record);
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_UPSERT_FAILED", "Failed to persist game metadata.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM games WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected > 0);
    }

    private static PersistedGameRecord ReadGame(SqliteDataReader r) => new(
        r.GetString(0),
        r.GetString(1),
        r.GetString(2),
        r.GetString(3),
        r.GetString(4),
        r.GetString(5),
        r.GetString(6),
        SqliteReadHelpers.GetNullableString(r, 7),
        r.GetInt32(8) != 0,
        SqliteReadHelpers.ParseNullableUtc(r, 9),
        r.GetInt32(10),
        SqliteReadHelpers.ParseUtc(r.GetString(11)),
        SqliteReadHelpers.GetNullableString(r, 12),
        SqliteReadHelpers.GetNullableString(r, 13),
        r.IsDBNull(14) ? "[]" : r.GetString(14),
        SqliteReadHelpers.GetNullableString(r, 15),
        !r.IsDBNull(16) && r.GetInt32(16) != 0);
}

public sealed class SqliteProfileRepository(SqliteDatabaseService database) : IProfileRepository
{
    private readonly SqliteDatabaseService _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<PersistedProfileRecord>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<PersistedProfileRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, summary, sampling_preset, is_default, auto_record_session,
                   target_power_plan_guid, power_plan_approved, created_utc, updated_utc,
                   is_enabled, tracked_metrics_json, notifications_json, companion_apps_json, background_rules_json
            FROM profiles
            ORDER BY is_default DESC, name COLLATE NOCASE ASC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadProfile(reader));
        }

        return list;
    }

    public async Task<PersistedProfileRecord?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, summary, sampling_preset, is_default, auto_record_session,
                   target_power_plan_guid, power_plan_approved, created_utc, updated_utc,
                   is_enabled, tracked_metrics_json, notifications_json, companion_apps_json, background_rules_json
            FROM profiles
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadProfile(reader) : null;
    }

    public async Task<OperationResult<PersistedProfileRecord>> UpsertAsync(PersistedProfileRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.Name))
        {
            return OperationResult.Failure<PersistedProfileRecord>("PROFILE_INVALID", "Profile ID and name are required.");
        }

        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO profiles (
                    id, name, summary, sampling_preset, is_default, auto_record_session,
                    target_power_plan_guid, power_plan_approved, created_utc, updated_utc,
                    is_enabled, tracked_metrics_json, notifications_json, companion_apps_json, background_rules_json
                ) VALUES (
                    $id, $name, $summary, $preset, $isDefault, $autoRecord,
                    $powerPlan, $approved, $created, $updated,
                    $isEnabled, $trackedMetrics, $notifications, $companionApps, $backgroundRules
                )
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    summary = excluded.summary,
                    sampling_preset = excluded.sampling_preset,
                    is_default = excluded.is_default,
                    auto_record_session = excluded.auto_record_session,
                    target_power_plan_guid = excluded.target_power_plan_guid,
                    power_plan_approved = excluded.power_plan_approved,
                    updated_utc = excluded.updated_utc,
                    is_enabled = excluded.is_enabled,
                    tracked_metrics_json = excluded.tracked_metrics_json,
                    notifications_json = excluded.notifications_json,
                    companion_apps_json = excluded.companion_apps_json,
                    background_rules_json = excluded.background_rules_json;
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$name", record.Name);
            cmd.Parameters.AddWithValue("$summary", record.Summary);
            cmd.Parameters.AddWithValue("$preset", (int)record.SamplingPreset);
            cmd.Parameters.AddWithValue("$isDefault", record.IsDefault ? 1 : 0);
            cmd.Parameters.AddWithValue("$autoRecord", record.AutoRecordSession ? 1 : 0);
            cmd.Parameters.AddWithValue("$powerPlan", SqliteReadHelpers.ToDbValue(record.TargetPowerPlanGuid));
            cmd.Parameters.AddWithValue("$approved", record.PowerPlanApproved ? 1 : 0);
            cmd.Parameters.AddWithValue("$created", SqliteReadHelpers.FormatUtc(record.CreatedUtc));
            cmd.Parameters.AddWithValue("$updated", SqliteReadHelpers.FormatUtc(record.UpdatedUtc));
            cmd.Parameters.AddWithValue("$isEnabled", record.IsEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$trackedMetrics", string.IsNullOrWhiteSpace(record.TrackedMetricsJson) ? "[]" : record.TrackedMetricsJson);
            cmd.Parameters.AddWithValue("$notifications", string.IsNullOrWhiteSpace(record.NotificationsJson) ? "{}" : record.NotificationsJson);
            cmd.Parameters.AddWithValue("$companionApps", string.IsNullOrWhiteSpace(record.CompanionAppsJson) ? "[]" : record.CompanionAppsJson);
            cmd.Parameters.AddWithValue("$backgroundRules", string.IsNullOrWhiteSpace(record.BackgroundRulesJson) ? "[]" : record.BackgroundRulesJson);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(record);
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<PersistedProfileRecord>("PROFILE_UPSERT_FAILED", "Failed to save profile.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (string.Equals(id, "global-default", StringComparison.Ordinal))
        {
            return OperationResult.Failure<bool>("PROFILE_PROTECTED", "The Global Default Profile cannot be deleted.");
        }

        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM profiles WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected > 0);
    }

    private static PersistedProfileRecord ReadProfile(SqliteDataReader r) => new(
        r.GetString(0),
        r.GetString(1),
        r.GetString(2),
        (MonitoringPreset)r.GetInt32(3),
        r.GetInt32(4) != 0,
        r.GetInt32(5) != 0,
        SqliteReadHelpers.GetNullableString(r, 6),
        r.GetInt32(7) != 0,
        SqliteReadHelpers.ParseUtc(r.GetString(8)),
        SqliteReadHelpers.ParseUtc(r.GetString(9)),
        r.IsDBNull(10) || r.GetInt32(10) != 0,
        r.IsDBNull(11) ? "[]" : r.GetString(11),
        r.IsDBNull(12) ? "{}" : r.GetString(12),
        r.IsDBNull(13) ? "[]" : r.GetString(13),
        r.IsDBNull(14) ? "[]" : r.GetString(14));
}

public sealed class SqliteProfileActionJournalRepository(SqliteDatabaseService database) : IProfileActionJournalRepository
{
    private readonly SqliteDatabaseService _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<PersistedProfileActionJournalRecord>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var bounded = Math.Clamp(limit, 1, 500);
        var list = new List<PersistedProfileActionJournalRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, profile_id, action_type, target_key, original_value, applied_value,
                   recovery_method, state, applied_utc, restored_utc, error_message
            FROM profile_action_journal
            ORDER BY applied_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", bounded);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadEntry(reader));
        }

        return list;
    }

    public async Task<IReadOnlyList<PersistedProfileActionJournalRecord>> GetUnfinishedAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<PersistedProfileActionJournalRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, profile_id, action_type, target_key, original_value, applied_value,
                   recovery_method, state, applied_utc, restored_utc, error_message
            FROM profile_action_journal
            WHERE state = 'Applied'
            ORDER BY applied_utc DESC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadEntry(reader));
        }

        return list;
    }

    public async Task<OperationResult<PersistedProfileActionJournalRecord>> RecordAsync(
        PersistedProfileActionJournalRecord entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO profile_action_journal (
                    id, profile_id, action_type, target_key, original_value, applied_value,
                    recovery_method, state, applied_utc, restored_utc, error_message
                ) VALUES (
                    $id, $profileId, $actionType, $targetKey, $orig, $applied,
                    $recovery, $state, $appliedUtc, $restoredUtc, $error
                );
                """;
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.Parameters.AddWithValue("$profileId", entry.ProfileId);
            cmd.Parameters.AddWithValue("$actionType", entry.ActionType);
            cmd.Parameters.AddWithValue("$targetKey", entry.TargetKey);
            cmd.Parameters.AddWithValue("$orig", entry.OriginalValue);
            cmd.Parameters.AddWithValue("$applied", entry.AppliedValue);
            cmd.Parameters.AddWithValue("$recovery", entry.RecoveryMethod);
            cmd.Parameters.AddWithValue("$state", entry.State);
            cmd.Parameters.AddWithValue("$appliedUtc", SqliteReadHelpers.FormatUtc(entry.AppliedUtc));
            cmd.Parameters.AddWithValue("$restoredUtc", entry.RestoredUtc.HasValue ? SqliteReadHelpers.FormatUtc(entry.RestoredUtc.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("$error", SqliteReadHelpers.ToDbValue(entry.ErrorMessage));

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(entry);
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<PersistedProfileActionJournalRecord>("JOURNAL_WRITE_FAILED", "Failed to record profile action journal entry.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> MarkRestoredAsync(
        string id,
        DateTimeOffset restoredUtc,
        string state = "Restored",
        string? errorMessage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE profile_action_journal
            SET state = $state, restored_utc = $restoredUtc, error_message = $error
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$state", state);
        cmd.Parameters.AddWithValue("$restoredUtc", SqliteReadHelpers.FormatUtc(restoredUtc));
        cmd.Parameters.AddWithValue("$error", SqliteReadHelpers.ToDbValue(errorMessage));
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected > 0);
    }

    private static PersistedProfileActionJournalRecord ReadEntry(SqliteDataReader r) => new(
        r.GetString(0),
        r.GetString(1),
        r.GetString(2),
        r.GetString(3),
        r.GetString(4),
        r.GetString(5),
        r.GetString(6),
        r.GetString(7),
        SqliteReadHelpers.ParseUtc(r.GetString(8)),
        SqliteReadHelpers.ParseNullableUtc(r, 9),
        SqliteReadHelpers.GetNullableString(r, 10));
}

public sealed class SqliteGamingSessionRepository(SqliteDatabaseService database) : IGamingSessionRepository
{
    private readonly SqliteDatabaseService _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<PersistedGamingSessionRecord>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var bounded = Math.Clamp(limit, 1, 500);
        var list = new List<PersistedGamingSessionRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, game_id, game_title, profile_id, started_utc, ended_utc, exit_reason,
                   avg_cpu_percent, avg_gpu_percent, max_temp_celsius, avg_fps, one_percent_low_fps, metrics_provider
            FROM gaming_sessions
            ORDER BY started_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", bounded);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadSessionRecord(reader));
        }

        return list;
    }

    public async Task<PersistedGamingSessionRecord?> GetByIdAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, game_id, game_title, profile_id, started_utc, ended_utc, exit_reason,
                   avg_cpu_percent, avg_gpu_percent, max_temp_celsius, avg_fps, one_percent_low_fps, metrics_provider
            FROM gaming_sessions
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadSessionRecord(reader)
            : null;
    }

    public async Task<IReadOnlyList<PersistedGamingSessionRecord>> GetOpenSessionsAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<PersistedGamingSessionRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, game_id, game_title, profile_id, started_utc, ended_utc, exit_reason,
                   avg_cpu_percent, avg_gpu_percent, max_temp_celsius, avg_fps, one_percent_low_fps, metrics_provider
            FROM gaming_sessions
            WHERE ended_utc IS NULL
            ORDER BY started_utc DESC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadSessionRecord(reader));
        }

        return list;
    }

    private static PersistedGamingSessionRecord ReadSessionRecord(SqliteDataReader reader) => new(
        reader.GetString(0),
        SqliteReadHelpers.GetNullableString(reader, 1),
        reader.GetString(2),
        SqliteReadHelpers.GetNullableString(reader, 3),
        SqliteReadHelpers.ParseUtc(reader.GetString(4)),
        SqliteReadHelpers.ParseNullableUtc(reader, 5),
        reader.GetString(6),
        SqliteReadHelpers.GetNullableDouble(reader, 7),
        SqliteReadHelpers.GetNullableDouble(reader, 8),
        SqliteReadHelpers.GetNullableDouble(reader, 9),
        SqliteReadHelpers.GetNullableDouble(reader, 10),
        SqliteReadHelpers.GetNullableDouble(reader, 11),
        SqliteReadHelpers.GetNullableString(reader, 12));

    public async Task<OperationResult<PersistedGamingSessionRecord>> UpsertSessionAsync(
        PersistedGamingSessionRecord session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO gaming_sessions (
                    id, game_id, game_title, profile_id, started_utc, ended_utc, exit_reason,
                    avg_cpu_percent, avg_gpu_percent, max_temp_celsius, avg_fps, one_percent_low_fps, metrics_provider
                ) VALUES (
                    $id, $gameId, $gameTitle, $profileId, $started, $ended, $exitReason,
                    $avgCpu, $avgGpu, $maxTemp, $avgFps, $lowFps, $provider
                )
                ON CONFLICT(id) DO UPDATE SET
                    ended_utc = excluded.ended_utc,
                    exit_reason = excluded.exit_reason,
                    avg_cpu_percent = excluded.avg_cpu_percent,
                    avg_gpu_percent = excluded.avg_gpu_percent,
                    max_temp_celsius = excluded.max_temp_celsius,
                    avg_fps = excluded.avg_fps,
                    one_percent_low_fps = excluded.one_percent_low_fps,
                    metrics_provider = excluded.metrics_provider;
                """;
            cmd.Parameters.AddWithValue("$id", session.Id);
            cmd.Parameters.AddWithValue("$gameId", SqliteReadHelpers.ToDbValue(session.GameId));
            cmd.Parameters.AddWithValue("$gameTitle", session.GameTitle);
            cmd.Parameters.AddWithValue("$profileId", SqliteReadHelpers.ToDbValue(session.ProfileId));
            cmd.Parameters.AddWithValue("$started", SqliteReadHelpers.FormatUtc(session.StartedUtc));
            cmd.Parameters.AddWithValue("$ended", session.EndedUtc.HasValue ? SqliteReadHelpers.FormatUtc(session.EndedUtc.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("$exitReason", session.ExitReason);
            cmd.Parameters.AddWithValue("$avgCpu", SqliteReadHelpers.ToDbValue(session.AvgCpuPercent));
            cmd.Parameters.AddWithValue("$avgGpu", SqliteReadHelpers.ToDbValue(session.AvgGpuPercent));
            cmd.Parameters.AddWithValue("$maxTemp", SqliteReadHelpers.ToDbValue(session.MaxTempCelsius));
            cmd.Parameters.AddWithValue("$avgFps", SqliteReadHelpers.ToDbValue(session.AvgFps));
            cmd.Parameters.AddWithValue("$lowFps", SqliteReadHelpers.ToDbValue(session.OnePercentLowFps));
            cmd.Parameters.AddWithValue("$provider", SqliteReadHelpers.ToDbValue(session.MetricsProvider));

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // Compact WAL back into main database file once a gaming session finishes
            // so multi-hour sessions keep total on-disk footprint minimal.
            if (session.EndedUtc.HasValue)
            {
                await using var ckpt = connection.CreateCommand();
                ckpt.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                await ckpt.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return OperationResult.Success(session);
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<PersistedGamingSessionRecord>("SESSION_UPSERT_FAILED", "Failed to save gaming session.", ex.Message);
        }
    }

    public async Task<OperationResult<int>> AppendSnapshotsBatchAsync(
        string sessionId,
        IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(snapshots);
        if (snapshots.Count == 0)
        {
            return OperationResult.Success(0);
        }

        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO performance_snapshots (
                        session_id, timestamp_utc, cpu_percent, gpu_percent,
                        memory_used_gb, cpu_temp_celsius, gpu_temp_celsius, fps
                    ) VALUES (
                        $sessionId, $ts, $cpu, $gpu, $mem, $cpuTemp, $gpuTemp, $fps
                    );
                    """;

                var pSession = cmd.Parameters.Add("$sessionId", SqliteType.Text);
                var pTs = cmd.Parameters.Add("$ts", SqliteType.Text);
                var pCpu = cmd.Parameters.Add("$cpu", SqliteType.Real);
                var pGpu = cmd.Parameters.Add("$gpu", SqliteType.Real);
                var pMem = cmd.Parameters.Add("$mem", SqliteType.Real);
                var pCpuTemp = cmd.Parameters.Add("$cpuTemp", SqliteType.Real);
                var pGpuTemp = cmd.Parameters.Add("$gpuTemp", SqliteType.Real);
                var pFps = cmd.Parameters.Add("$fps", SqliteType.Real);

                foreach (var snap in snapshots)
                {
                    pSession.Value = sessionId;
                    pTs.Value = SqliteReadHelpers.FormatUtc(snap.TimestampUtc);
                    pCpu.Value = SqliteReadHelpers.ToDbValue(snap.CpuPercent);
                    pGpu.Value = SqliteReadHelpers.ToDbValue(snap.GpuPercent);
                    pMem.Value = SqliteReadHelpers.ToDbValue(snap.MemoryUsedGb);
                    pCpuTemp.Value = SqliteReadHelpers.ToDbValue(snap.CpuTempCelsius);
                    pGpuTemp.Value = SqliteReadHelpers.ToDbValue(snap.GpuTempCelsius);
                    pFps.Value = SqliteReadHelpers.ToDbValue(snap.Fps);
                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return OperationResult.Success(snapshots.Count);
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<int>("SNAPSHOT_BATCH_FAILED", "Failed to persist batched telemetry snapshots.", ex.Message);
        }
    }

    public async Task<IReadOnlyList<PersistedPerformanceSnapshotRecord>> GetSnapshotsForSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var list = new List<PersistedPerformanceSnapshotRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, session_id, timestamp_utc, cpu_percent, gpu_percent,
                   memory_used_gb, cpu_temp_celsius, gpu_temp_celsius, fps
            FROM performance_snapshots
            WHERE session_id = $sessionId
            ORDER BY timestamp_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$sessionId", sessionId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new PersistedPerformanceSnapshotRecord(
                reader.GetInt64(0),
                reader.GetString(1),
                SqliteReadHelpers.ParseUtc(reader.GetString(2)),
                SqliteReadHelpers.GetNullableDouble(reader, 3),
                SqliteReadHelpers.GetNullableDouble(reader, 4),
                SqliteReadHelpers.GetNullableDouble(reader, 5),
                SqliteReadHelpers.GetNullableDouble(reader, 6),
                SqliteReadHelpers.GetNullableDouble(reader, 7),
                SqliteReadHelpers.GetNullableDouble(reader, 8)));
        }

        return list;
    }

    public async Task<OperationResult<bool>> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM gaming_sessions WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", sessionId);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected > 0);
    }
}

public sealed class SqliteDiagnosticReportRepository(SqliteDatabaseService database) : IDiagnosticReportRepository
{
    private readonly SqliteDatabaseService _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<PersistedDiagnosticReportRecord>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        var bounded = Math.Clamp(limit, 1, 200);
        var list = new List<PersistedDiagnosticReportRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, scan_type, generated_utc, highest_severity, findings_count, summary, redacted_payload_json
            FROM diagnostic_reports
            ORDER BY generated_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", bounded);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new PersistedDiagnosticReportRecord(
                reader.GetString(0),
                reader.GetString(1),
                SqliteReadHelpers.ParseUtc(reader.GetString(2)),
                (DiagnosticSeverity)reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.GetString(6)));
        }

        return list;
    }

    public async Task<OperationResult<PersistedDiagnosticReportRecord>> SaveAsync(
        PersistedDiagnosticReportRecord report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO diagnostic_reports (
                    id, scan_type, generated_utc, highest_severity, findings_count, summary, redacted_payload_json
                ) VALUES (
                    $id, $scanType, $generated, $severity, $count, $summary, $payload
                )
                ON CONFLICT(id) DO UPDATE SET
                    highest_severity = excluded.highest_severity,
                    findings_count = excluded.findings_count,
                    summary = excluded.summary,
                    redacted_payload_json = excluded.redacted_payload_json;
                """;
            cmd.Parameters.AddWithValue("$id", report.Id);
            cmd.Parameters.AddWithValue("$scanType", report.ScanType);
            cmd.Parameters.AddWithValue("$generated", SqliteReadHelpers.FormatUtc(report.GeneratedUtc));
            cmd.Parameters.AddWithValue("$severity", (int)report.HighestSeverity);
            cmd.Parameters.AddWithValue("$count", report.FindingsCount);
            cmd.Parameters.AddWithValue("$summary", report.Summary);
            cmd.Parameters.AddWithValue("$payload", report.RedactedPayloadJson);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(report);
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<PersistedDiagnosticReportRecord>("REPORT_SAVE_FAILED", "Failed to save diagnostic report.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM diagnostic_reports WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected > 0);
    }
}

public sealed class SqliteIntegrationPreferenceRepository(SqliteDatabaseService database) : IIntegrationPreferenceRepository
{
    private readonly SqliteDatabaseService _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<PersistedIntegrationPreferenceRecord>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<PersistedIntegrationPreferenceRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT integration_id, is_enabled, endpoint_address, auto_connect, updated_utc
            FROM integration_preferences
            ORDER BY integration_id ASC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new PersistedIntegrationPreferenceRecord(
                reader.GetString(0),
                reader.GetInt32(1) != 0,
                SqliteReadHelpers.GetNullableString(reader, 2),
                reader.GetInt32(3) != 0,
                SqliteReadHelpers.ParseUtc(reader.GetString(4))));
        }

        return list;
    }

    public async Task<OperationResult<PersistedIntegrationPreferenceRecord>> UpsertAsync(
        PersistedIntegrationPreferenceRecord pref,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pref);
        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO integration_preferences (integration_id, is_enabled, endpoint_address, auto_connect, updated_utc)
                VALUES ($id, $enabled, $endpoint, $autoConnect, $updated)
                ON CONFLICT(integration_id) DO UPDATE SET
                    is_enabled = excluded.is_enabled,
                    endpoint_address = excluded.endpoint_address,
                    auto_connect = excluded.auto_connect,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$id", pref.IntegrationId);
            cmd.Parameters.AddWithValue("$enabled", pref.IsEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$endpoint", SqliteReadHelpers.ToDbValue(pref.EndpointAddress));
            cmd.Parameters.AddWithValue("$autoConnect", pref.AutoConnect ? 1 : 0);
            cmd.Parameters.AddWithValue("$updated", SqliteReadHelpers.FormatUtc(pref.UpdatedUtc));

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(pref);
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<PersistedIntegrationPreferenceRecord>("INTEGRATION_PREF_FAILED", "Failed to save integration preference.", ex.Message);
        }
    }
}

public sealed class SqliteNotificationRepository(SqliteDatabaseService database) : INotificationRepository
{
    private readonly SqliteDatabaseService _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<NotificationRecord>> GetActiveAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        var bounded = Math.Clamp(limit, 1, 500);
        var list = new List<NotificationRecord>();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, category, severity, title, message, dedup_key, created_utc,
                   is_read, is_dismissed, action_route, action_label, delivered_to_windows
            FROM notifications
            WHERE is_dismissed = 0
            ORDER BY created_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", bounded);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var routeVal = reader.IsDBNull(9) ? (NavigationRoute?)null : (NavigationRoute)reader.GetInt32(9);
            list.Add(new NotificationRecord(
                Id: reader.GetString(0),
                Category: (NotificationCategory)reader.GetInt32(1),
                Severity: (DiagnosticSeverity)reader.GetInt32(2),
                Title: reader.GetString(3),
                Message: reader.GetString(4),
                DeduplicationKey: reader.GetString(5),
                CreatedUtc: SqliteReadHelpers.ParseUtc(reader.GetString(6)),
                IsRead: reader.GetInt32(7) != 0,
                IsDismissed: reader.GetInt32(8) != 0,
                ActionRoute: routeVal,
                ActionLabel: SqliteReadHelpers.GetNullableString(reader, 10),
                DeliveredToWindows: reader.GetInt32(11) != 0));
        }

        return list;
    }

    public async Task<OperationResult<NotificationRecord>> InsertAsync(NotificationRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notifications (
                    id, category, severity, title, message, dedup_key, created_utc,
                    is_read, is_dismissed, action_route, action_label, delivered_to_windows
                ) VALUES (
                    $id, $cat, $sev, $title, $msg, $dedup, $created,
                    $isRead, $isDismissed, $route, $actionLabel, $delivered
                );
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$cat", (int)record.Category);
            cmd.Parameters.AddWithValue("$sev", (int)record.Severity);
            cmd.Parameters.AddWithValue("$title", record.Title);
            cmd.Parameters.AddWithValue("$msg", record.Message);
            cmd.Parameters.AddWithValue("$dedup", record.DeduplicationKey);
            cmd.Parameters.AddWithValue("$created", SqliteReadHelpers.FormatUtc(record.CreatedUtc));
            cmd.Parameters.AddWithValue("$isRead", record.IsRead ? 1 : 0);
            cmd.Parameters.AddWithValue("$isDismissed", record.IsDismissed ? 1 : 0);
            cmd.Parameters.AddWithValue("$route", record.ActionRoute.HasValue ? (int)record.ActionRoute.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$actionLabel", SqliteReadHelpers.ToDbValue(record.ActionLabel));
            cmd.Parameters.AddWithValue("$delivered", record.DeliveredToWindows ? 1 : 0);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(record);
        }
        catch (SqliteException ex)
        {
            return OperationResult.Failure<NotificationRecord>("NOTIF_INSERT_FAILED", "Failed to save notification locally.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> MarkReadAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE notifications SET is_read = 1 WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected > 0);
    }

    public async Task<OperationResult<int>> MarkAllReadAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE notifications SET is_read = 1 WHERE is_dismissed = 0 AND is_read = 0;";
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected);
    }

    public async Task<OperationResult<bool>> DismissAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE notifications SET is_dismissed = 1, is_read = 1 WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected > 0);
    }

    public async Task<OperationResult<int>> ClearAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM notifications;";
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected);
    }

    public async Task<OperationResult<int>> PruneOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM notifications WHERE created_utc < $cutoff;";
        cmd.Parameters.AddWithValue("$cutoff", SqliteReadHelpers.FormatUtc(cutoffUtc));
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(affected);
    }
}
