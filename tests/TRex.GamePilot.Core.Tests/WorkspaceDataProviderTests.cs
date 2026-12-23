using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Infrastructure.Data;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class WorkspaceDataProviderTests
{
    [Fact]
    public void ProductionProvider_NeverReturnsFakeMetricsGamesFpsOrConnectedIntegrations()
    {
        var provider = new ProductionUnavailableDataProvider();

        Assert.False(provider.IsDesignPreviewMode);

        var overview = provider.GetOverview();
        Assert.False(overview.Header.IsDesignPreview);
        Assert.Null(overview.ActiveGameTitle);
        Assert.Equal(4, overview.KpiMetrics.Count);
        Assert.All(overview.KpiMetrics, m =>
        {
            Assert.Equal("—", m.PrimaryValue);
            Assert.Empty(m.SparklinePoints);
            Assert.Equal(DataAvailabilityState.Unavailable, m.State);
        });
        Assert.Empty(overview.UtilizationChart.PrimaryPoints);
        Assert.Empty(overview.ThermalChart.PrimaryPoints);

        var hardware = provider.GetHardware();
        Assert.Equal(7, hardware.InventoryCards.Count);
        Assert.All(hardware.InventoryCards, c => Assert.Equal(DataAvailabilityState.Unavailable, c.State));
        Assert.Empty(hardware.CpuCoreLoads);
        Assert.Empty(hardware.CpuSensors);
        Assert.Empty(hardware.GpuSensors);

        var cooling = provider.GetCooling();
        Assert.False(cooling.DirectControlSupported);
        Assert.Empty(cooling.Fans);
        Assert.Empty(cooling.CurvePoints);

        var rgb = provider.GetRgbLighting();
        Assert.False(rgb.ProviderConnected);
        Assert.False(rgb.MasterEnabled);
        Assert.Empty(rgb.Devices);

        var games = provider.GetGameLibrary();
        Assert.Empty(games.Games);

        var profiles = provider.GetProfiles();
        Assert.Null(profiles.ActiveProfileBanner);
        Assert.Single(profiles.Profiles);
        Assert.True(profiles.Profiles[0].IsDefault);
        Assert.Empty(profiles.RestorationHistory);

        var perf = provider.GetPerformance();
        Assert.False(perf.PresentMonConnected);
        Assert.Equal("—", perf.FpsDisplay);
        Assert.Equal("—", perf.OnePercentLowDisplay);
        Assert.Empty(perf.Sessions);

        var diag = provider.GetDiagnostics();
        Assert.Empty(diag.RecentReports);
        Assert.Empty(diag.Findings);
        Assert.Equal(0, diag.ScanProgressPercent);

        var integrations = provider.GetIntegrations();
        Assert.Equal(5, integrations.Integrations.Count);
        Assert.All(integrations.Integrations, i => Assert.NotEqual(ProviderConnectionState.Connected, i.State));

        var notifications = provider.GetNotifications();
        Assert.Empty(notifications.Items);
    }

    [Fact]
    public void SettingsCatalog_ContainsAllSeventeenBoard08CategoriesWithUniqueIds()
    {
        var categories = SettingsCatalog.AllCategories;

        Assert.Equal(17, categories.Count);
        Assert.Equal(17, categories.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(categories, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Title));
            Assert.False(string.IsNullOrWhiteSpace(c.Subtitle));
            Assert.False(string.IsNullOrWhiteSpace(c.IconGlyph));
            Assert.False(string.IsNullOrWhiteSpace(c.TargetPhaseNote));
        });
    }

    [Fact]
    public void TroubleshootingCatalog_ContainsTwelvePlaybooksAndFiveOrderedWizardSteps()
    {
        var provider = new ProductionUnavailableDataProvider();
        var snap = provider.GetTroubleshooting();

        Assert.Equal(12, snap.Categories.Count);
        Assert.Equal(12, snap.Categories.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(5, snap.WizardSteps.Count);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(i + 1, snap.WizardSteps[i].StepNumber);
            Assert.NotEmpty(snap.WizardSteps[i].EvidenceItems);
        }
    }
}
