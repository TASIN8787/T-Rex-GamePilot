using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Infrastructure.Storage;
using TRex.GamePilot.Infrastructure.Time;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class Phase14ReleaseReadinessTests
{
    [Fact]
    public void AssemblyAppInfoProvider_ReadsLiveAssemblyVersionAndReleaseCandidateChannel()
    {
        var provider = new AssemblyAppInfoProvider(typeof(AssemblyAppInfoProvider).Assembly);

        Assert.Equal("T-Rex GamePilot", provider.ProductName);
        Assert.Equal("v1.0.0-rc.1", provider.VersionDisplay);
        Assert.Equal("Release Candidate", provider.BuildChannel);
    }

    [Fact]
    public void SettingsCatalog_MarksUpdatesAndAboutAsLiveV1Categories()
    {
        var updates = Assert.Single(SettingsCatalog.AllCategories, c => c.Id == "updates");
        var about = Assert.Single(SettingsCatalog.AllCategories, c => c.Id == "about");

        Assert.Equal("v1.0", updates.TargetPhaseNote);
        Assert.Equal("v1.0", about.TargetPhaseNote);
        Assert.Equal(17, SettingsCatalog.AllCategories.Count);
    }

    [Theory]
    [InlineData(@"\\attacker\share\data")]
    [InlineData(@"\\?\C:\Temp\data")]
    [InlineData(@"C:\Temp\data:ads")]
    [InlineData(@"C:\Temp\CON\data")]
    [InlineData(@"C:\Windows\System32\TRexData")]
    [InlineData(@"relative\path\data")]
    public void DataDirectorySecurityValidation_RejectsUnsafeOverridePaths(string candidate)
    {
        Assert.False(LocalFileSecurityHelper.IsSafeLocalFilePath(
            candidate,
            requireFixedDrive: false,
            rejectProtectedSystemPaths: true));
    }

    [Fact]
    public void DataDirectorySecurityValidation_AcceptsStandardLocalProfileDirectory()
    {
        var safeTempDir = Path.Combine(Path.GetTempPath(), $"TRexGamePilot_Phase14Test_{Guid.NewGuid():N}");
        Assert.True(LocalFileSecurityHelper.IsSafeLocalFilePath(
            safeTempDir,
            requireFixedDrive: true,
            rejectProtectedSystemPaths: true));
    }
}
