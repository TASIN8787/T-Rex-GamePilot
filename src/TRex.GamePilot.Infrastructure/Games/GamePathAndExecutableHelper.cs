using TRex.GamePilot.Core.Games;

namespace TRex.GamePilot.Infrastructure.Games;

/// <summary>
/// Shared safe path validation and executable discovery helper for game install folders.
/// Never executes binaries, never reads binary memory, and filters non-game utility executables.
/// </summary>
public static class GamePathAndExecutableHelper
{
    private static readonly string[] ExcludedExecutableTokens =
    [
        "unins",
        "uninstall",
        "vcredist",
        "vc_redist",
        "dxsetup",
        "directx",
        "redist",
        "prereq",
        "crashhandler",
        "crashreport",
        "crashsender",
        "bugreport",
        "senddmp",
        "easyanticheat_setup",
        "easyanticheat_eos_setup",
        "beservice",
        "battleye",
        "install_battleye",
        "dotnet",
        "ndp4",
        "physx",
        "openal",
        "7za",
        "7z",
        "updater",
        "patcher",
        "cefprocess",
        "cefsharp",
        "webhelper",
        "browser_broker",
        "activate",
        "cleanup",
        "touchup",
        "eac_launcher",
        "supporttool",
        "configtool",
        "benchmark_setup",
    ];

    private static readonly string[] ExcludedFolderNames =
    [
        "_commonredist",
        "__installer",
        "redist",
        "directx",
        "vcredist",
        "dotnet",
        "support",
        "easyanticheat",
        "battleye",
        "crashreportclient",
        ".egstore",
    ];

