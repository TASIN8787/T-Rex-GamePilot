using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Infrastructure.Games;

namespace TRex.GamePilot.Infrastructure.Profiles;

/// <summary>
/// Permanent, unbypassable denylist preventing profile rules from ever targeting
/// essential Windows processes, security/antivirus software, anti-cheat services, drivers,
/// or unknown system paths.
/// </summary>
public static class ProtectedProcessDenylist
{
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Essential Windows kernel, session, shell & service hosts
        "system",
        "idle",
        "registry",
        "memory compression",
        "ntoskrnl",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "lsaiso",
        "svchost",
        "dwm",
        "explorer",
        "sihost",
        "taskhostw",
        "fontdrvhost",
        "ctfmon",
        "conhost",
        "audiodg",
        "spoolsv",
        "searchindexer",
        "searchhost",
        "runtimebroker",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "textinputhost",
        "dllhost",
        "wmiprvse",
        "msiexec",
        "tiworker",
        "trustedinstaller",
        "werfault",
        "wudfhost",
        "dashost",
        "sppsvc",
        "vssvc",
        "usocoreworker",

        // Windows Defender & third-party antivirus / EDR / security
        "msmpeng",
        "mpdefendercorservice",
        "mpdefendercore",
        "mpcmdrun",
        "nissrv",
        "securityhealthservice",
        "securityhealthsystray",
        "smartscreen",
        "mpsigstub",
        "avp",
        "avpui",
        "avgui",
        "avgsvc",
        "avastui",
        "avastsvc",
        "bdagent",
        "vsserv",
        "mbamservice",
        "mbamtray",
        "ekrn",
        "egui",
        "mcshield",
        "mfevtps",
        "sentinelagent",
        "csfalconservice",
        "cb",
        "sophoshealth",

        // Anti-cheat services & kernel-companion helpers
        "easyanticheat",
        "easyanticheat_eos",
        "beservice",
        "bedaisy",
        "vgc",
        "vgtray",
        "riotclientservices",
        "pnkbstra",
        "pnkbstrb",
        "faceitservice",
        "faceitclient",
        "eseadriver",
        "gameguard",
        "gamemon",
        "xhunter1",
        "nprotect",
        "ricochet",
        "anticheat",

        // T-Rex GamePilot itself
        "trex.gamepilot.app",
    };

    private static readonly string[] ProtectedNamePrefixes =
    [
        "mpdefender",
        "securityhealth",
        "easyanticheat",
        "battleye",
        "vanguard",
        "defender",
        "antivirus",
    ];

    public static bool IsProtectedProcessName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return true;
        }

        var normalized = Path.GetFileNameWithoutExtension(rawName.Trim());
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return true;
        }

        if (ProtectedProcessNames.Contains(normalized))
        {
            return true;
        }

        foreach (var prefix in ProtectedNamePrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsProtectedExecutablePath(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        if (GamePathAndExecutableHelper.IsProtectedSystemDirectory(executablePath))
        {
            return true;
        }

        try
        {
            var full = Path.GetFullPath(executablePath.Trim());
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir) && GamePathAndExecutableHelper.IsPathInsideDirectory(full, winDir))
            {
                return true;
            }

            var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(progFiles))
            {
                var defenderDir = Path.Combine(progFiles, "Windows Defender");
                if (GamePathAndExecutableHelper.IsPathInsideDirectory(full, defenderDir))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        return IsProtectedProcessName(Path.GetFileName(executablePath));
    }

    public static OperationResult<bool> ValidateBackgroundRuleTarget(string? processName, string? executablePath = null)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return OperationResult.Failure<bool>("RULE_PROCESS_REQUIRED", "Specify an explicit non-system user process name (e.g., Discord.exe).");
        }

        var cleanName = Path.GetFileName(processName.Trim());
        if (string.IsNullOrWhiteSpace(cleanName) || cleanName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return OperationResult.Failure<bool>("RULE_INVALID_NAME", "Process name contains invalid characters.");
        }

        if (IsProtectedProcessName(cleanName))
        {
            return OperationResult.Failure<bool>(
                "PROCESS_DENYLIST_PROTECTED",
                $"'{cleanName}' is permanently protected (essential Windows, security/Defender, anti-cheat, or GamePilot process) and cannot be targeted.");
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(executablePath);
            if (normalized is null || !normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Failure<bool>("RULE_INVALID_PATH", "Background rule executable path must point to a valid local .exe file.");
            }

            if (IsProtectedExecutablePath(normalized))
            {
                return OperationResult.Failure<bool>(
                    "PROCESS_DENYLIST_PROTECTED",
                    $"Path '{normalized}' is inside a protected Windows/security location and cannot be targeted.");
            }
        }

        return OperationResult.Success(true);
    }

    public static OperationResult<bool> ValidateCompanionAppPath(string? executablePath)
    {
        var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(executablePath);
        if (normalized is null)
        {
            return OperationResult.Failure<bool>("COMPANION_INVALID_PATH", "Companion application path is invalid.");
        }

        if (!normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<bool>("COMPANION_NOT_EXE", "Companion applications must be verified local Windows executables (.exe).");
        }

        if (IsProtectedExecutablePath(normalized))
        {
            return OperationResult.Failure<bool>(
                "COMPANION_PROTECTED_PATH",
                "Windows system, Defender, or anti-cheat executables cannot be added as companion applications.");
        }

        if (!File.Exists(normalized))
        {
            return OperationResult.Failure<bool>("COMPANION_NOT_FOUND", $"Companion application was not found on disk: {normalized}");
        }

        return OperationResult.Success(true);
    }
}
