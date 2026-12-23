using System.Reflection;
using TRex.GamePilot.Core.Abstractions;

namespace TRex.GamePilot.Infrastructure.Time;

public sealed class SystemClock : ISystemClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public sealed class AssemblyAppInfoProvider : IAppInfoProvider
{
    public AssemblyAppInfoProvider()
        : this(Assembly.GetEntryAssembly() ?? typeof(AssemblyAppInfoProvider).Assembly)
    {
    }

    public AssemblyAppInfoProvider(Assembly sourceAssembly)
    {
        ArgumentNullException.ThrowIfNull(sourceAssembly);

        var rawInfo = sourceAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(rawInfo))
        {
            var ver = sourceAssembly.GetName().Version;
            rawInfo = ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "1.0.0";
        }

        // Strip optional +metadata build suffix when present.
        var plusIdx = rawInfo.IndexOf('+', StringComparison.Ordinal);
        var cleanVersion = (plusIdx >= 0 ? rawInfo[..plusIdx] : rawInfo).Trim();
        VersionDisplay = cleanVersion.StartsWith('v') || cleanVersion.StartsWith('V')
            ? cleanVersion
            : $"v{cleanVersion}";

        BuildChannel = ResolveChannel(cleanVersion);
    }

    public string ProductName => "T-Rex GamePilot";

    public string VersionDisplay { get; }

    public string BuildChannel { get; }

    private static string ResolveChannel(string cleanVersion)
    {
        if (cleanVersion.Contains("-rc", StringComparison.OrdinalIgnoreCase))
        {
            return "Release Candidate";
        }

        if (cleanVersion.Contains("-dev", StringComparison.OrdinalIgnoreCase))
        {
            return "Development";
        }

        if (cleanVersion.Contains('-', StringComparison.Ordinal))
        {
            return "Pre-Release";
        }

        return "Stable";
    }
}
