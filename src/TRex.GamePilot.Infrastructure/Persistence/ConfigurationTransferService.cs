using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Persistence;

/// <summary>
/// Strict schema-versioned configuration export/import service.
/// Rejects unknown fields, arbitrary executable paths/commands, unsupported schema versions, and privacy violations.
/// </summary>
public sealed class ConfigurationTransferService : IConfigurationTransferService
{
    private const long MaxImportFileBytes = 256 * 1024;

    private static readonly JsonSerializerOptions StrictJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly ISettingsStore _settingsStore;
    private readonly IAppPaths _paths;
    private readonly ISystemClock _clock;

    public ConfigurationTransferService(
        ISettingsStore settingsStore,
        IAppPaths paths,
        ISystemClock clock)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public string SerializeOptions(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var envelope = new ConfigurationExportEnvelope
        {
            SchemaVersion = ConfigurationExportEnvelope.CurrentSchemaVersion,
            Product = "T-Rex GamePilot",
            ExportedUtc = _clock.UtcNow,
            Options = options,
        };
        return JsonSerializer.Serialize(envelope, StrictJsonOptions);
    }

    public OperationResult<AppOptions> DeserializeAndValidateOptions(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return OperationResult.Failure<AppOptions>("CONFIG_EMPTY", "Configuration content is empty.");
        }

        if (Encoding.UTF8.GetByteCount(json) > MaxImportFileBytes)
        {
            return OperationResult.Failure<AppOptions>("CONFIG_TOO_LARGE", "Configuration file exceeds the 256 KB safety limit.");
        }

        ConfigurationExportEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<ConfigurationExportEnvelope>(json, StrictJsonOptions);
        }
        catch (JsonException ex)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_JSON",
                "Configuration file contains invalid JSON or unrecognized/disallowed fields.",
                ex.Message);
        }

        if (envelope is null || envelope.Options is null)
        {
            return OperationResult.Failure<AppOptions>("CONFIG_INVALID_ENVELOPE", "Configuration envelope is missing required fields.");
        }

        if (envelope.SchemaVersion != ConfigurationExportEnvelope.CurrentSchemaVersion)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_UNSUPPORTED_SCHEMA",
                $"Unsupported configuration schema version {envelope.SchemaVersion}. Expected v{ConfigurationExportEnvelope.CurrentSchemaVersion}.");
        }

        if (!string.Equals(envelope.Product, "T-Rex GamePilot", StringComparison.Ordinal))
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_PRODUCT",
                "Configuration file does not match T-Rex GamePilot.");
        }

        return envelope.Options.Validate();
    }

    public async Task<OperationResult<string>> ExportToFileAsync(
        string relativeOrManagedFileName,
        CancellationToken cancellationToken = default)
    {
        _paths.EnsureDirectoriesExist();
        var safePath = _paths.ResolveSafeSubPath(_paths.ExportsDirectory, relativeOrManagedFileName);
        if (safePath.IsFailure)
        {
            return safePath;
        }

        try
        {
            var current = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            var json = SerializeOptions(current);
            var target = safePath.Value!;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllTextAsync(target, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Failure<string>("CONFIG_EXPORT_FAILED", "Failed to export configuration file.", ex.Message);
        }
    }

    public async Task<OperationResult<AppOptions>> ImportFromFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return OperationResult.Failure<AppOptions>("CONFIG_INVALID_PATH", "Import file path is required.");
        }

        try
        {
            var fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
            {
                return OperationResult.Failure<AppOptions>("CONFIG_FILE_NOT_FOUND", "Configuration file was not found.");
            }

            var info = new FileInfo(fullPath);
            if (info.Length > MaxImportFileBytes)
            {
                return OperationResult.Failure<AppOptions>("CONFIG_TOO_LARGE", "Configuration file exceeds the 256 KB safety limit.");
            }

            var json = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            var parsed = DeserializeAndValidateOptions(json);
            if (parsed.IsFailure)
            {
                return parsed;
            }

            return await _settingsStore.SaveAsync(parsed.Value!, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return OperationResult.Failure<AppOptions>("CONFIG_IMPORT_FAILED", "Failed to read or import configuration file.", ex.Message);
        }
    }
}