    private static readonly HashSet<string> GenericLauncherFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe",
        "steamwebhelper.exe",
        "epicgameslauncher.exe",
        "epicwebhelper.exe",
        "galaxyclient.exe",
        "galaxyclientservice.exe",
        "eadesktop.exe",
        "ubisoftconnect.exe",
        "upc.exe",
        "battle.net.exe",
        "launcher.exe",
        "play.exe",
        "start.exe",
        "cmd.exe",
        "powershell.exe",
        "pwsh.exe",
        "explorer.exe",
        "svchost.exe",
        "conhost.exe",
        "rundll32.exe",
        "msiexec.exe",
    };

    public static bool IsGenericLauncherOrSystemName(string? fileName) =>
        string.IsNullOrWhiteSpace(fileName) || GenericLauncherFileNames.Contains(fileName.Trim());

    public static bool IsLikelyUtilityExecutable(string executablePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(executablePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return true;
        }

        if (string.Equals(fileName, "setup", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "install", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "installer", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var token in ExcludedExecutableTokens)
        {
            if (fileName.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string? TryNormalizeDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static string? TryResolveContainedPath(string rootDirectory, string relativeOrSubPath)
    {
        var normalizedRoot = TryNormalizeDirectoryPath(rootDirectory);
        if (normalizedRoot is null || string.IsNullOrWhiteSpace(relativeOrSubPath))
        {
            return null;
        }

        if (relativeOrSubPath.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        var trimmed = relativeOrSubPath.Trim().TrimStart('/', '\\');
        if (Path.IsPathRooted(trimmed))
        {
            return null;
        }

        try
        {
            var combined = Path.GetFullPath(Path.Combine(normalizedRoot, trimmed));
            var rootWithSep = normalizedRoot + Path.DirectorySeparatorChar;
            var isContained = combined.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                || combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);

            return isContained ? combined : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static bool IsPathInsideDirectory(string? candidatePath, string? rootDirectory)
    {
        var normalizedRoot = TryNormalizeDirectoryPath(rootDirectory);
        if (normalizedRoot is null || string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        try
        {
            var normalizedCandidate = Path.GetFullPath(candidatePath.Trim());
            var rootWithSep = normalizedRoot + Path.DirectorySeparatorChar;
            return normalizedCandidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool IsProtectedSystemDirectory(string executablePath)
    {
        try
        {
            var full = Path.GetFullPath(executablePath);
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir))
            {
                var sys32 = Path.Combine(winDir, "System32");
                var sysWow = Path.Combine(winDir, "SysWOW64");
                if (IsPathInsideDirectory(full, sys32) || IsPathInsideDirectory(full, sysWow))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        return false;
    }

    public static (IReadOnlyList<GameExecutableMapping> Mappings, GameDetectionConfidence Confidence, string? Note) ScanInstallDirectoryExecutables(
        string installDirectory,
        string gameTitle,
        string? manifestPrimaryExecutable = null,
        IReadOnlyList<string>? manifestSecondaryExecutables = null,
        List<DiscoveryIssue>? issues = null,
        string sourceLabel = "ExecutableScanner")
    {
        var mappings = new List<GameExecutableMapping>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddMapping(string path, bool isPrimary, bool isConfirmed, string? label)
        {
            var normalized = TryNormalizeDirectoryPath(path);
            if (normalized is null || !normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (seenPaths.Add(normalized))
            {
                mappings.Add(new GameExecutableMapping(normalized, isPrimary, isConfirmed, label));
            }
        }

        var manifestPrimaryExists = false;
        if (!string.IsNullOrWhiteSpace(manifestPrimaryExecutable) && File.Exists(manifestPrimaryExecutable))
        {
            manifestPrimaryExists = true;
            TryAddMapping(manifestPrimaryExecutable, isPrimary: true, isConfirmed: false, label: "Manifest primary");
        }

        if (manifestSecondaryExecutables is not null)
        {
            foreach (var sec in manifestSecondaryExecutables)
            {
                if (!string.IsNullOrWhiteSpace(sec) && File.Exists(sec))
                {
                    TryAddMapping(sec, isPrimary: mappings.Count == 0, isConfirmed: false, label: "Manifest task");
                }
            }
        }

        var discoveredFiles = new List<(string Path, int Score)>();
        if (Directory.Exists(installDirectory))
        {
            CollectExecutablesBounded(installDirectory, installDirectory, 0, maxDepth: 3, maxFiles: 120, gameTitle, discoveredFiles, issues, sourceLabel);
        }

        var ranked = discoveredFiles
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Path.Length)
            .Take(8)
            .ToList();

        if (manifestPrimaryExists)
        {
            foreach (var item in ranked)
            {
                TryAddMapping(item.Path, isPrimary: false, isConfirmed: false, label: "Scanned candidate");
            }

            return (mappings, GameDetectionConfidence.High, null);
        }

        if (mappings.Count > 0)
        {
            // Secondary manifest tasks existed without an explicit isPrimary flag.
            var ambiguousManifest = mappings.Count > 1;
            foreach (var item in ranked)
            {
                TryAddMapping(item.Path, isPrimary: false, isConfirmed: false, label: "Scanned candidate");
            }

            return (
                mappings,
                ambiguousManifest ? GameDetectionConfidence.Ambiguous : GameDetectionConfidence.High,
                ambiguousManifest ? "Multiple manifest launch executables found without a primary marker; confirm primary in Game Details." : null);
        }

        if (ranked.Count == 0)
        {
            return (mappings, GameDetectionConfidence.Low, "No game executable (.exe) found in install directory; browse manually in Game Details.");
        }

        var isAmbiguous = ranked.Count > 1 && Math.Abs(ranked[0].Score - ranked[1].Score) <= 25;
        for (var i = 0; i < ranked.Count; i++)
        {
            TryAddMapping(ranked[i].Path, isPrimary: i == 0, isConfirmed: false, label: i == 0 ? "Detected primary" : "Candidate executable");
        }

        var confidence = isAmbiguous ? GameDetectionConfidence.Ambiguous : GameDetectionConfidence.Medium;
        var note = isAmbiguous
            ? $"Found {ranked.Count} plausible executables in install folder; verify or confirm the primary executable in Game Details."
            : null;

        return (mappings, confidence, note);
    }

    private static void CollectExecutablesBounded(
        string rootDir,
        string currentDir,
        int depth,
        int maxDepth,
        int maxFiles,
        string gameTitle,
        List<(string Path, int Score)> destination,
        List<DiscoveryIssue>? issues,
        string sourceLabel)
    {
        if (depth > maxDepth || destination.Count >= maxFiles)
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(currentDir, "*.exe", SearchOption.TopDirectoryOnly))
            {
                if (destination.Count >= maxFiles)
                {
                    return;
                }

                if (IsLikelyUtilityExecutable(file))
                {
                    continue;
                }

                var score = ScoreExecutable(rootDir, file, gameTitle, depth);
                destination.Add((Path.GetFullPath(file), score));
            }

            if (depth >= maxDepth)
            {
                return;
            }

            foreach (var subDir in Directory.EnumerateDirectories(currentDir))
            {
                var dirName = Path.GetFileName(subDir);
                if (ExcludedFolderNames.Any(ex => ex.Equals(dirName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                // Do not traverse directory reparse points / junctions to avoid cycles or escaping root.
                var attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                CollectExecutablesBounded(rootDir, subDir, depth + 1, maxDepth, maxFiles, gameTitle, destination, issues, sourceLabel);
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            issues?.Add(new DiscoveryIssue(
                sourceLabel,
                currentDir,
                DiscoveryIssueSeverity.PermissionDenied,
                "ACCESS_DENIED",
                $"Permission denied while scanning folder: {ex.Message}"));
        }
        catch (Exception ex) when (ex is IOException or DirectoryNotFoundException)
        {
            issues?.Add(new DiscoveryIssue(
                sourceLabel,
                currentDir,
                DiscoveryIssueSeverity.Warning,
                "SCAN_IO_ERROR",
                $"Unable to inspect folder: {ex.Message}"));
        }
    }

    private static int ScoreExecutable(string rootDir, string filePath, string gameTitle, int depth)
    {
        var score = 50 - (depth * 10);
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        var normalizedTitle = NormalizeAlphaNumeric(gameTitle);
        var normalizedExe = NormalizeAlphaNumeric(fileName);

        if (fileName.Contains("Win64-Shipping", StringComparison.OrdinalIgnoreCase))
        {
            score += 45;
        }
        else if (fileName.Contains("Shipping", StringComparison.OrdinalIgnoreCase))
        {
            score += 25;
        }

        if (fileName.Contains("launcher", StringComparison.OrdinalIgnoreCase))
        {
            score -= 15;
        }

        if (!string.IsNullOrEmpty(normalizedTitle) && !string.IsNullOrEmpty(normalizedExe))
        {
            if (normalizedExe.Equals(normalizedTitle, StringComparison.OrdinalIgnoreCase))
            {
                score += 60;
            }
            else if (normalizedTitle.Contains(normalizedExe, StringComparison.OrdinalIgnoreCase) ||
                     normalizedExe.Contains(normalizedTitle, StringComparison.OrdinalIgnoreCase))
            {
                score += 35;
            }
        }

        var rootFolderName = NormalizeAlphaNumeric(Path.GetFileName(rootDir));
        if (!string.IsNullOrEmpty(rootFolderName) && normalizedExe.Equals(rootFolderName, StringComparison.OrdinalIgnoreCase))
        {
            score += 25;
        }

        try
        {
            var sizeMb = new FileInfo(filePath).Length / (1024.0 * 1024.0);
            if (sizeMb >= 5.0)
            {
                score += 20;
            }
            else if (sizeMb >= 1.0)
            {
                score += 10;
            }
        }
        catch (IOException)
        {
            // Ignore transient file-stat errors.
        }

        return score;
    }

    private static string NormalizeAlphaNumeric(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return new string(raw.Where(char.IsLetterOrDigit).ToArray());
    }
}
