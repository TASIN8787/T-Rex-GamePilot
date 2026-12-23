using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Navigation;

namespace TRex.GamePilot.App.Views;

public sealed partial class HelpSupportPage : UserControl
{
    private sealed record FaqEntry(string Question, string Answer, string Keywords, NavigationRoute? RelatedRoute, string? ActionLabel);

    private static readonly IReadOnlyList<FaqEntry> FaqEntries =
    [
        new(
            "Why do some CPU/GPU temperatures or fan RPMs show Unavailable?",
            "T-Rex GamePilot runs strictly as a standard Windows user without installing kernel drivers. On laptops and locked motherboards, Windows restricts raw MSR/EC/SuperIO registers. Missing sensors are shown transparently as Unavailable (never 0). To unlock deep thermal/fan readings without elevating GamePilot, run HWiNFO64 with Shared Memory Support enabled — GamePilot automatically reads Global\\HWiNFO_SENS_SM2 passively.",
            "temperature sensors unavailable hwinfo standard user fan rpm laptop",
            NavigationRoute.Hardware,
            "Open Sensor Compatibility"),
        new(
            "Why do FPS and 1% Low show Unavailable during gaming sessions?",
            "GamePilot never fabricates FPS metrics and never hooks or injects into games (zero anti-cheat risk). Accurate frame-time capture requires Intel PresentMon (MIT) installed separately via PresentMonService.",
            "fps frame time 1% low presentmon performance anti cheat",
            NavigationRoute.Integrations,
            "Open Integrations"),
        new(
            "How do System Tray, Close-to-Tray, and Run-at-Startup work?",
            "All background and startup options are strictly opt-in under Settings > Startup & Tray. Startup uses only your standard-user HKCU Run entry (no Windows service, no elevation). If a gaming session is actively recording when you close the window, GamePilot asks whether to Minimise to Tray, Exit GamePilot, or Cancel.",
            "tray minimize close startup boot background session exit",
            NavigationRoute.Settings,
            "Open Settings"),
        new(
            "Are game profiles safe and reversible if a game or PC crashes?",
            "Yes. Every system-level action (such as Windows power plan switching) requires explicit approval, records its original state into SQLite WAL before applying, and restores on exit. If an unexpected restart interrupts restoration, GamePilot detects unfinished journal entries on the next startup and offers guided recovery.",
            "profiles restore journal rollback power plan crash recovery safe",
            NavigationRoute.Profiles,
            "Open Profiles"),
        new(
            "How do Cooling and RGB controls work safely?",
            "Direct fan curve writes stay disabled unless a verified provider confirms external write support; use the FanControl hand-off or UEFI/BIOS fan curves. RGB sync uses a clean-room MIT TCP client over localhost port 6742 to your separately installed OpenRGB SDK Server and scans for conflicting vendor RGB suites.",
            "cooling fancontrol rgb openrgb lighting conflict icue aura",
            NavigationRoute.Cooling,
            "Open Cooling"),
    ];

    private readonly INavigationService _navigationService;
    private readonly IAppPaths _appPaths;
    private readonly IToastService _toastService;

    public HelpSupportPage(
        INavigationService navigationService,
        IAppPaths appPaths,
        IToastService toastService)
    {
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        InitializeComponent();
        DataFolderRow.SourceLabel = _appPaths.DataDirectory;
        LogsFolderRow.SourceLabel = _appPaths.LogsDirectory;
        ExportsFolderRow.SourceLabel = _appPaths.ExportsDirectory;

        RenderFaq(string.Empty);
    }

    private void RenderFaq(string filter)
    {
        var trimmed = filter.Trim();
        var matches = string.IsNullOrEmpty(trimmed)
            ? FaqEntries
            : FaqEntries.Where(f =>
                f.Question.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                f.Answer.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                f.Keywords.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();

        FaqListHost.Children.Clear();
        if (matches.Count == 0)
        {
            FaqListHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE721",
                Title = "No Matching Help Topics",
                Description = $"No FAQ entry matched \"{trimmed}\". Try searching for sensors, FPS, tray, profiles, or RGB.",
            });
            return;
        }

        foreach (var entry in matches)
        {
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = entry.Answer,
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            if (entry.RelatedRoute.HasValue)
            {
                var route = entry.RelatedRoute.Value;
                var btn = new Button
                {
                    Content = entry.ActionLabel ?? $"Open {route}",
                    Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                btn.Click += (_, _) => _navigationService.NavigateTo(route);
                body.Children.Add(btn);
            }

            FaqListHost.Children.Add(new SurfaceCard
            {
                Title = entry.Question,
                IconGlyph = "\uE946",
                CardContent = body,
            });
        }
    }

    private void OnFaqSearchChanged(object sender, TextChangedEventArgs e) =>
        RenderFaq(FaqSearchBox.Text);

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e) =>
        OpenFolderSafe(_appPaths.DataDirectory, "Local Data Folder");

    private void OnOpenLogsFolderClick(object sender, RoutedEventArgs e) =>
        OpenFolderSafe(_appPaths.LogsDirectory, "Logs Folder");

    private void OpenFolderSafe(string directoryPath, string label)
    {
        try
        {
            _appPaths.EnsureDirectoriesExist();
            var fullPath = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(fullPath))
            {
                _toastService.Show("Folder Not Found", $"{label} does not exist yet.", DiagnosticSeverity.Warning);
                return;
            }

            var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = explorerPath,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add(fullPath);
            _ = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            _toastService.Show("Open Folder Failed", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private void OnOpenTroubleshootingClick(object sender, RoutedEventArgs e) =>
        _navigationService.NavigateTo(NavigationRoute.Troubleshooting);

    private void OnOpenDiagnosticsClick(object sender, RoutedEventArgs e) =>
        _navigationService.NavigateTo(NavigationRoute.Diagnostics);

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) =>
        _navigationService.NavigateTo(NavigationRoute.Settings);
}
