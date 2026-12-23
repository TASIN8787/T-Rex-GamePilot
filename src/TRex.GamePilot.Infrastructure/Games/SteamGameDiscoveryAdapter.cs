using System.Text.RegularExpressions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Games;

namespace TRex.GamePilot.Infrastructure.Games;

/// <summary>
/// Read-only local Steam game discovery adapter using libraryfolders.vdf and appmanifest_*.acf.
/// Never reads Steam credentials, cookies, or login tokens.
/// </summary>
public sealed partial class SteamGameDiscoveryAdapter : IGameDiscoveryAdapter
{
    private const long MaxManifestBytes = 1_048_576;
    private static readonly HashSet<string> ExcludedUtilityAppIds = new(StringComparer.Ordinal)
    {
        "228980", // Steamworks Common Redistributables
    };

    private readonly IReadOnlyRegistryLookup _registry;
    private readonly ISystemClock _clock;

    public SteamGameDiscoveryAdapter(IReadOnlyRegistryLookup registry, ISystemClock clock)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public string AdapterName => "Steam Local Manifests";

    public GameLauncherType LauncherType => GameLauncherType.Steam;

    public Task<GameDiscoveryScanReport> DiscoverAsync(
        GameDiscoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => DiscoverCore(request, cancellationToken), cancellationToken);
    }

    private GameDiscoveryScanReport DiscoverCore(GameDiscoveryRequest request, CancellationToken cancellationToken)
    {
        var candidates = new List<DiscoveredGameCandidate>();
        var issues = new List<DiscoveryIssue>();
        var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Add user-configured custom Steam roots / library folders.
        foreach (var rawFolder in request.CustomFolders)
        {
            var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(rawFolder);
            if (normalized is null)
            {
                issues.Add(new DiscoveryIssue(AdapterName, rawFolder, DiscoveryIssueSeverity.Warning, "INVALID_PATH", "Configured Steam folder path is invalid."));
                continue;
            }

            if (!Directory.Exists(normalized))
            {
                issues.Add(new DiscoveryIssue(AdapterName, normalized, DiscoveryIssueSeverity.Warning, "FOLDER_MISSING", "Configured Steam library folder does not exist."));
                continue;
            }

            AddSteamRootAndLinkedLibraries(normalized, libraryRoots, issues);
        }

        // 2. Add default Steam install paths from Registry (read-only) & Program Files (x86).
        if (request.IncludeDefaultLocations)
        {
            var defaultRoots = new List<string?>
            {
                _registry.ReadStringValue(RegistryHiveRoot.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                _registry.ReadStringValue(RegistryHiveRoot.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
            };

            foreach (var raw in defaultRoots)
            {
                var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(raw);
                if (normalized is not null && Directory.Exists(normalized))
                {
                    AddSteamRootAndLinkedLibraries(normalized, libraryRoots, issues);
                }
            }
        }

        // 3. Scan steamapps/appmanifest_*.acf inside every discovered library root.
        var seenAppIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var libraryRoot in libraryRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var steamAppsDir = ResolveSteamAppsDir(libraryRoot);
            if (steamAppsDir is null || !Directory.Exists(steamAppsDir))
            {
                continue;
            }

            IEnumerable<string> manifestFiles;
            try
            {
                manifestFiles = Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf", SearchOption.TopDirectoryOnly);
            }
            catch (UnauthorizedAccessException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, steamAppsDir, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading Steam folder: {ex.Message}"));
                continue;
            }
            catch (IOException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, steamAppsDir, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Unable to scan Steam folder: {ex.Message}"));
                continue;
            }

            foreach (var manifestPath in manifestFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TryParseAppManifest(manifestPath, steamAppsDir, seenAppIds, candidates, issues);
            }
        }

        return new GameDiscoveryScanReport(_clock.UtcNow, candidates, issues);
    }

    private void AddSteamRootAndLinkedLibraries(string folder, HashSet<string> libraryRoots, List<DiscoveryIssue> issues)
    {
        libraryRoots.Add(folder);

        var vdfCandidates = new[]
        {
            Path.Combine(folder, "steamapps", "libraryfolders.vdf"),
            Path.Combine(folder, "config", "libraryfolders.vdf"),
            Path.Combine(folder, "libraryfolders.vdf"),
        };

        foreach (var vdfPath in vdfCandidates)
        {
            if (!File.Exists(vdfPath))
            {
                continue;
            }

            try
            {
                if (new FileInfo(vdfPath).Length > MaxManifestBytes)
                {
                    issues.Add(new DiscoveryIssue(AdapterName, vdfPath, DiscoveryIssueSeverity.Warning, "MANIFEST_TOO_LARGE", "Skipped oversized libraryfolders.vdf file."));
                    continue;
                }

                var raw = File.ReadAllText(vdfPath);
                var parsed = VdfKeyValueParser.Parse(raw);
                if (parsed.IsFailure)
                {
                    issues.Add(new DiscoveryIssue(AdapterName, vdfPath, DiscoveryIssueSeverity.Warning, "MALFORMED_VDF", parsed.Error?.Message ?? "Malformed libraryfolders.vdf."));
                    continue;
                }

                var rootBlock = parsed.Value!.GetChild("libraryfolders") ?? parsed.Value!;
                foreach (var entry in rootBlock.Children.Values)
                {
                    var libPath = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(entry.GetString("path"));
                    if (libPath is null)
                    {
                        continue;
                    }

                    if (Directory.Exists(libPath))
                    {
                        libraryRoots.Add(libPath);
                    }
                    else
                    {
                        issues.Add(new DiscoveryIssue(AdapterName, libPath, DiscoveryIssueSeverity.Information, "LIBRARY_FOLDER_MISSING", "Steam library folder referenced in libraryfolders.vdf is not mounted or missing."));
                    }
                }

                // Support legacy libraryfolders.vdf entries where numeric keys map directly to paths.
                foreach (var kv in rootBlock.Values)
                {
                    if (!DigitsOnlyRegex().IsMatch(kv.Key))
                    {
                        continue;
                    }

                    var libPath = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(kv.Value);
                    if (libPath is not null && Directory.Exists(libPath))
                    {
                        libraryRoots.Add(libPath);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, vdfPath, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading libraryfolders.vdf: {ex.Message}"));
            }
            catch (IOException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, vdfPath, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Could not read libraryfolders.vdf: {ex.Message}"));
            }
        }
    }

    private void TryParseAppManifest(
        string manifestPath,
        string steamAppsDir,
        HashSet<string> seenAppIds,
        List<DiscoveredGameCandidate> candidates,
        List<DiscoveryIssue> issues)
    {
        try
        {
            if (new FileInfo(manifestPath).Length > MaxManifestBytes)
            {
                issues.Add(new DiscoveryIssue(AdapterName, manifestPath, DiscoveryIssueSeverity.Warning, "MANIFEST_TOO_LARGE", "Skipped oversized Steam manifest."));
                return;
            }

            var content = File.ReadAllText(manifestPath);
            var parsed = VdfKeyValueParser.Parse(content);
            if (parsed.IsFailure)
            {
                issues.Add(new DiscoveryIssue(AdapterName, manifestPath, DiscoveryIssueSeverity.Warning, "MALFORMED_ACF", $"Malformed Steam manifest '{Path.GetFileName(manifestPath)}': {parsed.Error?.Message}"));
                return;
            }

            var appState = parsed.Value!.GetChild("AppState") ?? parsed.Value!;
            var appId = appState.GetString("appid")?.Trim();
            var title = appState.GetString("name")?.Trim();
            var installDirName = appState.GetString("installdir")?.Trim();
            var stateFlagsRaw = appState.GetString("StateFlags")?.Trim();

            if (string.IsNullOrWhiteSpace(appId) || !DigitsOnlyRegex().IsMatch(appId) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(installDirName))
            {
                issues.Add(new DiscoveryIssue(AdapterName, manifestPath, DiscoveryIssueSeverity.Warning, "INCOMPLETE_ACF", $"Steam manifest '{Path.GetFileName(manifestPath)}' is missing required appid, name, or installdir."));
                return;
            }

            if (ExcludedUtilityAppIds.Contains(appId) || !seenAppIds.Add(appId))
            {
                return;
            }

            var commonDir = Path.Combine(steamAppsDir, "common");
            var resolvedInstallDir = GamePathAndExecutableHelper.TryResolveContainedPath(commonDir, installDirName);
            if (resolvedInstallDir is null)
            {
                issues.Add(new DiscoveryIssue(AdapterName, manifestPath, DiscoveryIssueSeverity.Warning, "PATH_TRAVERSAL_BLOCKED", $"Rejected unsafe installdir '{installDirName}' in '{Path.GetFileName(manifestPath)}'."));
                return;
            }

            var isIncomplete = int.TryParse(stateFlagsRaw, out var flags) && (flags & 4) == 0;
            var (mappings, confidence, note) = GamePathAndExecutableHelper.ScanInstallDirectoryExecutables(
                resolvedInstallDir,
                title,
                issues: issues,
                sourceLabel: AdapterName);

            if (!Directory.Exists(resolvedInstallDir))
            {
                confidence = GameDetectionConfidence.Low;
                note = "Install directory listed in Steam manifest was not found on disk.";
            }

            var primaryExe = mappings.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath ?? string.Empty;
            var launchUri = $"steam://rungameid/{appId}";

            candidates.Add(new DiscoveredGameCandidate(
                CandidateKey: $"steam:{appId}",
                Title: title,
                Launcher: GameLauncherType.Steam,
                ExternalAppId: appId,
                InstallDirectory: resolvedInstallDir,
                PrimaryExecutablePath: primaryExe,
                ExecutableMappings: mappings,
                DetectionSource: $"Steam ({Path.GetFileName(manifestPath)})",
                Confidence: confidence,
                LaunchUri: launchUri,
                Notes: note,
                IsIncompleteInstall: isIncomplete));
        }
        catch (UnauthorizedAccessException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, manifestPath, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading Steam manifest: {ex.Message}"));
        }
        catch (IOException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, manifestPath, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Failed to read Steam manifest: {ex.Message}"));
        }
    }

    private static string? ResolveSteamAppsDir(string root)
    {
        if (Path.GetFileName(root).Equals("steamapps", StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return Path.Combine(root, "steamapps");
    }

    [GeneratedRegex("^[0-9]+$")]
    private static partial Regex DigitsOnlyRegex();
}
