using TRex.GamePilot.Core.Navigation;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class NavigationCatalogTests
{
    [Fact]
    public void DefaultCatalog_ContainsAllCanonicalRoutesWithUniqueMetadata()
    {
        var catalog = new DefaultNavigationCatalog();

        Assert.Equal(10, catalog.PrimaryItems.Count);
        Assert.Equal(3, catalog.FooterItems.Count);
        Assert.Equal(13, catalog.AllItems.Count);

        var distinctRoutes = catalog.AllItems.Select(x => x.Route).Distinct().Count();
        var distinctAutomationIds = catalog.AllItems.Select(x => x.AutomationId).Distinct(StringComparer.Ordinal).Count();

        Assert.Equal(catalog.AllItems.Count, distinctRoutes);
        Assert.Equal(catalog.AllItems.Count, distinctAutomationIds);
        Assert.All(catalog.AllItems, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.False(string.IsNullOrWhiteSpace(item.Subtitle));
            Assert.False(string.IsNullOrWhiteSpace(item.Glyph));
        });
    }

    [Fact]
    public void GetByRoute_ThrowsForUnknownRoute()
    {
        var catalog = new DefaultNavigationCatalog();

        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetByRoute((NavigationRoute)999));
    }
}
