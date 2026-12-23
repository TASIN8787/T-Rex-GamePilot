using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Games;

/// <summary>
/// Coordinated low-overhead process association service.
/// Tracks verified running library games, handles launcher-to-game child process transitions,
/// tolerates elevated/access-denied processes without memory access, flags ambiguous filename matches,
/// and disposes cleanly with zero lingering timers.
/// </summary>
public sealed class GameProcessMonitorService : IGameProcessMonitorService, IDisposable
{
    private readonly IProcessEnumerator _enumerator;
    private readonly IGameLibraryService _libraryService;
    private readonly ISystemClock _clock;
    private readonly ILogger<GameProcessMonitorService> _logger;
    private readonly TimeSpan _pollInterval;
    private readonly int _handoffGraceCycles;

    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _cacheSync = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private ActiveGameSessionState? _activeGame;
    private List<PersistedGameRecord>? _cachedActiveGames;
    private Dictionary<string, IReadOnlyList<GameExecutableMapping>>? _cachedMappings;
    private int _consecutiveMissedPolls;
    private bool _disposed;

    public GameProcessMonitorService(
        IProcessEnumerator enumerator,
        IGameLibraryService libraryService,
        ISystemClock clock,
        ILogger<GameProcessMonitorService> logger,
        TimeSpan? pollInterval = null,
        int handoffGraceCycles = 1)
    {
        _enumerator = enumerator ?? throw new ArgumentNullException(nameof(enumerator));
        _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pollInterval = pollInterval is { TotalMilliseconds: >= 100 } ? pollInterval.Value : TimeSpan.FromMilliseconds(2_500);
        _handoffGraceCycles = Math.Clamp(handoffGraceCycles, 0, 5);
        _libraryService.LibraryChanged += OnLibraryChanged;
    }

    public bool IsRunning => _loopTask is { IsCompleted: false };

    public ActiveGameSessionState? ActiveGame => Volatile.Read(ref _activeGame);

    public event EventHandler<ActiveGameSessionState?>? ActiveGameChanged;

