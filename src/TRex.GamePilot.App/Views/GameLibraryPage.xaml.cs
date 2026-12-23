using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Core.Profiles;

namespace TRex.GamePilot.App.Views;

public sealed partial class GameLibraryPage : UserControl, IActivatablePage
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ILocalDatabaseService _databaseService;
    private readonly IGameLibraryService _libraryService;
    private readonly IGameProcessMonitorService _processMonitor;
    private readonly IGameLauncherService _launcherService;
    private readonly IProfileEngineService _profileEngine;
    private readonly ISettingsStore _settingsStore;
    private readonly IFilePickerService _filePicker;
    private readonly IAppDialogService _dialogService;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private IReadOnlyList<PersistedGameRecord> _games = [];
    private IReadOnlyList<PersistedProfileRecord> _profiles = [];
    private AppOptions _options = new();
    private PersistedGameRecord? _selectedGame;
    private string _launcherFilter = "All";
    private GameLibrarySortMode _sortMode = GameLibrarySortMode.TitleAscending;
    private bool _isListMode;
    private bool _isInitialized;
    private bool _isSubscribed;
    private bool _isRefreshing;

    public GameLibraryPage(
        IWorkspacePageDataProvider dataProvider,
        ILocalDatabaseService databaseService,
        IGameLibraryService libraryService,
        IGameProcessMonitorService processMonitor,
        IGameLauncherService launcherService,
        IProfileEngineService profileEngine,
        ISettingsStore settingsStore,
        IFilePickerService filePicker,
        IAppDialogService dialogService,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
        _processMonitor = processMonitor ?? throw new ArgumentNullException(nameof(processMonitor));
        _launcherService = launcherService ?? throw new ArgumentNullException(nameof(launcherService));
        _profileEngine = profileEngine ?? throw new ArgumentNullException(nameof(profileEngine));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        InitializeComponent();
        _isInitialized = true;
        InitializeTabs();
        UpdateAddMethodUi();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        BindHeaderAndStatus();
        RenderGames();
        RenderSelectedGameDetails();
    }

    public void SelectSubTab(string key) => SubNavBar.SelectTab(key);

    public void OnNavigatedTo()
    {
        Subscribe();
        _ = LoadLibraryStateAsync();
    }

    public void OnNavigatedFrom()
    {
        Unsubscribe();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        _ = LoadLibraryStateAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
    }

    private void Subscribe()
    {
        if (_isSubscribed || _dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        _isSubscribed = true;
        _libraryService.LibraryChanged += OnLibraryChanged;
        _processMonitor.ActiveGameChanged += OnActiveGameChanged;
        _processMonitor.MonitoringStateChanged += OnMonitoringStateChanged;
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _isSubscribed = false;
        _libraryService.LibraryChanged -= OnLibraryChanged;
        _processMonitor.ActiveGameChanged -= OnActiveGameChanged;
        _processMonitor.MonitoringStateChanged -= OnMonitoringStateChanged;
    }

    private void OnMonitoringStateChanged(object? sender, bool isRunning)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isSubscribed)
            {
                BindHeaderAndStatus();
            }
        });
    }

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isSubscribed)
            {
                _ = LoadLibraryStateAsync();
            }
        });
    }

    private void OnActiveGameChanged(object? sender, ActiveGameSessionState? session)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isSubscribed)
            {
                BindHeaderAndStatus();
                RenderAmbiguousBanner();
                RenderGames();
                RenderSelectedGameDetails();
            }
        });
    }

    private async Task LoadLibraryStateAsync()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            BindDesignPreview();
            return;
        }

        try
        {
            if (_databaseService.CurrentHealth.State == DatabaseState.Uninitialized)
            {
                await _databaseService.InitializeAsync();
            }

            _options = await _settingsStore.LoadAsync();
            _games = await _libraryService.GetAllGamesAsync();
            _profiles = await _profileEngine.GetAllProfilesAsync();

            if (_selectedGame is not null)
            {
                _selectedGame = _games.FirstOrDefault(g => g.Id == _selectedGame.Id) ?? (_games.Count > 0 ? _games[0] : null);
            }
            else if (_games.Count > 0)
            {
                _selectedGame = _games[0];
            }

            BindHeaderAndStatus();
            RenderAmbiguousBanner();
            RenderGames();
            RenderSelectedGameDetails();
            RenderCustomFolders();
            RenderScanDiagnostics();
        }
        catch (Exception ex)
        {
            _toastService.Show("Game Library Notice", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private void BindDesignPreview()
    {
        var preview = _dataProvider.GetGameLibrary();
        LibraryChip.Text = preview.Header.StatusLabel;
        LibraryChip.Tone = StatusChipTone.Info;
        ProcessStatusText.Text = "Design Preview Mode (DEBUG sample fixtures)";
        LibraryBanner.Title = preview.Header.ProviderName;
        LibraryBanner.Message = preview.Header.Message;
        LibraryBanner.Tone = StatusChipTone.Info;
        RefreshLibraryButton.IsEnabled = false;
        AddGameToolbarButton.IsEnabled = false;
    }

    private void InitializeTabs()
    {
        SubNavBar.SetTabs(
        [
            new("library", "Game Library"),
            new("add", "Add Game"),
            new("details", "Game Details"),
            new("folders", "Library Folders"),
        ], "library");
        SubNavBar.SelectionChanged += (_, key) =>
        {
            LibrarySection.Visibility = key == "library" ? Visibility.Visible : Visibility.Collapsed;
            AddGameSection.Visibility = key == "add" ? Visibility.Visible : Visibility.Collapsed;
            GameDetailsSection.Visibility = key == "details" ? Visibility.Visible : Visibility.Collapsed;
            FoldersSection.Visibility = key == "folders" ? Visibility.Visible : Visibility.Collapsed;

            if (key == "folders")
            {
                RenderCustomFolders();
                RenderScanDiagnostics();
            }
        };

        LauncherFilterBar.SetTabs(
        [
            new("All", "All Active"),
            new("Steam", "Steam"),
            new("Epic Games", "Epic Games"),
            new("GOG", "GOG"),
            new("Manual", "Manual"),
            new("Ignored", "Ignored"),
        ], "All");
        LauncherFilterBar.SelectionChanged += (_, filter) =>
        {
            _launcherFilter = filter;
            RenderGames();
        };
    }

    private void BindHeaderAndStatus()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        var activeGamesCount = _games.Count(g => !g.IsIgnored);
        var ignoredCount = _games.Count(g => g.IsIgnored);
        var ambiguousCount = _games.Count(g => !g.IsIgnored && GameLauncherDisplay.ParseConfidence(g.DetectionConfidence) == GameDetectionConfidence.Ambiguous);
        var running = _processMonitor.ActiveGame;

        var gameWord = activeGamesCount == 1 ? "game" : "games";
        if (running is { IsAmbiguous: true })
        {
            LibraryChip.Text = "Confirm running game";
            LibraryChip.Tone = StatusChipTone.Warning;
            ProcessStatusText.Text = $"Process '{running.ProcessName}' matched multiple games — select one below";
        }
        else if (running is not null)
        {
            LibraryChip.Text = $"Playing {running.GameTitle}";
            LibraryChip.Tone = StatusChipTone.Healthy;
            ProcessStatusText.Text = $"{activeGamesCount} {gameWord} • {running.ProcessName}";
        }
        else if (ambiguousCount > 0)
        {
            LibraryChip.Text = $"{ambiguousCount} need review";
            LibraryChip.Tone = StatusChipTone.Warning;
            ProcessStatusText.Text = _processMonitor.IsRunning
                ? $"{activeGamesCount} {gameWord} • Auto-detect active"
                : $"{activeGamesCount} {gameWord} • Auto-detect paused";
        }
        else
        {
            LibraryChip.Text = $"{activeGamesCount} {gameWord}";
            LibraryChip.Tone = StatusChipTone.Neutral;
            ProcessStatusText.Text = _processMonitor.IsRunning
                ? (ignoredCount > 0 ? $"Auto-detect active • {ignoredCount} hidden" : "Auto-detect active")
                : "Auto-detect paused";
        }

        var report = _libraryService.LastScanReport;
        var hasScanErrors = report is not null && report.Issues.Any(i => i.Severity is DiscoveryIssueSeverity.PermissionDenied or DiscoveryIssueSeverity.Error);
        if (hasScanErrors && report is not null)
        {
            var stamp = report.CompletedUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            LibraryBanner.Visibility = Visibility.Visible;
            LibraryBanner.Title = $"Launcher scan completed with notices ({stamp})";
            LibraryBanner.Message = $"{report.AddedCount} added, {report.UpdatedCount} updated. Check Library Folders to review scan notices.";
            LibraryBanner.Tone = StatusChipTone.Warning;
        }
        else
        {
            LibraryBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderAmbiguousBanner()
    {
        AmbiguousBannerContent.Children.Clear();
        var active = _processMonitor.ActiveGame;
        if (active is not { IsAmbiguous: true })
        {
            AmbiguousBannerBorder.Visibility = Visibility.Collapsed;
            return;
        }

        AmbiguousBannerBorder.Visibility = Visibility.Visible;
        AmbiguousBannerContent.Children.Add(new TextBlock
        {
            Text = $"Ambiguous Running Process Detected: {active.ProcessName} (PID {active.ProcessId})",
            Style = (Style)Application.Current.Resources["CardTitleTextStyle"],
        });
        AmbiguousBannerContent.Children.Add(new TextBlock
        {
            Text = active.TransitionNote ?? "Multiple games share this executable name. Confirm which game is currently running to lock its executable association.",
            Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            TextWrapping = TextWrapping.Wrap,
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var candId in active.CandidateGameIds)
        {
            var candGame = _games.FirstOrDefault(g => g.Id == candId);
            if (candGame is null)
            {
                continue;
            }

            var btn = new Button
            {
                Content = $"Confirm: {candGame.Title}",
                Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
            };
            var capturedId = candGame.Id;
            var capturedTitle = candGame.Title;
            btn.Click += async (_, _) =>
            {
                var res = await _processMonitor.ConfirmAmbiguousAssociationAsync(capturedId, active.ExecutablePath);
                if (res.IsSuccess)
                {
                    _toastService.Show("Association Confirmed", $"Confirmed running process belongs to '{capturedTitle}'.", DiagnosticSeverity.Healthy);
                    await LoadLibraryStateAsync();
                }
            };
            buttons.Children.Add(btn);
        }

        AmbiguousBannerContent.Children.Add(buttons);
    }

    private void RenderGames()
    {
        GamesHost.Children.Clear();
        GamesHost.ColumnDefinitions.Clear();
        GamesHost.RowDefinitions.Clear();

        var query = LibrarySearchBox.Text.Trim();
        IEnumerable<PersistedGameRecord> filtered = _games.Where(g =>
        {
            var matchesFilter = _launcherFilter switch
            {
                "All" => !g.IsIgnored,
                "Ignored" => g.IsIgnored,
                _ => !g.IsIgnored && g.Launcher.Equals(_launcherFilter, StringComparison.OrdinalIgnoreCase),
            };

            if (!matchesFilter)
            {
                return false;
            }

            if (string.IsNullOrEmpty(query))
            {
                return true;
            }

            return g.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || g.ExecutablePath.Contains(query, StringComparison.OrdinalIgnoreCase)
                || g.InstallDirectory.Contains(query, StringComparison.OrdinalIgnoreCase)
                || g.Launcher.Contains(query, StringComparison.OrdinalIgnoreCase);
        });

        filtered = _sortMode switch
        {
            GameLibrarySortMode.RecentlyPlayed => filtered.OrderByDescending(g => g.LastPlayedUtc ?? DateTimeOffset.MinValue).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
            GameLibrarySortMode.Launcher => filtered.OrderBy(g => g.Launcher, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
            GameLibrarySortMode.NeedsReviewFirst => filtered.OrderBy(g => ReviewPriority(g)).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
            _ => filtered.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
        };

        var items = filtered.ToList();
        if (items.Count == 0)
        {
            GamesHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            GamesHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var emptyContainer = new StackPanel { Spacing = 10 };
            emptyContainer.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE7FC",
                Title = _games.Count == 0 ? "No Games Indexed Yet" : "No Matching Games",
                Description = _games.Count == 0
                    ? "No Steam, Epic Games, or GOG titles are indexed yet. Run a local launcher scan, configure custom library folders, or add any local game executable manually."
                    : $"No games matched your current filter ('{_launcherFilter}') and search query.",
                StatusText = _games.Count == 0 ? "EMPTY LIBRARY" : "NO MATCHES",
                StatusTone = StatusChipTone.Neutral,
            });

            if (_games.Count == 0 && !_dataProvider.IsDesignPreviewMode)
            {
                var ctaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
                var scanBtn = new Button { Content = "Scan Local Launchers", Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"] };
                scanBtn.Click += OnRefreshLibraryClick;
                var addBtn = new Button { Content = "+ Add Game Manually", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
                addBtn.Click += OnAddGameTabClick;
                var folderBtn = new Button { Content = "Configure Library Folders", Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"] };
                folderBtn.Click += (_, _) => SubNavBar.SelectTab("folders");
                ctaRow.Children.Add(scanBtn);
                ctaRow.Children.Add(addBtn);
                ctaRow.Children.Add(folderBtn);
                emptyContainer.Children.Add(ctaRow);
            }

            GamesHost.Children.Add(emptyContainer);
            return;
        }

        var cols = _isListMode ? 1 : 3;
        for (var c = 0; c < cols; c++)
        {
            GamesHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var rows = (int)Math.Ceiling(items.Count / (double)cols);
        for (var r = 0; r < rows; r++)
        {
            GamesHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var runningGameId = _processMonitor.ActiveGame is { IsAmbiguous: false } active ? active.GameId : null;

        for (var i = 0; i < items.Count; i++)
        {
            var game = items[i];
            var card = BuildGameCard(game, isRunning: string.Equals(game.Id, runningGameId, StringComparison.Ordinal));
            Grid.SetRow(card, i / cols);
            Grid.SetColumn(card, i % cols);
            GamesHost.Children.Add(card);
        }
    }

    private SurfaceCard BuildGameCard(PersistedGameRecord game, bool isRunning)
    {
        var mappings = _libraryService.ParseExecutableMappings(game);
        var exeName = string.IsNullOrWhiteSpace(game.ExecutablePath)
            ? "Unmapped executable"
            : Path.GetFileName(game.ExecutablePath);
        var extraExes = mappings.Count > 1 ? $" (+{mappings.Count - 1} mapped)" : string.Empty;
        var lastPlayed = game.LastPlayedUtc.HasValue
            ? game.LastPlayedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "Never launched via GamePilot";

        var confidence = GameLauncherDisplay.ParseConfidence(game.DetectionConfidence);
        var (chipText, chipTone) = ResolveGameChip(game, confidence, isRunning);

        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(new TextBlock
        {
            Text = $"Executable: {exeName}{extraExes}",
            Style = (Style)Application.Current.Resources["BodyTextStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(new TextBlock
        {
            Text = $"Source: {game.DetectionSource}  •  Confidence: {game.DetectionConfidence}",
            Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new TextBlock
        {
            Text = $"Last played: {lastPlayed}",
            Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var detailsBtn = new Button
        {
            Content = "Details",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
        };
        var captured = game;
        detailsBtn.Click += (_, _) =>
        {
            _selectedGame = captured;
            RenderSelectedGameDetails();
            SubNavBar.SelectTab("details");
        };
        actions.Children.Add(detailsBtn);

        if (!game.IsIgnored)
        {
            var launchBtn = new Button
            {
                Content = "Launch",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
            };
            launchBtn.Click += async (_, _) => await LaunchGameAsync(captured);
            actions.Children.Add(launchBtn);
        }
        else
        {
            var restoreBtn = new Button
            {
                Content = "Restore",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
            };
            restoreBtn.Click += async (_, _) => await ToggleIgnoreAsync(captured, isIgnored: false);
            actions.Children.Add(restoreBtn);
        }

        body.Children.Add(actions);

        return new SurfaceCard
        {
            Title = game.Title,
            Subtitle = $"{game.Launcher}  •  {game.InstallDirectory}",
            IconGlyph = "\uE7FC",
            HeaderRight = new StatusChip { Text = chipText, Tone = chipTone },
            CardContent = body,
        };
    }

    private void RenderSelectedGameDetails()
    {
        GameDetailHost.Children.Clear();
        if (_selectedGame is null)
        {
            GameDetailHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE7FC",
                Title = "No Game Selected",
                Description = "Select a discovered or manually added game from the Library to inspect executable mappings, launch safely, or configure overrides.",
                StatusText = "SELECT A GAME",
                StatusTone = StatusChipTone.Neutral,
            });
            return;
        }

        var g = _selectedGame;
        var mappings = _libraryService.ParseExecutableMappings(g);
        var confidence = GameLauncherDisplay.ParseConfidence(g.DetectionConfidence);
        var isRunning = _processMonitor.ActiveGame is { IsAmbiguous: false } active && string.Equals(active.GameId, g.Id, StringComparison.Ordinal);
        var (chipText, chipTone) = ResolveGameChip(g, confidence, isRunning);

        var summaryStack = new StackPanel { Spacing = 10 };

        if (confidence == GameDetectionConfidence.Ambiguous)
        {
            summaryStack.Children.Add(new InfoCalloutBanner
            {
                Tone = StatusChipTone.Warning,
                Title = "Ambiguous Executable Detection — Review Recommended",
                Message = g.DiscoveryNotes ?? "Multiple candidate executables were found in this install folder. Click 'Set Primary & Confirm' on the true game binary below to confirm association.",
            });
        }
        else if (!string.IsNullOrWhiteSpace(g.DiscoveryNotes))
        {
            summaryStack.Children.Add(new InfoCalloutBanner
            {
                Tone = StatusChipTone.Info,
                Title = "Discovery Notes",
                Message = g.DiscoveryNotes,
            });
        }

        summaryStack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE7FC",
            Label = "Launcher & Install Folder",
            SourceLabel = string.IsNullOrWhiteSpace(g.ExternalAppId) ? g.InstallDirectory : $"{g.InstallDirectory}  •  App ID: {g.ExternalAppId}",
            ValueDisplay = g.Launcher,
        });
        summaryStack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE95E",
            Label = "Detection Source & Confidence",
            SourceLabel = g.DetectionSource,
            ValueDisplay = g.DetectionConfidence,
        });
        summaryStack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE77B",
            Label = "Primary Executable",
            SourceLabel = string.IsNullOrWhiteSpace(g.LaunchUri) ? "Direct verified local executable" : $"Safe launch URI: {g.LaunchUri}",
            ValueDisplay = string.IsNullOrWhiteSpace(g.ExecutablePath) ? "Unmapped" : Path.GetFileName(g.ExecutablePath),
        });

        // Inline title edit row
        var renameRow = new Grid { ColumnSpacing = 8 };
        renameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        renameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleBox = new TextBox { Header = "Edit Display Title", Text = g.Title };
        Grid.SetColumn(titleBox, 0);
        var saveTitleBtn = new Button
        {
            Content = "Save Title",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        saveTitleBtn.Click += async (_, _) =>
        {
            var updated = await _libraryService.UpdateGameTitleAsync(g.Id, titleBox.Text);
            if (updated.IsSuccess)
            {
                _toastService.Show("Title Updated", $"Saved display title '{updated.Value!.Title}'.", DiagnosticSeverity.Healthy);
                await LoadLibraryStateAsync();
            }
            else
            {
                _toastService.Show("Could Not Rename", updated.Error?.Message ?? "Invalid title.", DiagnosticSeverity.Warning);
            }
        };
        Grid.SetColumn(saveTitleBtn, 1);
        renameRow.Children.Add(titleBox);
        renameRow.Children.Add(saveTitleBtn);
        summaryStack.Children.Add(renameRow);

        // Assigned Profile selector
        if (_profiles.Count > 0)
        {
            var profileChoices = _profiles.Select(p => p.IsDefault ? $"{p.Name} (Fallback)" : p.Name).ToList();
            var selectedIdx = 0;
            if (!string.IsNullOrWhiteSpace(g.AssignedProfileId))
            {
                for (var i = 0; i < _profiles.Count; i++)
                {
                    if (string.Equals(_profiles[i].Id, g.AssignedProfileId, StringComparison.Ordinal))
                    {
                        selectedIdx = i;
                        break;
                    }
                }
            }

            var profileCombo = new ComboBox
            {
                Header = "Assigned Game Profile",
                Width = 340,
                ItemsSource = profileChoices,
                SelectedIndex = selectedIdx,
            };
            var capturedGameId = g.Id;
            profileCombo.SelectionChanged += async (_, _) =>
            {
                if (profileCombo.SelectedIndex < 0 || profileCombo.SelectedIndex >= _profiles.Count)
                {
                    return;
                }

                var chosen = _profiles[profileCombo.SelectedIndex];
                var assignRes = await _profileEngine.AssignProfileToGameAsync(capturedGameId, chosen.IsDefault ? null : chosen.Id);
                if (assignRes.IsSuccess)
                {
                    _toastService.Show("Profile Assigned", $"Linked '{g.Title}' to '{chosen.Name}'.", DiagnosticSeverity.Healthy);
                    await LoadLibraryStateAsync();
                }
            };
            summaryStack.Children.Add(profileCombo);
        }

        // Action row
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var launchBtn = new Button
        {
            Content = "Launch Game",
            Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
            IsEnabled = !g.IsIgnored,
        };
        launchBtn.Click += async (_, _) => await LaunchGameAsync(g);

        var ignoreBtn = new Button
        {
            Content = g.IsIgnored ? "Unignore Game" : "Mark as Ignored",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
        };
        ignoreBtn.Click += async (_, _) => await ToggleIgnoreAsync(g, !g.IsIgnored);

        var profileBtn = new Button
        {
            Content = "Manage Profiles",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
        };
        profileBtn.Click += (_, _) => _navigationService.NavigateTo(NavigationRoute.Profiles);

        var removeBtn = new Button
        {
            Content = "Remove from Library",
            Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
        };
        removeBtn.Click += async (_, _) => await RemoveGameAsync(g);

        actions.Children.Add(launchBtn);
        actions.Children.Add(ignoreBtn);
        actions.Children.Add(profileBtn);
        actions.Children.Add(removeBtn);
        summaryStack.Children.Add(actions);

        GameDetailHost.Children.Add(new SurfaceCard
        {
            Title = g.Title,
            Subtitle = $"{g.Launcher}  •  {(g.IsIgnored ? "Ignored from process detection" : "Monitored by local process association")}",
            IconGlyph = "\uE7FC",
            HeaderRight = new StatusChip { Text = chipText, Tone = chipTone },
            CardContent = summaryStack,
        });

        // Multiple Executable Mappings Management Card
        var mappingsStack = new StackPanel { Spacing = 8 };
        if (mappings.Count == 0)
        {
            mappingsStack.Children.Add(new TextBlock
            {
                Text = "No executable (.exe) mapped yet. Browse for the game executable below to enable launch hand-off and process association.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            foreach (var mapping in mappings)
            {
                var existsOnDisk = File.Exists(mapping.ExecutablePath);
                var rowGrid = new Grid { ColumnSpacing = 8 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var badge = mapping.IsPrimary
                    ? (mapping.IsUserConfirmed ? "PRIMARY • CONFIRMED" : "PRIMARY")
                    : (mapping.IsUserConfirmed ? "CONFIRMED" : "CANDIDATE");

                var infoRow = new SensorRow
                {
                    IconGlyph = "\uE756",
                    Label = Path.GetFileName(mapping.ExecutablePath),
                    SourceLabel = $"{mapping.ExecutablePath}  •  {(existsOnDisk ? "Exists on disk" : "Missing on disk")}",
                    ValueDisplay = badge,
                };
                Grid.SetColumn(infoRow, 0);
                rowGrid.Children.Add(infoRow);

                var capturedPath = mapping.ExecutablePath;
                if (!mapping.IsPrimary || !mapping.IsUserConfirmed)
                {
                    var confirmBtn = new Button
                    {
                        Content = "Set Primary & Confirm",
                        Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    confirmBtn.Click += async (_, _) =>
                    {
                        var res = await _libraryService.SetPrimaryExecutableAsync(g.Id, capturedPath);
                        if (res.IsSuccess)
                        {
                            _toastService.Show("Executable Confirmed", $"Set '{Path.GetFileName(capturedPath)}' as confirmed primary executable.", DiagnosticSeverity.Healthy);
                            await LoadLibraryStateAsync();
                        }
                    };
                    Grid.SetColumn(confirmBtn, 1);
                    rowGrid.Children.Add(confirmBtn);
                }

                var delMapBtn = new Button
                {
                    Content = "Remove",
                    Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                    VerticalAlignment = VerticalAlignment.Center,
                };
                delMapBtn.Click += async (_, _) =>
                {
                    var res = await _libraryService.RemoveExecutableMappingAsync(g.Id, capturedPath);
                    if (res.IsSuccess)
                    {
                        _toastService.Show("Mapping Removed", $"Removed '{Path.GetFileName(capturedPath)}' from '{g.Title}'.", DiagnosticSeverity.Information);
                        await LoadLibraryStateAsync();
                    }
                };
                Grid.SetColumn(delMapBtn, 2);
                rowGrid.Children.Add(delMapBtn);

                mappingsStack.Children.Add(rowGrid);
            }
        }

        // Add additional executable mapping row
        var addExeGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        addExeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addExeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addExeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var newExeBox = new TextBox { PlaceholderText = "Add secondary or corrected executable (.exe) path..." };
        Grid.SetColumn(newExeBox, 0);

        var browseExeBtn = new Button
        {
            Content = "Browse .exe...",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
        };
        browseExeBtn.Click += async (_, _) =>
        {
            var picked = await _filePicker.PickExecutableAsync();
            if (!string.IsNullOrWhiteSpace(picked))
            {
                newExeBox.Text = picked;
            }
        };
        Grid.SetColumn(browseExeBtn, 1);

        var addExeBtn = new Button
        {
            Content = "Add Mapping",
            Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
        };
        addExeBtn.Click += async (_, _) =>
        {
            var res = await _libraryService.AddExecutableMappingAsync(g.Id, newExeBox.Text, makePrimary: mappings.Count == 0);
            if (res.IsSuccess)
            {
                _toastService.Show("Executable Mapped", $"Added executable mapping to '{g.Title}'.", DiagnosticSeverity.Healthy);
                await LoadLibraryStateAsync();
            }
            else
            {
                _toastService.Show("Invalid Executable", res.Error?.Message ?? "Unable to add executable.", DiagnosticSeverity.Warning);
            }
        };
        Grid.SetColumn(addExeBtn, 2);

        addExeGrid.Children.Add(newExeBox);
        addExeGrid.Children.Add(browseExeBtn);
        addExeGrid.Children.Add(addExeBtn);
        mappingsStack.Children.Add(addExeGrid);

        GameDetailHost.Children.Add(new SurfaceCard
        {
            Title = $"Executable Mappings ({mappings.Count})",
            Subtitle = "Support multi-binary games (launcher + shipping .exe, DX11/DX12) and confirm accurate process association",
            IconGlyph = "\uE756",
            CardContent = mappingsStack,
        });
    }

    private void RenderCustomFolders()
    {
        CustomFoldersListHost.Children.Clear();

        var allRows = new List<(string Kind, string Path)>();
        allRows.AddRange(_options.CustomSteamFolders.Select(f => ("Steam Library", f)));
        allRows.AddRange(_options.CustomEpicManifestFolders.Select(f => ("Epic Manifests", f)));
        allRows.AddRange(_options.CustomGogFolders.Select(f => ("GOG Library", f)));

        if (allRows.Count == 0)
        {
            CustomFoldersListHost.Children.Add(new TextBlock
            {
                Text = "No custom folders configured yet. Default Steam, Epic ProgramData manifests, and GOG locations are scanned automatically when enabled.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var (kind, path) in allRows)
        {
            var exists = Directory.Exists(path);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sr = new SensorRow
            {
                IconGlyph = "\uE8B7",
                Label = $"{kind}: {path}",
                SourceLabel = exists ? "Accessible on disk" : "Folder currently missing or unmounted",
                ValueDisplay = exists ? "ACTIVE" : "MISSING",
            };
            Grid.SetColumn(sr, 0);
            row.Children.Add(sr);

            var capturedKind = kind;
            var capturedPath = path;
            var rmBtn = new Button
            {
                Content = "Remove",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            rmBtn.Click += async (_, _) => await RemoveCustomFolderAsync(capturedKind, capturedPath);
            Grid.SetColumn(rmBtn, 1);
            row.Children.Add(rmBtn);

            CustomFoldersListHost.Children.Add(row);
        }
    }

    private void RenderScanDiagnostics()
    {
        ScanIssuesHost.Children.Clear();
        var report = _libraryService.LastScanReport;
        if (report is null)
        {
            ScanIssuesHost.Children.Add(new TextBlock
            {
                Text = "No local discovery scan has been run during this session yet. Click 'Refresh Library' to scan configured Steam, Epic Games and GOG locations.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        ScanDiagnosticsCard.Subtitle = $"Last scan {report.CompletedUtc.ToLocalTime():HH:mm:ss}: {report.AddedCount} added, {report.UpdatedCount} updated, {report.DuplicatesResolvedCount} duplicates resolved, {report.Issues.Count} notice(s)";

        if (report.Issues.Count == 0)
        {
            ScanIssuesHost.Children.Add(new InfoCalloutBanner
            {
                Tone = StatusChipTone.Healthy,
                Title = "Clean Discovery Scan",
                Message = "All scanned local launcher folders and manifests were read cleanly with zero permission or parse errors.",
            });
            return;
        }

        foreach (var issue in report.Issues)
        {
            ScanIssuesHost.Children.Add(new SensorRow
            {
                IconGlyph = issue.Severity is DiscoveryIssueSeverity.PermissionDenied or DiscoveryIssueSeverity.Error ? "\uEA39" : "\uE7BA",
                Label = $"{issue.Source} — {issue.Code}",
                SourceLabel = string.IsNullOrWhiteSpace(issue.Path) ? issue.Message : $"{issue.Message}  •  {issue.Path}",
                ValueDisplay = issue.Severity.ToString().ToUpperInvariant(),
            });
        }
    }

    private async void OnRefreshLibraryClick(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing || _dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        _isRefreshing = true;
        RefreshLibraryButton.IsEnabled = false;
        try
        {
            var report = await _libraryService.RefreshLibraryAsync();
            await _processMonitor.PollOnceAsync();
            await LoadLibraryStateAsync();

            var severity = report.Issues.Any(i => i.Severity is DiscoveryIssueSeverity.PermissionDenied or DiscoveryIssueSeverity.Error)
                ? DiagnosticSeverity.Warning
                : DiagnosticSeverity.Healthy;

            _toastService.Show(
                "Game Library Refreshed",
                $"Found {report.Candidates.Count} title(s): {report.AddedCount} added, {report.UpdatedCount} updated, {report.DuplicatesResolvedCount} duplicates merged.",
                severity);
        }
        catch (Exception ex)
        {
            _toastService.Show("Library Refresh Failed", ex.Message, DiagnosticSeverity.Warning);
        }
        finally
        {
            _isRefreshing = false;
            RefreshLibraryButton.IsEnabled = true;
        }
    }

    private void OnAddMethodChanged(object sender, SelectionChangedEventArgs e) => UpdateAddMethodUi();

    private void UpdateAddMethodUi()
    {
        if (!_isInitialized || AddMethodRadios is null || ManualFieldsPanel is null || ManualPathBox is null || SubmitAddGameButton is null)
        {
            return;
        }

        var idx = AddMethodRadios.SelectedIndex;
        ManualFieldsPanel.Visibility = idx == 2 ? Visibility.Collapsed : Visibility.Visible;
        ManualPathBox.Header = idx == 1 ? "Installation Folder Path" : "Executable Path (.exe)";
        ManualPathBox.PlaceholderText = idx == 1
            ? "Select or paste a local game install directory..."
            : "Select or paste a verified local .exe path...";
        SubmitAddGameButton.Content = idx == 2 ? "Scan Local Launchers Now" : "Add to Library";
    }

    private async void OnBrowseManualPathClick(object sender, RoutedEventArgs e)
    {
        var path = AddMethodRadios.SelectedIndex == 1
            ? await _filePicker.PickFolderAsync()
            : await _filePicker.PickExecutableAsync();

        if (!string.IsNullOrWhiteSpace(path))
        {
            ManualPathBox.Text = path;
            if (string.IsNullOrWhiteSpace(ManualTitleBox.Text))
            {
                ManualTitleBox.Text = AddMethodRadios.SelectedIndex == 1
                    ? Path.GetFileName(path.TrimEnd('\\', '/'))
                    : Path.GetFileNameWithoutExtension(path);
            }
        }
    }

    private async void OnSubmitAddGameClick(object sender, RoutedEventArgs e)
    {
        var method = AddMethodRadios.SelectedIndex;
        if (method == 2)
        {
            OnRefreshLibraryClick(sender, e);
            SubNavBar.SelectTab("library");
            return;
        }

        var launcher = ManualLauncherCombo.SelectedIndex switch
        {
            1 => GameLauncherType.Steam,
            2 => GameLauncherType.EpicGames,
            3 => GameLauncherType.Gog,
            _ => GameLauncherType.Manual,
        };

        var result = method == 1
            ? await _libraryService.AddManualFolderAsync(ManualTitleBox.Text, ManualPathBox.Text, launcher)
            : await _libraryService.AddManualGameAsync(ManualTitleBox.Text, ManualPathBox.Text, launcher: launcher);

        if (result.IsSuccess && result.Value is not null)
        {
            ManualTitleBox.Text = string.Empty;
            ManualPathBox.Text = string.Empty;
            _selectedGame = result.Value;
            await LoadLibraryStateAsync();
            _toastService.Show("Game Saved Locally", $"Added '{result.Value.Title}' to your SQLite game library.", DiagnosticSeverity.Healthy);
            SubNavBar.SelectTab("details");
        }
        else
        {
            _toastService.Show("Could Not Add Game", result.Error?.Message ?? "Validation failed.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnBrowseCustomFolderClick(object sender, RoutedEventArgs e)
    {
        var picked = await _filePicker.PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            CustomFolderPathBox.Text = picked;
        }
    }

    private async void OnAddCustomFolderClick(object sender, RoutedEventArgs e)
    {
        var raw = CustomFolderPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            _toastService.Show("Folder Required", "Enter or browse for a folder path first.", DiagnosticSeverity.Warning);
            return;
        }

        var current = await _settingsStore.LoadAsync();
        AppOptions updated = FolderLauncherCombo.SelectedIndex switch
        {
            0 => current with { CustomSteamFolders = AddUniquePath(current.CustomSteamFolders, raw) },
            1 => current with { CustomEpicManifestFolders = AddUniquePath(current.CustomEpicManifestFolders, raw) },
            _ => current with { CustomGogFolders = AddUniquePath(current.CustomGogFolders, raw) },
        };

        var saved = await _settingsStore.SaveAsync(updated);
        if (saved.IsSuccess && saved.Value is not null)
        {
            _options = saved.Value;
            CustomFolderPathBox.Text = string.Empty;
            RenderCustomFolders();
            _toastService.Show("Custom Folder Saved", $"Added '{raw}'. Click Refresh Library to scan it.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Invalid Folder Path", saved.Error?.Message ?? "Could not save folder.", DiagnosticSeverity.Warning);
        }
    }

    private async Task RemoveCustomFolderAsync(string kind, string path)
    {
        var current = await _settingsStore.LoadAsync();
        AppOptions updated = kind switch
        {
            "Steam Library" => current with { CustomSteamFolders = current.CustomSteamFolders.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList() },
            "Epic Manifests" => current with { CustomEpicManifestFolders = current.CustomEpicManifestFolders.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList() },
            _ => current with { CustomGogFolders = current.CustomGogFolders.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList() },
        };

        var saved = await _settingsStore.SaveAsync(updated);
        if (saved.IsSuccess && saved.Value is not null)
        {
            _options = saved.Value;
            RenderCustomFolders();
            _toastService.Show("Folder Removed", $"Removed custom folder '{path}'.", DiagnosticSeverity.Information);
        }
    }

    private async Task LaunchGameAsync(PersistedGameRecord game)
    {
        var result = await _launcherService.LaunchGameAsync(game);
        if (result.IsSuccess)
        {
            _toastService.Show("Launch Hand-Off Sent", $"Handed off launch for '{game.Title}'.", DiagnosticSeverity.Healthy);
            await LoadLibraryStateAsync();
        }
        else
        {
            _toastService.Show("Launch Unavailable", result.Error?.Message ?? "Could not launch game.", DiagnosticSeverity.Warning);
        }
    }

    private async Task ToggleIgnoreAsync(PersistedGameRecord game, bool isIgnored)
    {
        var result = await _libraryService.SetIgnoredAsync(game.Id, isIgnored);
        if (result.IsSuccess)
        {
            _toastService.Show(
                isIgnored ? "Game Ignored" : "Game Restored",
                isIgnored
                    ? $"'{game.Title}' is now ignored and hidden from active process detection."
                    : $"'{game.Title}' restored to active game library.",
                DiagnosticSeverity.Information);
            await LoadLibraryStateAsync();
        }
    }

    private async Task RemoveGameAsync(PersistedGameRecord game)
    {
        if (_options.ConfirmDestructiveActions)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"Remove '{game.Title}'?",
                "This removes the game entry and its executable mappings from T-Rex GamePilot's local SQLite library. No game files on disk are touched.",
                "Remove Entry");
            if (!confirmed)
            {
                return;
            }
        }

        var res = await _libraryService.RemoveGameAsync(game.Id);
        if (res.IsSuccess)
        {
            _selectedGame = null;
            _toastService.Show("Game Removed", $"Removed '{game.Title}' from local library (disk files untouched).", DiagnosticSeverity.Information);
            await LoadLibraryStateAsync();
            SubNavBar.SelectTab("library");
        }
    }

    private static (string Text, StatusChipTone Tone) ResolveGameChip(PersistedGameRecord game, GameDetectionConfidence confidence, bool isRunning)
    {
        if (isRunning)
        {
            return ("RUNNING", StatusChipTone.Healthy);
        }

        if (game.IsIgnored)
        {
            return ("IGNORED", StatusChipTone.Neutral);
        }

        if (confidence == GameDetectionConfidence.Ambiguous)
        {
            return ("AMBIGUOUS", StatusChipTone.Warning);
        }

        if (!string.IsNullOrWhiteSpace(game.InstallDirectory) && !Directory.Exists(game.InstallDirectory))
        {
            return ("MISSING ON DISK", StatusChipTone.Warning);
        }

        return confidence switch
        {
            GameDetectionConfidence.ManualConfirmed => ("CONFIRMED", StatusChipTone.Healthy),
            GameDetectionConfidence.High => ("VERIFIED", StatusChipTone.Healthy),
            GameDetectionConfidence.Medium => ("DETECTED", StatusChipTone.Info),
            _ => ("UNMAPPED", StatusChipTone.Warning),
        };
    }

    private static int ReviewPriority(PersistedGameRecord game)
    {
        var c = GameLauncherDisplay.ParseConfidence(game.DetectionConfidence);
        if (c == GameDetectionConfidence.Ambiguous)
        {
            return 0;
        }

        if (c == GameDetectionConfidence.Low || string.IsNullOrWhiteSpace(game.ExecutablePath))
        {
            return 1;
        }

        return 2;
    }

    private static List<string> AddUniquePath(IReadOnlyList<string> existing, string candidate)
    {
        var list = existing.ToList();
        if (!list.Any(p => p.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(candidate);
        }

        return list;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitialized)
        {
            RenderGames();
        }
    }

    private void OnSortModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || SortModeCombo is null || SortModeCombo.SelectedIndex < 0)
        {
            return;
        }

        _sortMode = (GameLibrarySortMode)SortModeCombo.SelectedIndex;
        RenderGames();
    }

    private void OnAddGameTabClick(object sender, RoutedEventArgs e) => SubNavBar.SelectTab("add");

    private void OnBackToLibraryClick(object sender, RoutedEventArgs e) => SubNavBar.SelectTab("library");

    private void OnGridViewClick(object sender, RoutedEventArgs e)
    {
        _isListMode = false;
        GridLayoutButton.Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"];
        ListLayoutButton.Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"];
        RenderGames();
    }

    private void OnListViewClick(object sender, RoutedEventArgs e)
    {
        _isListMode = true;
        GridLayoutButton.Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"];
        ListLayoutButton.Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"];
        RenderGames();
    }
}
