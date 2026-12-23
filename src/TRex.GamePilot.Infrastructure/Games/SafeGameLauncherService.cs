using System.Diagnostics;
using System.Text.RegularExpressions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Games;

/// <summary>
/// Safe local game launch hand-off service.
/// Uses strict allowlisted launcher URIs (via IUriLaunchHandler) or verified local .exe binaries
/// launched directly with UseShellExecute = false (zero shell injection, zero DRM bypass).
/// </summary>
public sealed partial class SafeGameLauncherService : IGameLauncherService
{
    private readonly IGameRepository _gameRepository;
    private readonly ISystemClock _clock;
    private readonly IUriLaunchHandler? _uriLaunchHandler;

    public SafeGameLauncherService(
        IGameRepository gameRepository,
        ISystemClock clock,
        IUriLaunchHandler? uriLaunchHandler = null)
    {
        _gameRepository = gameRepository ?? throw new ArgumentNullException(nameof(gameRepository));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _uriLaunchHandler = uriLaunchHandler;
    }

    public async Task<OperationResult<bool>> LaunchGameAsync(
        PersistedGameRecord game,
        bool preferLauncherUri = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(game);

        // 1. Prefer safe protocol hand-off for Steam / Epic games so DRM and cloud saves work cleanly.
        if (preferLauncherUri &&
            !string.IsNullOrWhiteSpace(game.LaunchUri) &&
            IsAllowedLauncherUri(game.LaunchUri) &&
            _uriLaunchHandler is not null &&
            Uri.TryCreate(game.LaunchUri, UriKind.Absolute, out var validatedUri))
        {
            var uriResult = await _uriLaunchHandler.LaunchUriAsync(validatedUri, cancellationToken).ConfigureAwait(false);
            if (uriResult.IsSuccess && uriResult.Value)
            {
                await RecordLastPlayedAsync(game, cancellationToken).ConfigureAwait(false);
                return OperationResult.Success(true);
            }
        }

        // 2. Fallback / Manual / GOG direct launch of a verified local executable (UseShellExecute = false).
        var normalizedExe = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(game.ExecutablePath);
        if (normalizedExe is null || !normalizedExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<bool>(
                "LAUNCH_NO_EXECUTABLE",
                "No valid local executable (.exe) is mapped for this game. Set or browse the primary executable in Game Details.");
        }

        if (!Storage.LocalFileSecurityHelper.IsSafeLocalFilePath(normalizedExe, requireFixedDrive: false, rejectProtectedSystemPaths: true))
        {
            return OperationResult.Failure<bool>(
                "LAUNCH_BLOCKED_SYSTEM_PATH",
                "Refused to launch an executable from a network share, symlink, or protected Windows system directory.");
        }

        if (!File.Exists(normalizedExe))
        {
            return OperationResult.Failure<bool>(
                "LAUNCH_EXE_MISSING",
                $"Mapped executable was not found on disk: {normalizedExe}");
        }

        var workingDir = !string.IsNullOrWhiteSpace(game.InstallDirectory) && Directory.Exists(game.InstallDirectory)
            ? game.InstallDirectory
            : Path.GetDirectoryName(normalizedExe) ?? string.Empty;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = normalizedExe,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
            };

            using var started = Process.Start(startInfo);
            if (started is null)
            {
                return OperationResult.Failure<bool>("LAUNCH_FAILED", "Operating system did not start the game executable.");
            }

            await RecordLastPlayedAsync(game, cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(true);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return OperationResult.Failure<bool>("LAUNCH_ERROR", $"Unable to launch '{game.Title}': {ex.Message}");
        }
    }

    public static bool IsAllowedLauncherUri(string? rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return false;
        }

        return SteamRunGameUriRegex().IsMatch(rawUri) || EpicLaunchUriRegex().IsMatch(rawUri);
    }

    private async Task RecordLastPlayedAsync(PersistedGameRecord game, CancellationToken cancellationToken)
    {
        var updated = game with
        {
            LastPlayedUtc = _clock.UtcNow,
            UpdatedUtc = _clock.UtcNow,
        };
        await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex("^steam://rungameid/[0-9]+$", RegexOptions.IgnoreCase)]
    private static partial Regex SteamRunGameUriRegex();

    [GeneratedRegex("^com\\.epicgames\\.launcher://apps/[A-Za-z0-9._-]+\\?action=launch&silent=true$", RegexOptions.IgnoreCase)]
    private static partial Regex EpicLaunchUriRegex();
}
