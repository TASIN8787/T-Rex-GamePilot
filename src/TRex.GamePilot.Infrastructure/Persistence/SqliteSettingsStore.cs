using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Infrastructure.Persistence;

public sealed class SqliteSettingsStore : ISettingsStore
{
    private const string OptionsKey = "app.options.v1";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly SqliteDatabaseService _database;
    private readonly ISystemClock _clock;
    private readonly ILogger<SqliteSettingsStore> _logger;
    private AppOptions? _cachedOptions;

    public SqliteSettingsStore(
        SqliteDatabaseService database,
        ISystemClock clock,
        ILogger<SqliteSettingsStore> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _database.DatabaseMutatedExternally += OnDatabaseMutatedExternally;
    }

    public void InvalidateCache() => Volatile.Write(ref _cachedOptions, null);

    private void OnDatabaseMutatedExternally(object? sender, EventArgs e) => InvalidateCache();

    public async Task<AppOptions> LoadAsync(CancellationToken cancellationToken = default)
    {
        var cached = Volatile.Read(ref _cachedOptions);
        if (cached is not null)
        {
            return cached;
        }

        try
        {
            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT value_json FROM app_settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", OptionsKey);

            var raw = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            if (string.IsNullOrWhiteSpace(raw))
            {
                var defaults = new AppOptions();
                Volatile.Write(ref _cachedOptions, defaults);
                return defaults;
            }

            var parsed = JsonSerializer.Deserialize<AppOptions>(raw, SerializerOptions);
            if (parsed is null)
            {
                var defaults = new AppOptions();
                Volatile.Write(ref _cachedOptions, defaults);
                return defaults;
            }

            var validation = parsed.Validate();
            var resolved = validation.IsSuccess ? parsed : new AppOptions();
            Volatile.Write(ref _cachedOptions, resolved);
            return resolved;
        }
        catch (Exception ex) when (ex is SqliteException or JsonException or IOException)
        {
            DbLog.DatabaseFailed(_logger, "app_settings", ex);
            return new AppOptions();
        }
    }

    public async Task<OperationResult<AppOptions>> SaveAsync(AppOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var validation = options.Validate();
        if (validation.IsFailure)
        {
            return validation;
        }

        try
        {
            var json = JsonSerializer.Serialize(options, SerializerOptions);
            var updatedUtc = _clock.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value_json, updated_utc)
                VALUES ($key, $json, $updatedUtc)
                ON CONFLICT(key) DO UPDATE SET
                    value_json = excluded.value_json,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$key", OptionsKey);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$updatedUtc", updatedUtc);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _cachedOptions, options);
            return OperationResult.Success(options);
        }
        catch (SqliteException ex) when (SqliteDatabaseService.IsBusyOrLocked(ex))
        {
            return OperationResult.Failure<AppOptions>("DB_LOCKED", "Settings could not be saved because the local database is locked.", ex.Message);
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            DbLog.DatabaseFailed(_logger, "app_settings", ex);
            return OperationResult.Failure<AppOptions>("SETTINGS_SAVE_FAILED", "Failed to save settings to local SQLite storage.", ex.Message);
        }
    }
}
