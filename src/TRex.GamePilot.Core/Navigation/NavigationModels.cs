namespace TRex.GamePilot.Core.Navigation;

public enum NavigationRoute
{
    Overview = 0,
    Hardware = 1,
    Cooling = 2,
    RgbLighting = 3,
    GameLibrary = 4,
    Profiles = 5,
    Performance = 6,
    Diagnostics = 7,
    Troubleshooting = 8,
    Integrations = 9,
    Notifications = 10,
    HelpSupport = 11,
    Settings = 12,
}

public enum NavigationSection
{
    Primary = 0,
    Footer = 1,
}

public sealed record NavigationItemDescriptor(
    NavigationRoute Route,
    string Title,
    string Subtitle,
    string Glyph,
    NavigationSection Section,
    string AutomationId,
    string? KeyboardShortcutHint = null);

public interface INavigationCatalog
{
    IReadOnlyList<NavigationItemDescriptor> PrimaryItems { get; }

    IReadOnlyList<NavigationItemDescriptor> FooterItems { get; }

    IReadOnlyList<NavigationItemDescriptor> AllItems { get; }

    NavigationItemDescriptor GetByRoute(NavigationRoute route);
}

public sealed class DefaultNavigationCatalog : INavigationCatalog
{
    private readonly IReadOnlyList<NavigationItemDescriptor> _allItems;
    private readonly Dictionary<NavigationRoute, NavigationItemDescriptor> _byRoute;

    public DefaultNavigationCatalog()
    {
        // Authoritative navigation from Board 01 + docs/PRODUCT_SPEC.md
        PrimaryItems =
        [
            new(NavigationRoute.Overview, "Overview", "Your gaming PC at a glance.", "\uE80F", NavigationSection.Primary, "NavOverview", "Ctrl+Shift+O"),
            new(NavigationRoute.Hardware, "Hardware", "Live CPU, GPU, memory, storage, and sensor telemetry.", "\uE950", NavigationSection.Primary, "NavHardware", "Ctrl+Shift+H"),
            new(NavigationRoute.Cooling, "Cooling", "Fan speeds, thermal headroom, and cooling tools.", "\uE9CA", NavigationSection.Primary, "NavCooling"),
            new(NavigationRoute.RgbLighting, "RGB Lighting", "Sync compatible lighting devices via OpenRGB.", "\uE781", NavigationSection.Primary, "NavRgbLighting"),
            new(NavigationRoute.GameLibrary, "Game Library", "Your installed games across Steam, Epic, GOG, and local folders.", "\uE7FC", NavigationSection.Primary, "NavGameLibrary", "Ctrl+Shift+G"),
            new(NavigationRoute.Profiles, "Profiles", "Per-game power plans, sampling rates, and companion apps.", "\uE77B", NavigationSection.Primary, "NavProfiles"),
            new(NavigationRoute.Performance, "Performance", "Live metrics, recorded gaming sessions, and comparisons.", "\uE9D9", NavigationSection.Primary, "NavPerformance", "Ctrl+Shift+P"),
            new(NavigationRoute.Diagnostics, "Diagnostics", "Health checks for thermals, storage, events, and stability.", "\uE95E", NavigationSection.Primary, "NavDiagnostics", "Ctrl+Shift+D"),
            new(NavigationRoute.Troubleshooting, "Troubleshooting", "Step-by-step checklists for common gaming PC issues.", "\uE90F", NavigationSection.Primary, "NavTroubleshooting"),
            new(NavigationRoute.Integrations, "Integrations", "Optional companion tools for RGB, fan curves, and FPS.", "\uEA86", NavigationSection.Primary, "NavIntegrations"),
        ];

        FooterItems =
        [
            new(NavigationRoute.Notifications, "Notifications", "Thermal alerts, profile activity, and system notices.", "\uEA8F", NavigationSection.Footer, "NavNotifications"),
            new(NavigationRoute.HelpSupport, "Help & Support", "Guides, shortcuts, sensor compatibility, and data paths.", "\uE897", NavigationSection.Footer, "NavHelpSupport"),
            new(NavigationRoute.Settings, "Settings", "Preferences, startup behavior, alerts, and local storage.", "\uE713", NavigationSection.Footer, "NavSettings", "Ctrl+Shift+S"),
        ];

        _allItems = [.. PrimaryItems, .. FooterItems];
        _byRoute = _allItems.ToDictionary(item => item.Route);
    }

    public IReadOnlyList<NavigationItemDescriptor> PrimaryItems { get; }

    public IReadOnlyList<NavigationItemDescriptor> FooterItems { get; }

    public IReadOnlyList<NavigationItemDescriptor> AllItems => _allItems;

    public NavigationItemDescriptor GetByRoute(NavigationRoute route)
    {
        if (_byRoute.TryGetValue(route, out var item))
        {
            return item;
        }

        throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown navigation route.");
    }
}
