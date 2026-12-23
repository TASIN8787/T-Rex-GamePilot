using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Models;

namespace TRex.GamePilot.Core.Configuration;

public static class SettingsCatalog
{
    // Exact 17 Settings categories from Board 08 (10.1 - 10.17) & docs/BUILD_PHASES.md Phase 03
    public static IReadOnlyList<SettingsCategoryDescriptor> AllCategories { get; } =
    [
        new("general", "General", "Language, startup page, session restore and confirmation safety.", "\uE713", "Phase 04"),
        new("appearance", "Appearance", "Dark theme, accent colors, card density, UI scaling and reduced motion.", "\uE790", "Phase 04"),
        new("startup-tray", "Startup & Tray", "Run at Windows sign-in, start minimised and close-to-tray behaviour.", "\uE7E8", "Phase 12"),
        new("hardware-monitoring", "Hardware Monitoring", "Master monitoring toggle, sampling presets (2.0s / 1.0s / 0.5s) and sensor categories.", "\uE950", "Phase 05–06"),
        new("performance-recording", "Performance Recording", "Session capture triggers, bounded buffer capacity and snapshot cadence.", "\uE9D9", "Phase 09"),
        new("notifications", "Notifications", "Windows toast alerts, severity filters, cooldowns and quiet hours.", "\uEA8F", "Phase 12"),
        new("game-detection", "Game Detection", "Steam, Epic, GOG local directories, manual folders and process matching.", "\uE7FC", "Phase 07"),
        new("profiles-automation", "Profiles & Automation", "Explicit approval prompts, power plan permissions and restoration journal checks.", "\uE77B", "Phase 08"),
        new("cooling", "Cooling", "Read-only fan sensor sources, BIOS fail-safe thresholds and FanControl hand-off.", "\uE9CA", "Phase 11"),
        new("rgb", "RGB Lighting", "OpenRGB SDK endpoint, conflict warnings and per-game lighting sync.", "\uE781", "Phase 11"),
        new("integrations", "Integrations", "Optional provider enablement, connection timeouts and isolation policy.", "\uEA86", "Phase 11"),
        new("privacy-data", "Privacy & Data", "Local-first guarantee, personal data export, cache clearing and history deletion.", "\uE838", "Phase 04"),
        new("storage-history", "Storage & History", "SQLite database location, retention days, size cap and local backups.", "\uEDA2", "Phase 04 & 09"),
        new("logs-diagnostics", "Logs & Diagnostics", "Local structured log level, 7-day retention and redacted report exports.", "\uE95E", "Phase 04 & 10"),
        new("updates", "Updates", "Release version, manual verification guidance and zero silent background installs.", "\uE895", "v1.0"),
        new("shortcuts", "Keyboard Shortcuts", "Global navigation shortcuts (Ctrl+Shift+O/H/G/P/D/S, Ctrl+B, Ctrl+K).", "\uE765", "Phase 02 & 12"),
        new("about", "About", "Version metadata, MIT license, local data paths and third-party notices.", "\uE946", "v1.0"),
    ];
}
