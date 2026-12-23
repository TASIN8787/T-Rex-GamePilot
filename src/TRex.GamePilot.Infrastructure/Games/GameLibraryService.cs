using System.Text.Json;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Games;

internal static partial class GameLog
{
    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Game library refresh completed: {Added} added, {Updated} updated, {Duplicates} duplicates resolved, {Issues} notices.")]
    public static partial void LibraryRefreshed(ILogger logger, int added, int updated, int duplicates, int issues);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Warning, Message = "Game discovery adapter {Adapter} failed cleanly: {Reason}")]
    public static partial void AdapterFailed(ILogger logger, string adapter, string reason);

    [LoggerMessage(EventId = 4003, Level = LogLevel.Information, Message = "Active game association changed: {Title} (PID {Pid}, Ambiguous={IsAmbiguous}).")]
    public static partial void ActiveGameChanged(ILogger logger, string title, int pid, bool isAmbiguous);
}

/// <summary>
/// Manages local game library persistence, multi-adapter discovery, deduplication,
/// manual additions, executable mapping overrides, and ignore toggles.
/// </summary>
public sealed class GameLibraryService : IGameLibraryService, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly IGameRepository _gameRepository;
    private readonly ISettingsStore _settingsStore;
    private readonly IReadOnlyList<IGameDiscoveryAdapter> _adapters;
    private readonly ISystemClock _clock;
    private readonly ILogger<GameLibraryService> _logger;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public GameLibraryService(
        IGameRepository gameRepository,
        ISettingsStore settingsStore,
        IEnumerable<IGameDiscoveryAdapter> adapters,
        ISystemClock clock,
        ILogger<GameLibraryService> logger)
    {
        _gameRepository = gameRepository ?? throw new ArgumentNullException(nameof(gameRepository));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _adapters = (adapters ?? throw new ArgumentNullException(nameof(adapters))).ToList();
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public GameDiscoveryScanReport? LastScanReport { get; private set; }

    public event EventHandler? LibraryChanged;

    public Task<IReadOnlyList<PersistedGameRecord>> GetAllGamesAsync(CancellationToken cancellationToken = default) =>
        _gameRepository.GetAllAsync(cancellationToken);

    public async Task<GameDiscoveryScanReport> RefreshLibraryAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            var allCandidates = new List<DiscoveredGameCandidate>();
            var allIssues = new List<DiscoveryIssue>();

            foreach (var adapter in _adapters)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsAdapterEnabled(adapter.LauncherType, options))
                {
                    continue;
                }

                var customFolders = GetCustomFoldersFor(adapter.LauncherType, options);
                var request = new GameDiscoveryRequest(customFolders, IncludeDefaultLocations: true);

                try
                {
                    var adapterReport = await adapter.DiscoverAsync(request, cancellationToken).ConfigureAwait(false);
                    allCandidates.AddRange(adapterReport.Candidates);
                    allIssues.AddRange(adapterReport.Issues);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    GameLog.AdapterFailed(_logger, adapter.AdapterName, ex.Message);
                    allIssues.Add(new DiscoveryIssue(
                        adapter.AdapterName,
                        string.Empty,
                        DiscoveryIssueSeverity.Error,
                        "ADAPTER_ERROR",
                        $"Discovery adapter failed safely: {ex.Message}"));
                }
            }

            // Deduplicate incoming candidates across adapters first.
            var (dedupedCandidates, incomingDuplicates) = DeduplicateCandidates(allCandidates, allIssues);

            var existingGames = (await _gameRepository.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var added = 0;
            var updated = 0;
            var resolvedAgainstExisting = 0;
            var now = _clock.UtcNow;

            foreach (var candidate in dedupedCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var match = FindMatchingExistingGame(existingGames, candidate);

                if (match is null)
                {
                    var newId = CreateStableGameId(candidate);
                    var record = new PersistedGameRecord(
                        Id: newId,
                        Title: candidate.Title,
                        Launcher: GameLauncherDisplay.ToDisplayName(candidate.Launcher),
                        ExecutablePath: candidate.PrimaryExecutablePath,
                        InstallDirectory: candidate.InstallDirectory,
                        DetectionSource: candidate.DetectionSource,
                        DetectionConfidence: GameLauncherDisplay.ToConfidenceLabel(candidate.Confidence),
                        AssignedProfileId: null,
                        IsIgnored: false,
                        LastPlayedUtc: null,
                        TotalPlaytimeMinutes: 0,
                        UpdatedUtc: now,
                        ExternalAppId: candidate.ExternalAppId,
                        LaunchUri: candidate.LaunchUri,
                        ExecutableMappingsJson: SerializeMappings(candidate.ExecutableMappings),
                        DiscoveryNotes: candidate.IsIncompleteInstall
                            ? AppendNote(candidate.Notes, "Launcher manifest reports install/update is incomplete.")
                            : candidate.Notes,
                        IsUserCustomized: false);

                    var upsert = await _gameRepository.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
                    if (upsert.IsSuccess)
                    {
                        existingGames.Add(record);
                        added++;
                    }
                }
                else
                {
                    if (!string.Equals(match.Launcher, GameLauncherDisplay.ToDisplayName(candidate.Launcher), StringComparison.OrdinalIgnoreCase))
                    {
                        resolvedAgainstExisting++;
                    }

                    var mergedMappings = MergeMappings(ParseExecutableMappings(match), candidate.ExecutableMappings);
                    var primaryExe = mergedMappings.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath
                        ?? (string.IsNullOrWhiteSpace(match.ExecutablePath) ? candidate.PrimaryExecutablePath : match.ExecutablePath);

                    // Preserve user overrides (custom title, confirmed executable, profile, ignore flag, playtime).
                    var keepUserConfidence = match.IsUserCustomized &&
                        GameLauncherDisplay.ParseConfidence(match.DetectionConfidence) == GameDetectionConfidence.ManualConfirmed;

                    var updatedRecord = match with
                    {
                        Title = match.IsUserCustomized ? match.Title : candidate.Title,
                        ExecutablePath = primaryExe,
                        InstallDirectory = string.IsNullOrWhiteSpace(candidate.InstallDirectory) ? match.InstallDirectory : candidate.InstallDirectory,
                        DetectionSource = match.IsUserCustomized ? match.DetectionSource : candidate.DetectionSource,
                        DetectionConfidence = keepUserConfidence
                            ? match.DetectionConfidence
                            : GameLauncherDisplay.ToConfidenceLabel(candidate.Confidence),
                        ExternalAppId = match.ExternalAppId ?? candidate.ExternalAppId,
                        LaunchUri = match.LaunchUri ?? candidate.LaunchUri,
                        ExecutableMappingsJson = SerializeMappings(mergedMappings),
                        DiscoveryNotes = keepUserConfidence ? match.DiscoveryNotes : candidate.Notes,
                        UpdatedUtc = now,
                    };

                    var upsert = await _gameRepository.UpsertAsync(updatedRecord, cancellationToken).ConfigureAwait(false);
                    if (upsert.IsSuccess)
                    {
                        var idx = existingGames.FindIndex(g => g.Id == match.Id);
                        if (idx >= 0)
                        {
                            existingGames[idx] = updatedRecord;
                        }

                        updated++;
                    }
                }
            }

            var totalDuplicates = incomingDuplicates + resolvedAgainstExisting;
            var report = new GameDiscoveryScanReport(
                now,
                dedupedCandidates,
                allIssues,
                AddedCount: added,
                UpdatedCount: updated,
                DuplicatesResolvedCount: totalDuplicates);

            LastScanReport = report;
            GameLog.LibraryRefreshed(_logger, added, updated, totalDuplicates, allIssues.Count);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
            return report;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public async Task<OperationResult<PersistedGameRecord>> AddManualGameAsync(
        string title,
        string executablePath,
        string? installDirectory = null,
        GameLauncherType launcher = GameLauncherType.Manual,
        CancellationToken cancellationToken = default)
    {
        var validated = ValidateExecutablePath(executablePath);
        if (validated.IsFailure)
        {
            return OperationResult.Failure<PersistedGameRecord>(validated.Error!);
        }

        var normalizedExe = validated.Value!;
        var resolvedTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(normalizedExe)
            : title.Trim();
        var resolvedInstallDir = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(installDirectory)
            ?? Path.GetDirectoryName(normalizedExe)
            ?? string.Empty;

        var existingGames = await _gameRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var duplicate = existingGames.FirstOrDefault(g =>
            string.Equals(g.ExecutablePath, normalizedExe, StringComparison.OrdinalIgnoreCase) ||
            ParseExecutableMappings(g).Any(m => string.Equals(m.ExecutablePath, normalizedExe, StringComparison.OrdinalIgnoreCase)));

        var now = _clock.UtcNow;
        if (duplicate is not null)
        {
            var merged = MergeMappings(
                ParseExecutableMappings(duplicate),
                [new GameExecutableMapping(normalizedExe, IsPrimary: true, IsUserConfirmed: true, Label: "Manual primary")],
                preferIncomingPrimary: true);

            var updated = duplicate with
            {
                Title = resolvedTitle,
                ExecutablePath = normalizedExe,
                InstallDirectory = string.IsNullOrWhiteSpace(duplicate.InstallDirectory) ? resolvedInstallDir : duplicate.InstallDirectory,
                DetectionConfidence = GameLauncherDisplay.ToConfidenceLabel(GameDetectionConfidence.ManualConfirmed),
                ExecutableMappingsJson = SerializeMappings(merged),
                DiscoveryNotes = "Duplicate executable resolved and confirmed manually.",
                IsUserCustomized = true,
                UpdatedUtc = now,
            };

            var saved = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
            if (saved.IsSuccess)
            {
                LibraryChanged?.Invoke(this, EventArgs.Empty);
            }

            return saved;
        }

        var mappings = new List<GameExecutableMapping>
        {
            new(normalizedExe, IsPrimary: true, IsUserConfirmed: true, Label: "Manual primary"),
        };

        var record = new PersistedGameRecord(
            Id: $"manual-{Guid.NewGuid():N}",
            Title: resolvedTitle,
            Launcher: GameLauncherDisplay.ToDisplayName(launcher),
            ExecutablePath: normalizedExe,
            InstallDirectory: resolvedInstallDir,
            DetectionSource: "Manual Selection",
            DetectionConfidence: GameLauncherDisplay.ToConfidenceLabel(GameDetectionConfidence.ManualConfirmed),
            AssignedProfileId: null,
            IsIgnored: false,
            LastPlayedUtc: null,
            TotalPlaytimeMinutes: 0,
            UpdatedUtc: now,
            ExternalAppId: null,
            LaunchUri: null,
            ExecutableMappingsJson: SerializeMappings(mappings),
            DiscoveryNotes: "Added manually by user.",
            IsUserCustomized: true);

        var result = await _gameRepository.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<PersistedGameRecord>> AddManualFolderAsync(
        string title,
        string installDirectory,
        GameLauncherType launcher = GameLauncherType.Manual,
        CancellationToken cancellationToken = default)
    {
        var normalizedDir = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(installDirectory);
        if (normalizedDir is null || !Directory.Exists(normalizedDir))
        {
            return OperationResult.Failure<PersistedGameRecord>("FOLDER_NOT_FOUND", "Selected installation folder does not exist.");
        }

        var resolvedTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileName(normalizedDir)
            : title.Trim();

        var (mappings, confidence, note) = GamePathAndExecutableHelper.ScanInstallDirectoryExecutables(normalizedDir, resolvedTitle);
        var primaryExe = mappings.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath ?? string.Empty;

        var existingGames = await _gameRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var duplicate = existingGames.FirstOrDefault(g =>
            string.Equals(g.InstallDirectory, normalizedDir, StringComparison.OrdinalIgnoreCase));

        var now = _clock.UtcNow;
        if (duplicate is not null)
        {
            var merged = MergeMappings(ParseExecutableMappings(duplicate), mappings);
            var updated = duplicate with
            {
                Title = resolvedTitle,
                ExecutablePath = string.IsNullOrWhiteSpace(duplicate.ExecutablePath) ? primaryExe : duplicate.ExecutablePath,
                ExecutableMappingsJson = SerializeMappings(merged),
                DiscoveryNotes = note ?? duplicate.DiscoveryNotes,
                IsUserCustomized = true,
                UpdatedUtc = now,
            };

            var saved = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
            if (saved.IsSuccess)
            {
                LibraryChanged?.Invoke(this, EventArgs.Empty);
            }

            return saved;
        }

        var record = new PersistedGameRecord(
            Id: $"folder-{Guid.NewGuid():N}",
            Title: resolvedTitle,
            Launcher: GameLauncherDisplay.ToDisplayName(launcher),
            ExecutablePath: primaryExe,
            InstallDirectory: normalizedDir,
            DetectionSource: "Manual Folder Scan",
            DetectionConfidence: GameLauncherDisplay.ToConfidenceLabel(confidence),
            AssignedProfileId: null,
            IsIgnored: false,
            LastPlayedUtc: null,
            TotalPlaytimeMinutes: 0,
            UpdatedUtc: now,
            ExternalAppId: null,
            LaunchUri: null,
            ExecutableMappingsJson: SerializeMappings(mappings),
            DiscoveryNotes: note,
            IsUserCustomized: true);

        var result = await _gameRepository.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<PersistedGameRecord>> UpdateGameTitleAsync(
        string gameId,
        string newTitle,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_TITLE_EMPTY", "Game title cannot be empty.");
        }

        var existing = await _gameRepository.GetByIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_NOT_FOUND", "Game record was not found.");
        }

        var updated = existing with
        {
            Title = newTitle.Trim(),
            IsUserCustomized = true,
            UpdatedUtc = _clock.UtcNow,
        };

        var result = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<PersistedGameRecord>> AddExecutableMappingAsync(
        string gameId,
        string executablePath,
        bool makePrimary,
        CancellationToken cancellationToken = default)
    {
        var validated = ValidateExecutablePath(executablePath);
        if (validated.IsFailure)
        {
            return OperationResult.Failure<PersistedGameRecord>(validated.Error!);
        }

        var existing = await _gameRepository.GetByIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_NOT_FOUND", "Game record was not found.");
        }

        var normalizedExe = validated.Value!;
        var currentMappings = ParseExecutableMappings(existing);
        var incoming = new[]
        {
            new GameExecutableMapping(normalizedExe, IsPrimary: makePrimary || currentMappings.Count == 0, IsUserConfirmed: true, Label: makePrimary ? "User primary" : "Additional executable"),
        };

        var merged = MergeMappings(currentMappings, incoming, preferIncomingPrimary: makePrimary);
        var primaryExe = merged.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath ?? normalizedExe;

        var updated = existing with
        {
            ExecutablePath = primaryExe,
            DetectionConfidence = makePrimary
                ? GameLauncherDisplay.ToConfidenceLabel(GameDetectionConfidence.ManualConfirmed)
                : existing.DetectionConfidence,
            ExecutableMappingsJson = SerializeMappings(merged),
            DiscoveryNotes = makePrimary ? "Primary executable confirmed by user." : existing.DiscoveryNotes,
            IsUserCustomized = true,
            UpdatedUtc = _clock.UtcNow,
        };

        var result = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<PersistedGameRecord>> SetPrimaryExecutableAsync(
        string gameId,
        string executablePath,
        CancellationToken cancellationToken = default)
    {
        var existing = await _gameRepository.GetByIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_NOT_FOUND", "Game record was not found.");
        }

        var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(executablePath);
        if (normalized is null)
        {
            return OperationResult.Failure<PersistedGameRecord>("INVALID_EXE_PATH", "Executable path is invalid.");
        }

        var current = ParseExecutableMappings(existing).ToList();
        var found = false;
        for (var i = 0; i < current.Count; i++)
        {
            var isTarget = string.Equals(current[i].ExecutablePath, normalized, StringComparison.OrdinalIgnoreCase);
            if (isTarget)
            {
                found = true;
            }

            current[i] = current[i] with
            {
                IsPrimary = isTarget,
                IsUserConfirmed = isTarget || current[i].IsUserConfirmed,
            };
        }

        if (!found)
        {
            current.Insert(0, new GameExecutableMapping(normalized, IsPrimary: true, IsUserConfirmed: true, Label: "User primary"));
        }

        var updated = existing with
        {
            ExecutablePath = normalized,
            DetectionConfidence = GameLauncherDisplay.ToConfidenceLabel(GameDetectionConfidence.ManualConfirmed),
            ExecutableMappingsJson = SerializeMappings(current),
            DiscoveryNotes = "Executable association confirmed by user.",
            IsUserCustomized = true,
            UpdatedUtc = _clock.UtcNow,
        };

        var result = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<PersistedGameRecord>> RemoveExecutableMappingAsync(
        string gameId,
        string executablePath,
        CancellationToken cancellationToken = default)
    {
        var existing = await _gameRepository.GetByIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_NOT_FOUND", "Game record was not found.");
        }

        var remaining = ParseExecutableMappings(existing)
            .Where(m => !string.Equals(m.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count > 0 && !remaining.Any(m => m.IsPrimary))
        {
            remaining[0] = remaining[0] with { IsPrimary = true };
        }

        var updated = existing with
        {
            ExecutablePath = remaining.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath ?? string.Empty,
            ExecutableMappingsJson = SerializeMappings(remaining),
            IsUserCustomized = true,
            UpdatedUtc = _clock.UtcNow,
        };

        var result = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<PersistedGameRecord>> SetIgnoredAsync(
        string gameId,
        bool isIgnored,
        CancellationToken cancellationToken = default)
    {
        var existing = await _gameRepository.GetByIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return OperationResult.Failure<PersistedGameRecord>("GAME_NOT_FOUND", "Game record was not found.");
        }

        var updated = existing with
        {
            IsIgnored = isIgnored,
            IsUserCustomized = true,
            UpdatedUtc = _clock.UtcNow,
        };

        var result = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<bool>> RemoveGameAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        var result = await _gameRepository.DeleteAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess && result.Value)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public IReadOnlyList<GameExecutableMapping> ParseExecutableMappings(PersistedGameRecord game)
    {
        ArgumentNullException.ThrowIfNull(game);
        List<GameExecutableMapping>? parsed = null;
        if (!string.IsNullOrWhiteSpace(game.ExecutableMappingsJson))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<List<GameExecutableMapping>>(game.ExecutableMappingsJson, JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }
        }

        var list = parsed is { Count: > 0 } ? parsed : [];
        if (list.Count == 0 && !string.IsNullOrWhiteSpace(game.ExecutablePath))
        {
            var isManual = GameLauncherDisplay.ParseConfidence(game.DetectionConfidence) == GameDetectionConfidence.ManualConfirmed;
            return [new GameExecutableMapping(game.ExecutablePath, IsPrimary: true, IsUserConfirmed: isManual, Label: "Primary")];
        }

        return list;
    }

    public void Dispose()
    {
        _refreshGate.Dispose();
    }

    private static OperationResult<string> ValidateExecutablePath(string executablePath)
    {
        var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(executablePath);
        if (normalized is null)
        {
            return OperationResult.Failure<string>("INVALID_EXE_PATH", "Executable path is invalid.");
        }

        if (!normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<string>("NOT_AN_EXECUTABLE", "Only local Windows executable (.exe) files can be registered.");
        }

        if (GamePathAndExecutableHelper.IsProtectedSystemDirectory(normalized))
        {
            return OperationResult.Failure<string>("PROTECTED_SYSTEM_PATH", "Windows system directory executables cannot be added as games.");
        }

        if (!File.Exists(normalized))
        {
            return OperationResult.Failure<string>("EXE_NOT_FOUND", $"Executable file was not found on disk: {normalized}");
        }

        return OperationResult.Success(normalized);
    }

    private static (List<DiscoveredGameCandidate> Candidates, int DuplicatesResolved) DeduplicateCandidates(
        List<DiscoveredGameCandidate> incoming,
        List<DiscoveryIssue> issues)
    {
        var result = new List<DiscoveredGameCandidate>();
        var duplicates = 0;

        foreach (var cand in incoming)
        {
            var existingIdx = result.FindIndex(existing =>
                (!string.IsNullOrWhiteSpace(cand.ExternalAppId) &&
                 existing.Launcher == cand.Launcher &&
                 string.Equals(existing.ExternalAppId, cand.ExternalAppId, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(cand.InstallDirectory) &&
                 string.Equals(existing.InstallDirectory, cand.InstallDirectory, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(cand.PrimaryExecutablePath) &&
                 string.Equals(existing.PrimaryExecutablePath, cand.PrimaryExecutablePath, StringComparison.OrdinalIgnoreCase)));

            if (existingIdx < 0)
            {
                result.Add(cand);
                continue;
            }

            duplicates++;
            var existing = result[existingIdx];
            var mergedMappings = MergeMappings(existing.ExecutableMappings, cand.ExecutableMappings);
            var preferIncoming = ConfidenceRank(cand.Confidence) > ConfidenceRank(existing.Confidence);
            var primary = preferIncoming ? cand : existing;
            var secondary = preferIncoming ? existing : cand;

            result[existingIdx] = primary with
            {
                ExecutableMappings = mergedMappings,
                PrimaryExecutablePath = mergedMappings.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath ?? primary.PrimaryExecutablePath,
                Notes = AppendNote(primary.Notes, $"Merged duplicate discovery from {secondary.DetectionSource}."),
            };

            issues.Add(new DiscoveryIssue(
                "DuplicateResolver",
                primary.InstallDirectory,
                DiscoveryIssueSeverity.Information,
                "DUPLICATE_MERGED",
                $"Merged duplicate entries for '{primary.Title}' ({primary.DetectionSource} + {secondary.DetectionSource})."));
        }

        return (result, duplicates);
    }

    private PersistedGameRecord? FindMatchingExistingGame(List<PersistedGameRecord> existingGames, DiscoveredGameCandidate candidate)
    {
        var launcherName = GameLauncherDisplay.ToDisplayName(candidate.Launcher);

        // 1. Exact launcher + external AppID match.
        if (!string.IsNullOrWhiteSpace(candidate.ExternalAppId))
        {
            var byAppId = existingGames.FirstOrDefault(g =>
                string.Equals(g.Launcher, launcherName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(g.ExternalAppId, candidate.ExternalAppId, StringComparison.OrdinalIgnoreCase));
            if (byAppId is not null)
            {
                return byAppId;
            }
        }

        // 2. Exact normalized InstallDirectory match.
        if (!string.IsNullOrWhiteSpace(candidate.InstallDirectory))
        {
            var byDir = existingGames.FirstOrDefault(g =>
                string.Equals(g.InstallDirectory, candidate.InstallDirectory, StringComparison.OrdinalIgnoreCase));
            if (byDir is not null)
            {
                return byDir;
            }
        }

        // 3. Exact PrimaryExecutablePath match across existing mappings.
        if (!string.IsNullOrWhiteSpace(candidate.PrimaryExecutablePath))
        {
            var byExe = existingGames.FirstOrDefault(g =>
                string.Equals(g.ExecutablePath, candidate.PrimaryExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                ParseExecutableMappings(g).Any(m => string.Equals(m.ExecutablePath, candidate.PrimaryExecutablePath, StringComparison.OrdinalIgnoreCase)));
            if (byExe is not null)
            {
                return byExe;
            }
        }

        return null;
    }

    private static List<GameExecutableMapping> MergeMappings(
        IReadOnlyList<GameExecutableMapping> existing,
        IReadOnlyList<GameExecutableMapping> incoming,
        bool preferIncomingPrimary = false)
    {
        var map = new Dictionary<string, GameExecutableMapping>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in existing)
        {
            map[item.ExecutablePath] = item;
        }

        foreach (var item in incoming)
        {
            if (map.TryGetValue(item.ExecutablePath, out var cur))
            {
                map[item.ExecutablePath] = cur with
                {
                    IsPrimary = preferIncomingPrimary ? item.IsPrimary : (cur.IsPrimary || item.IsPrimary),
                    IsUserConfirmed = cur.IsUserConfirmed || item.IsUserConfirmed,
                    Label = cur.IsUserConfirmed ? cur.Label : (item.Label ?? cur.Label),
                };
            }
            else
            {
                map[item.ExecutablePath] = item with { IsPrimary = preferIncomingPrimary && item.IsPrimary };
            }
        }

        var list = map.Values.ToList();
        if (preferIncomingPrimary)
        {
            var incomingPrimaryPath = incoming.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath;
            if (!string.IsNullOrWhiteSpace(incomingPrimaryPath))
            {
                for (var i = 0; i < list.Count; i++)
                {
                    list[i] = list[i] with { IsPrimary = string.Equals(list[i].ExecutablePath, incomingPrimaryPath, StringComparison.OrdinalIgnoreCase) };
                }
            }
        }
        else
        {
            // Keep exactly one primary executable (preferring user-confirmed).
            var chosenPrimary = list.FirstOrDefault(m => m.IsPrimary && m.IsUserConfirmed)
                ?? list.FirstOrDefault(m => m.IsPrimary)
                ?? list.FirstOrDefault();

            if (chosenPrimary is not null)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    list[i] = list[i] with { IsPrimary = string.Equals(list[i].ExecutablePath, chosenPrimary.ExecutablePath, StringComparison.OrdinalIgnoreCase) };
                }
            }
        }

        return list;
    }

    private static int ConfidenceRank(GameDetectionConfidence c) => c switch
    {
        GameDetectionConfidence.ManualConfirmed => 5,
        GameDetectionConfidence.High => 4,
        GameDetectionConfidence.Medium => 3,
        GameDetectionConfidence.Ambiguous => 2,
        _ => 1,
    };

    private static string CreateStableGameId(DiscoveredGameCandidate candidate) =>
        !string.IsNullOrWhiteSpace(candidate.ExternalAppId)
            ? $"{candidate.Launcher.ToString().ToLowerInvariant()}-{candidate.ExternalAppId}"
            : $"{candidate.Launcher.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}";

    private static bool IsAdapterEnabled(GameLauncherType type, AppOptions options) => type switch
    {
        GameLauncherType.Steam => options.EnableSteamDiscovery,
        GameLauncherType.EpicGames => options.EnableEpicDiscovery,
        GameLauncherType.Gog => options.EnableGogDiscovery,
        _ => true,
    };

    private static IReadOnlyList<string> GetCustomFoldersFor(GameLauncherType type, AppOptions options) => type switch
    {
        GameLauncherType.Steam => options.CustomSteamFolders,
        GameLauncherType.EpicGames => options.CustomEpicManifestFolders,
        GameLauncherType.Gog => options.CustomGogFolders,
        _ => [],
    };

    private static string SerializeMappings(IReadOnlyList<GameExecutableMapping> mappings) =>
        JsonSerializer.Serialize(mappings, JsonOptions);

    private static string AppendNote(string? existing, string extra) =>
        string.IsNullOrWhiteSpace(existing) ? extra : $"{existing} {extra}";
}
