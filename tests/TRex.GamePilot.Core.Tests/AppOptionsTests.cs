using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class AppOptionsTests
{
    [Fact]
    public void Defaults_EnforceLowResourceAndLocalFirstPrivacy()
    {
        var options = new AppOptions();

        var validation = options.Validate();

        Assert.True(validation.IsSuccess);
        Assert.Equal(MonitoringPreset.LowResource, options.MonitoringPreset);
        Assert.Equal(2_000, options.PollingIntervalMs);
        Assert.True(options.MonitoringEnabled);
        Assert.True(options.LocalOnlyMode);
        Assert.False(options.EnableTelemetryUpload);
        Assert.False(options.StartWithWindows);
        Assert.True(options.ConfirmDestructiveActions);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0)]
    [InlineData(-500)]
    [InlineData(60_000)]
    public void Validate_RejectsOutOfRangePollingInterval(int intervalMs)
    {
        var options = new AppOptions { PollingIntervalMs = intervalMs };

        var result = options.Validate();

        Assert.True(result.IsFailure);
        Assert.Equal("CONFIG_INVALID_POLLING_INTERVAL", result.Error?.Code);
    }

    [Fact]
    public void Validate_RejectsTelemetryUploadEnabled()
    {
        var options = new AppOptions { EnableTelemetryUpload = true };

        var result = options.Validate();

        Assert.True(result.IsFailure);
        Assert.Equal("CONFIG_PRIVACY_POLICY_VIOLATION", result.Error?.Code);
    }

    [Theory]
    [InlineData(MonitoringPreset.LowResource, 2_000)]
    [InlineData(MonitoringPreset.Balanced, 1_000)]
    [InlineData(MonitoringPreset.Detailed, 500)]
    public void GetRecommendedIntervalMs_MatchesProductPresets(MonitoringPreset preset, int expectedMs)
    {
        Assert.Equal(expectedMs, AppOptions.GetRecommendedIntervalMs(preset));
    }
}