    public event EventHandler<bool>? MonitoringStateChanged;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                return;
            }

            _loopCts = new CancellationTokenSource();
            var loopToken = _loopCts.Token;

            await PollOnceAsync(cancellationToken).ConfigureAwait(false);
            _loopTask = Task.Run(() => RunLoopAsync(loopToken), CancellationToken.None);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        MonitoringStateChanged?.Invoke(this, true);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopLoopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        MonitoringStateChanged?.Invoke(this, false);
    }

    public async Task<ActiveGameSessionState?> PollOnceAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _pollGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (activeCandidates, cachedMappings) = await GetCachedActiveCandidatesAsync(cancellationToken).ConfigureAwait(false);

            if (activeCandidates.Count == 0)
            {
                _consecutiveMissedPolls = 0;
                SetActiveGame(null);
                return null;
            }

            var processes = await Task.Run(_enumerator.EnumerateProcesses, cancellationToken).ConfigureAwait(false);
            var now = _clock.UtcNow;
            var current = ActiveGame;

            var nextMatch = EvaluateRunningProcesses(activeCandidates, cachedMappings, processes, current, now);
            if (nextMatch is not null)
            {
                _consecutiveMissedPolls = 0;
                SetActiveGame(nextMatch);
                return nextMatch;
            }

            // Allow a brief grace cycle for launcher -> child game process handoff when a tracked game exits.
            if (current is not null && !current.IsAmbiguous && _consecutiveMissedPolls < _handoffGraceCycles)
            {
                _consecutiveMissedPolls++;
                return current;
            }

            _consecutiveMissedPolls = 0;
            SetActiveGame(null);
            return null;
        }
        finally
        {
            _pollGate.Release();
        }
    }

    public async Task<OperationResult<bool>> ConfirmAmbiguousAssociationAsync(
        string gameId,
        string? executablePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var current = ActiveGame;
        var allGames = await _libraryService.GetAllGamesAsync(cancellationToken).ConfigureAwait(false);
        var target = allGames.FirstOrDefault(g => string.Equals(g.Id, gameId, StringComparison.Ordinal));
        if (target is null)
        {
            return OperationResult.Failure<bool>("GAME_NOT_FOUND", "Selected game could not be found in library.");
        }

        var pathToConfirm = executablePath ?? current?.ExecutablePath;
        if (!string.IsNullOrWhiteSpace(pathToConfirm) && File.Exists(pathToConfirm))
        {
            await _libraryService.SetPrimaryExecutableAsync(gameId, pathToConfirm, cancellationToken).ConfigureAwait(false);
        }

        if (current is not null)
        {
            var resolved = current with
            {
                GameId = target.Id,
                GameTitle = target.Title,
                MatchConfidence = GameDetectionConfidence.ManualConfirmed,
                IsAmbiguous = false,
                CandidateGameIds = [target.Id],
                TransitionNote = "Association confirmed by user.",
            };
            SetActiveGame(resolved);
        }

        return OperationResult.Success(true);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await StopLoopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        _libraryService.LibraryChanged -= OnLibraryChanged;
        _pollGate.Dispose();
        _lifecycleGate.Dispose();
    }

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        lock (_cacheSync)
        {
            _cachedActiveGames = null;
            _cachedMappings = null;
        }
    }

    private async Task<(List<PersistedGameRecord> ActiveCandidates, Dictionary<string, IReadOnlyList<GameExecutableMapping>> Mappings)> GetCachedActiveCandidatesAsync(
        CancellationToken cancellationToken)
    {
        lock (_cacheSync)
        {
            if (_cachedActiveGames is not null && _cachedMappings is not null)
            {
                return (_cachedActiveGames, _cachedMappings);
            }
        }

        var allGames = await _libraryService.GetAllGamesAsync(cancellationToken).ConfigureAwait(false);
        var active = allGames.Where(g => !g.IsIgnored).ToList();
        var mappings = new Dictionary<string, IReadOnlyList<GameExecutableMapping>>(active.Count, StringComparer.Ordinal);
        foreach (var game in active)
        {
            mappings[game.Id] = _libraryService.ParseExecutableMappings(game);
        }

        lock (_cacheSync)
        {
            _cachedActiveGames = active;
            _cachedMappings = mappings;
        }

        return (active, mappings);
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static ActiveGameSessionState? EvaluateRunningProcesses(
        List<PersistedGameRecord> libraryGames,
        Dictionary<string, IReadOnlyList<GameExecutableMapping>> gameMappings,
        IReadOnlyList<RunningProcessSnapshot> processes,
        ActiveGameSessionState? current,
        DateTimeOffset now)
    {
        // 1. Check for launcher-to-child process transition for the currently active game first.
        if (current is { GameId: not null, IsAmbiguous: false })
        {
            var currentGame = libraryGames.FirstOrDefault(g => g.Id == current.GameId);
            if (currentGame is not null)
            {
                var childInInstallDir = processes.FirstOrDefault(p =>
                    p.ParentProcessId == current.ProcessId &&
                    p.ProcessId != current.ProcessId &&
                    !string.IsNullOrWhiteSpace(p.ImagePath) &&
                    GamePathAndExecutableHelper.IsPathInsideDirectory(p.ImagePath, currentGame.InstallDirectory) &&
                    !GamePathAndExecutableHelper.IsLikelyUtilityExecutable(p.ImagePath));

                if (childInInstallDir is not null)
                {
                    return current with
                    {
                        ProcessId = childInInstallDir.ProcessId,
                        ProcessName = childInInstallDir.ProcessName,
                        ExecutablePath = childInInstallDir.ImagePath,
                        MatchConfidence = GameDetectionConfidence.High,
                        TransitionNote = $"Transitioned from {current.ProcessName} (PID {current.ProcessId}) to child process {childInInstallDir.ProcessName} (PID {childInInstallDir.ProcessId}).",
                    };
                }

                // If the exact currently tracked PID is still running, keep it unless a more specific mapped game process replaced it.
                var samePid = processes.FirstOrDefault(p => p.ProcessId == current.ProcessId &&
                    string.Equals(p.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase));
                if (samePid is not null)
                {
                    return current;
                }

                // Tracked launcher PID exited — check if another process inside the same install directory took over!
                var handoffInInstallDir = processes.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(p.ImagePath) &&
                    GamePathAndExecutableHelper.IsPathInsideDirectory(p.ImagePath, currentGame.InstallDirectory) &&
                    !GamePathAndExecutableHelper.IsLikelyUtilityExecutable(p.ImagePath));

                if (handoffInInstallDir is not null)
                {
                    return current with
                    {
                        ProcessId = handoffInInstallDir.ProcessId,
                        ProcessName = handoffInInstallDir.ProcessName,
                        ExecutablePath = handoffInInstallDir.ImagePath,
                        MatchConfidence = GameDetectionConfidence.High,
                        TransitionNote = $"Launcher-to-game handoff: {current.ProcessName} exited; continuing session on {handoffInInstallDir.ProcessName}.",
                    };
                }
            }
        }

        // 2. Exact full-path match across all mapped executables (highest priority & zero false positives).
        foreach (var proc in processes)
        {
            if (string.IsNullOrWhiteSpace(proc.ImagePath))
            {
                continue;
            }

            var exactMatches = libraryGames
                .Where(g => gameMappings[g.Id].Any(m =>
                    string.Equals(m.ExecutablePath, proc.ImagePath, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (exactMatches.Count == 1)
            {
                var matchedGame = exactMatches[0];
                var mapping = gameMappings[matchedGame.Id].First(m =>
                    string.Equals(m.ExecutablePath, proc.ImagePath, StringComparison.OrdinalIgnoreCase));

                // If a child process from the same install directory is already running under this launcher, prefer the child game binary.
                var childProcess = processes.FirstOrDefault(c =>
                    c.ParentProcessId == proc.ProcessId &&
                    !string.IsNullOrWhiteSpace(c.ImagePath) &&
                    GamePathAndExecutableHelper.IsPathInsideDirectory(c.ImagePath, matchedGame.InstallDirectory) &&
                    !GamePathAndExecutableHelper.IsLikelyUtilityExecutable(c.ImagePath));

                var effectiveProc = childProcess ?? proc;
                var transitionNote = childProcess is not null
                    ? $"Followed child process {childProcess.ProcessName} spawned by {proc.ProcessName}."
                    : null;

                return new ActiveGameSessionState(
                    GameId: matchedGame.Id,
                    GameTitle: matchedGame.Title,
                    ProcessId: effectiveProc.ProcessId,
                    ProcessName: effectiveProc.ProcessName,
                    ExecutablePath: effectiveProc.ImagePath,
                    MatchConfidence: mapping.IsUserConfirmed ? GameDetectionConfidence.ManualConfirmed : GameDetectionConfidence.High,
                    IsAmbiguous: false,
                    CandidateGameIds: [matchedGame.Id],
                    StartedUtc: current?.GameId == matchedGame.Id ? current.StartedUtc : now,
                    TransitionNote: transitionNote);
            }

            if (exactMatches.Count > 1)
            {
                return new ActiveGameSessionState(
                    GameId: null,
                    GameTitle: null,
                    ProcessId: proc.ProcessId,
                    ProcessName: proc.ProcessName,
                    ExecutablePath: proc.ImagePath,
                    MatchConfidence: GameDetectionConfidence.Ambiguous,
                    IsAmbiguous: true,
                    CandidateGameIds: exactMatches.Select(g => g.Id).ToList(),
                    StartedUtc: current?.ProcessId == proc.ProcessId ? current.StartedUtc : now,
                    TransitionNote: $"Process '{proc.ProcessName}' matched {exactMatches.Count} library games; select the right game to confirm.");
            }
        }

        // 3. Install-directory containment match (catches alternate binaries like DX12/Shipping exes inside known game folder).
        foreach (var proc in processes)
        {
            if (string.IsNullOrWhiteSpace(proc.ImagePath) ||
                GamePathAndExecutableHelper.IsLikelyUtilityExecutable(proc.ImagePath) ||
                GamePathAndExecutableHelper.IsGenericLauncherOrSystemName(proc.ProcessName))
            {
                continue;
            }

            var dirMatches = libraryGames
                .Where(g => !string.IsNullOrWhiteSpace(g.InstallDirectory) &&
                            GamePathAndExecutableHelper.IsPathInsideDirectory(proc.ImagePath, g.InstallDirectory))
                .ToList();

            if (dirMatches.Count == 1)
            {
                var matchedGame = dirMatches[0];
                return new ActiveGameSessionState(
                    GameId: matchedGame.Id,
                    GameTitle: matchedGame.Title,
                    ProcessId: proc.ProcessId,
                    ProcessName: proc.ProcessName,
                    ExecutablePath: proc.ImagePath,
                    MatchConfidence: GameDetectionConfidence.Medium,
                    IsAmbiguous: false,
                    CandidateGameIds: [matchedGame.Id],
                    StartedUtc: current?.GameId == matchedGame.Id ? current.StartedUtc : now,
                    TransitionNote: $"Matched executable inside '{matchedGame.Title}' install directory.");
            }
        }

        // 4. Elevated / access-restricted filename-only fallback (strictly excludes generic launcher/OS names).
        foreach (var proc in processes)
        {
            if (!proc.IsAccessRestricted ||
                !string.IsNullOrWhiteSpace(proc.ImagePath) ||
                GamePathAndExecutableHelper.IsGenericLauncherOrSystemName(proc.ProcessName) ||
                GamePathAndExecutableHelper.IsLikelyUtilityExecutable(proc.ProcessName))
            {
                continue;
            }

            var nameMatches = libraryGames
                .Where(g => gameMappings[g.Id].Any(m =>
                    string.Equals(Path.GetFileName(m.ExecutablePath), proc.ProcessName, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (nameMatches.Count == 1)
            {
                var matchedGame = nameMatches[0];
                return new ActiveGameSessionState(
                    GameId: matchedGame.Id,
                    GameTitle: matchedGame.Title,
                    ProcessId: proc.ProcessId,
                    ProcessName: proc.ProcessName,
                    ExecutablePath: null,
                    MatchConfidence: GameDetectionConfidence.Medium,
                    IsAmbiguous: false,
                    CandidateGameIds: [matchedGame.Id],
                    StartedUtc: current?.GameId == matchedGame.Id ? current.StartedUtc : now,
                    TransitionNote: "Matched by executable name (full path restricted for elevated/protected process).");
            }

            if (nameMatches.Count > 1)
            {
                return new ActiveGameSessionState(
                    GameId: null,
                    GameTitle: null,
                    ProcessId: proc.ProcessId,
                    ProcessName: proc.ProcessName,
                    ExecutablePath: null,
                    MatchConfidence: GameDetectionConfidence.Ambiguous,
                    IsAmbiguous: true,
                    CandidateGameIds: nameMatches.Select(g => g.Id).ToList(),
                    StartedUtc: current?.ProcessId == proc.ProcessId ? current.StartedUtc : now,
                    TransitionNote: $"Elevated process '{proc.ProcessName}' matches {nameMatches.Count} games; confirm which game is active.");
            }
        }

        return null;
    }

    private void SetActiveGame(ActiveGameSessionState? next)
    {
        var previous = Volatile.Read(ref _activeGame);
        if (Equals(previous, next))
        {
            return;
        }

        Volatile.Write(ref _activeGame, next);
        if (next is not null && _logger.IsEnabled(LogLevel.Information))
        {
            GameLog.ActiveGameChanged(_logger, next.GameTitle ?? next.ProcessName, next.ProcessId, next.IsAmbiguous);
        }

        ActiveGameChanged?.Invoke(this, next);
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await PollOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Isolate transient enumeration or SQLite lock errors so background detection never dies silently.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private async Task StopLoopCoreAsync()
    {
        if (_loopCts is not null)
        {
            await _loopCts.CancelAsync().ConfigureAwait(false);
            if (_loopTask is not null)
            {
                try
                {
                    await _loopTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal cancellation.
                }
            }

            _loopCts.Dispose();
            _loopCts = null;
            _loopTask = null;
        }
    }
}
