using System.Text.RegularExpressions;
using TRex.GamePilot.Core.Diagnostics;

namespace TRex.GamePilot.Infrastructure.Diagnostics;

/// <summary>
/// Redacts unnecessary personal filesystem paths (such as Windows user profile directories)
/// from diagnostic findings, logs, and exported reports before local storage or export.
/// </summary>
public sealed partial class PersonalPathRedactor : IPathRedactor
{
    public const string RedactedUserToken = "[USER_PROFILE]";

    private readonly string? _currentUserProfile;

    public PersonalPathRedactor(string? currentUserProfile = null)
    {
        var profile = currentUserProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _currentUserProfile = string.IsNullOrWhiteSpace(profile) ? null : profile.TrimEnd('\\', '/');
    }

    public string RedactPersonalPaths(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;

        if (!string.IsNullOrWhiteSpace(_currentUserProfile))
        {
            result = result.Replace(_currentUserProfile, RedactedUserToken, StringComparison.OrdinalIgnoreCase);

            var jsonEscaped = _currentUserProfile.Replace("\\", "\\\\", StringComparison.Ordinal);
            if (!string.Equals(jsonEscaped, _currentUserProfile, StringComparison.Ordinal))
            {
                result = result.Replace(jsonEscaped, RedactedUserToken, StringComparison.OrdinalIgnoreCase);
            }

            var slashVariant = _currentUserProfile.Replace('\\', '/');
            if (!string.Equals(slashVariant, _currentUserProfile, StringComparison.Ordinal))
            {
                result = result.Replace(slashVariant, RedactedUserToken, StringComparison.OrdinalIgnoreCase);
            }
        }

        result = JsonEscapedWindowsUsersPathRegex().Replace(result, RedactedUserToken);
        result = WindowsUsersPathRegex().Replace(result, RedactedUserToken);
        result = ForwardSlashUsersPathRegex().Replace(result, RedactedUserToken);
        return result;
    }

    [GeneratedRegex(@"[A-Za-z]:\\\\Users\\\\[^\\/\r\n""'<>|:]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsonEscapedWindowsUsersPathRegex();

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\/\r\n""'<>|:]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUsersPathRegex();

    [GeneratedRegex(@"[A-Za-z]:/Users/[^\\/\r\n""'<>|:]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForwardSlashUsersPathRegex();
}
