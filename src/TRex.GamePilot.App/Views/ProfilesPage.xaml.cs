using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Core.Profiles;

namespace TRex.GamePilot.App.Views;

public sealed partial class ProfilesPage : UserControl, IActivatablePage
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ILocalDatabaseService _databaseService;
    private readonly IProfileEngineService _profileEngine;
    private readonly IGameLibraryService _gameLibraryService;
    private readonly ISettingsStore _settingsStore;
    private readonly IFilePickerService _filePicker;
    private readonly IAppDialogService _dialogService;
    private readonly IToastService _toastService;

    private IReadOnlyList<PersistedProfileRecord> _profiles = [];
    private IReadOnlyList<PersistedGameRecord> _games = [];
    private IReadOnlyList<PersistedProfileActionJournalRecord> _journalHistory = [];
    private IReadOnlyList<UnfinishedJournalInspectionItem> _pendingRecovery = [];
    private PowerPlanCapabilityStatus _powerPlanCap;
    private List<WindowsPowerPlanInfo> _availablePlans = [];

    private string? _editingProfileId;
    private DateTimeOffset _editingCreatedUtc;
    private List<CompanionAppRule> _editingCompanions = [];
    private List<BackgroundAppRule> _editingBgRules = [];
    private HashSet<string> _editingLinkedGameIds = new(StringComparer.Ordinal);
    private bool _isSubscribed;

    public ProfilesPage(
        IWorkspacePageDataProvider dataProvider,
        ILocalDatabaseService databaseService,
        IProfileEngineService profileEngine,
        IGameLibraryService gameLibraryService,
        ISettingsStore settingsStore,
        IFilePickerService filePicker,
        IAppDialogService dialogService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _profileEngine = profileEngine ?? throw new ArgumentNullException(nameof(profileEngine));
        _gameLibraryService = gameLibraryService ?? throw new ArgumentNullException(nameof(gameLibraryService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _powerPlanCap = _profileEngine.GetPowerPlanCapability();

        InitializeComponent();
        SubNavBar.SetTabs(
        [
            new("overview", "Profiles Overview"),
            new("editor", "Profile Editor"),
            new("history", "Restoration History"),
        ], "overview");
        SubNavBar.SelectionChanged += (_, key) =>
        {
            OverviewSection.Visibility = key == "overview" ? Visibility.Visible : Visibility.Collapsed;
            EditorSection.Visibility = key == "editor" ? Visibility.Visible : Visibility.Collapsed;
            HistorySection.Visibility = key == "history" ? Visibility.Visible : Visibility.Collapsed;
        };

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        BindPowerPlanCapability();
        BindHeaderAndStatus();
    }

    public void SelectSubTab(string key) => SubNavBar.SelectTab(key);

    public void OnNavigatedTo()
    {
        Subscribe();
        _ = LoadStateAsync();
    }

    public void OnNavigatedFrom()
    {
        Unsubscribe();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        _ = LoadStateAsync();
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
        _profileEngine.ActiveProfileChanged += OnProfileStateChanged;
        _profileEngine.ProfilesChanged += OnProfilesListChanged;
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _isSubscribed = false;
        _profileEngine.ActiveProfileChanged -= OnProfileStateChanged;
        _profileEngine.ProfilesChanged -= OnProfilesListChanged;
    }

    private void OnProfileStateChanged(object? sender, ActiveProfileState? state)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isSubscribed)
            {
                _ = LoadStateAsync();
            }
        });
    }

    private void OnProfilesListChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isSubscribed)
            {
                _ = LoadStateAsync();
            }
        });
    }

    private async Task LoadStateAsync()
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

            _powerPlanCap = _profileEngine.GetPowerPlanCapability();
            _profiles = await _profileEngine.GetAllProfilesAsync();
            _games = await _gameLibraryService.GetAllGamesAsync();
            _journalHistory = await _profileEngine.GetRestorationHistoryAsync(100);
            _pendingRecovery = await _profileEngine.InspectUnfinishedJournalAsync();

            BindPowerPlanCapability();
            BindHeaderAndStatus();
            RenderStartupRecoveryBanner();
            RenderProfilesList();
            RenderRestorationHistory();

            if (_editingProfileId is null && _profiles.Count > 0)
            {
                await LoadProfileIntoEditorAsync(_profiles[0]);
            }
        }
        catch (Exception ex)
        {
            _toastService.Show("Profiles Notice", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private void BindDesignPreview()
    {
        var snap = _dataProvider.GetProfiles();
        ProfilesChip.Text = snap.Header.StatusLabel;
        ProfilesChip.Tone = StatusChipTone.Info;
        ActiveStatusSummaryText.Text = "Design Preview Mode (DEBUG fixtures)";
        ProfilesBanner.Title = snap.Header.ProviderName;
        ProfilesBanner.Message = snap.Header.Message;
        ProfilesBanner.Tone = StatusChipTone.Info;
    }

    private void BindPowerPlanCapability()
    {
        _availablePlans = _powerPlanCap.AvailablePlans.ToList();
        PowerPlanCapabilityText.Text = _powerPlanCap.StatusMessage;

        var items = new List<string> { "Keep Windows power plan unchanged (Default)" };
        foreach (var plan in _availablePlans)
        {
            var suffix = plan.IsActive ? " (Currently Active)" : string.Empty;
            items.Add($"{plan.FriendlyName}{suffix}");
        }

        var prevIndex = EditorPowerPlanCombo.SelectedIndex;
        EditorPowerPlanCombo.ItemsSource = items;
        EditorPowerPlanCombo.SelectedIndex = prevIndex >= 0 && prevIndex < items.Count ? prevIndex : 0;
        EditorPowerPlanCombo.IsEnabled = _powerPlanCap.IsSupported;
    }

    private void BindHeaderAndStatus()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        var active = _profileEngine.ActiveProfile;
        var profileWord = _profiles.Count == 1 ? "profile" : "profiles";
        if (_pendingRecovery.Count > 0)
        {
            var entryWord = _pendingRecovery.Count == 1 ? "item" : "items";
            ProfilesChip.Text = $"Recovery needed • {_pendingRecovery.Count} {entryWord}";
            ProfilesChip.Tone = StatusChipTone.Warning;
        }
        else if (active is not null)
        {
            ProfilesChip.Text = $"Active: {active.ProfileName}";
            ProfilesChip.Tone = StatusChipTone.Healthy;
        }
        else
        {
            ProfilesChip.Text = $"{_profiles.Count} {profileWord}";
            ProfilesChip.Tone = StatusChipTone.Neutral;
        }

        var rollbackCount = active?.ActiveJournalEntryIds.Count ?? 0;
        var changeWord = rollbackCount == 1 ? "tracked change" : "tracked changes";
        ActiveStatusSummaryText.Text = active is not null
            ? $"Activated via {active.Trigger} ({rollbackCount} {changeWord})"
            : "Per-game settings restore automatically when you exit a game";

        DeactivateActiveButton.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
        ProfilesBanner.Visibility = Visibility.Collapsed;

        if (active is not null)
        {
            var triggerNote = !string.IsNullOrWhiteSpace(active.TriggerGameTitle)
                ? $"Auto-activated for '{active.TriggerGameTitle}'"
                : "Manually activated";
            var notices = active.ExecutionNotices.Count > 0
                ? $"  •  Notices: {string.Join(" | ", active.ExecutionNotices)}"
                : string.Empty;
            ActiveProfileCallout.Title = $"Active Profile: {active.ProfileName}";
            ActiveProfileCallout.Message = $"{triggerNote} at {active.ActivatedUtc.ToLocalTime():HH:mm:ss} ({active.ActiveJournalEntryIds.Count} tracked rollback item(s)).{notices}";
            ActiveProfileCallout.Visibility = Visibility.Visible;
        }
        else
        {
            ActiveProfileCallout.Visibility = Visibility.Collapsed;
        }

        RestoreAllNowButton.IsEnabled = active is not null || _pendingRecovery.Count > 0;
    }

    private void RenderStartupRecoveryBanner()
    {
        StartupRecoveryHost.Children.Clear();
        if (_pendingRecovery.Count == 0)
        {
            StartupRecoveryBorder.Visibility = Visibility.Collapsed;
            return;
        }

        StartupRecoveryBorder.Visibility = Visibility.Visible;
        var conflicts = _pendingRecovery.Count(i => i.UserModifiedConflict);

        StartupRecoveryHost.Children.Add(new TextBlock
        {
            Text = $"Startup Recovery: {_pendingRecovery.Count} Unfinished Profile Journal Entry(ies) Detected",
            Style = (Style)Application.Current.Resources["CardTitleTextStyle"],
        });
        StartupRecoveryHost.Children.Add(new TextBlock
        {
            Text = "A previous session ended before restoring all tracked profile settings. Review below and restore safe entries or keep your current Windows configuration. Automatic rollback cannot be guaranteed after sudden power loss.",
            Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            TextWrapping = TextWrapping.Wrap,
        });

        foreach (var item in _pendingRecovery)
        {
            var badge = item.AlreadyMatchesOriginal
                ? "ALREADY ORIGINAL"
                : item.UserModifiedConflict
                    ? "USER MODIFIED CONFLICT"
                    : "SAFE TO RESTORE";

            StartupRecoveryHost.Children.Add(new SensorRow
            {
                IconGlyph = item.UserModifiedConflict ? "\uE7BA" : "\uE81C",
                Label = $"{item.ActionType} ({item.TargetKey})",
                SourceLabel = $"{item.Explanation}  •  Original: {item.OriginalValue}  |  Current: {item.CurrentSystemValue}",
                ValueDisplay = badge,
            });
        }

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var restoreSafeBtn = new Button
        {
            Content = "Restore Safe Entries",
            Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
        };
        restoreSafeBtn.Click += async (_, _) => await RunRecoveryAsync(includeConflicts: false);
        btnRow.Children.Add(restoreSafeBtn);

        if (conflicts > 0)
        {
            var restoreAllBtn = new Button
            {
                Content = $"Restore All ({conflicts} Conflict Override)",
                Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
            };
            restoreAllBtn.Click += async (_, _) => await RunRecoveryAsync(includeConflicts: true);
            btnRow.Children.Add(restoreAllBtn);
        }

        var dismissBtn = new Button
        {
            Content = "Dismiss / Keep Current Settings",
            Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
        };
        dismissBtn.Click += async (_, _) =>
        {
            var res = await _profileEngine.DismissUnfinishedJournalAsync();
            if (res.IsSuccess)
            {
                _toastService.Show("Recovery Dismissed", $"Dismissed {res.Value} journal entry(ies) and kept current Windows settings.", DiagnosticSeverity.Information);
                await LoadStateAsync();
            }
        };
        btnRow.Children.Add(dismissBtn);
        StartupRecoveryHost.Children.Add(btnRow);
    }

    private void RenderProfilesList()
    {
        ProfilesListHost.Children.Clear();
        var activeId = _profileEngine.ActiveProfile?.ProfileId;

        foreach (var profile in _profiles)
        {
            var isActive = string.Equals(profile.Id, activeId, StringComparison.Ordinal);
            var linkedGames = _games.Where(g => string.Equals(g.AssignedProfileId, profile.Id, StringComparison.Ordinal)).ToList();
            var companions = _profileEngine.ParseCompanionApps(profile);
            var bgRules = _profileEngine.ParseBackgroundRules(profile);
            var metrics = _profileEngine.ParseTrackedMetrics(profile);

            var powerLabel = string.IsNullOrWhiteSpace(profile.TargetPowerPlanGuid)
                ? "System unchanged"
                : profile.PowerPlanApproved
                    ? $"Approved ({ResolvePlanFriendlyName(profile.TargetPowerPlanGuid)})"
                    : $"Pending approval ({ResolvePlanFriendlyName(profile.TargetPowerPlanGuid)})";

            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock
            {
                Text = profile.Summary,
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = $"Sampling: {profile.SamplingPreset} ({AppOptions.GetRecommendedIntervalMs(profile.SamplingPreset)} ms)  •  Metrics: {string.Join(", ", metrics)}  •  Power Plan: {powerLabel}",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = $"Linked games: {(profile.IsDefault ? "Fallback default" : linkedGames.Count.ToString(CultureInfo.InvariantCulture))}  •  Companion apps: {companions.Count}  •  Background allowlist rules: {bgRules.Count}",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            var captured = profile;

            if (isActive)
            {
                var deactBtn = new Button
                {
                    Content = "Deactivate & Restore",
                    Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
                };
                deactBtn.Click += OnDeactivateActiveClick;
                actions.Children.Add(deactBtn);
            }
            else
            {
                var activateBtn = new Button
                {
                    Content = "Activate",
                    Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
                    IsEnabled = profile.IsEnabled,
                };
                activateBtn.Click += async (_, _) => await ActivateProfileWithFeedbackAsync(captured.Id);
                actions.Children.Add(activateBtn);
            }

            var editBtn = new Button
            {
                Content = "Edit Profile",
                Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
            };
            editBtn.Click += async (_, _) =>
            {
                await LoadProfileIntoEditorAsync(captured);
                SubNavBar.SelectTab("editor");
            };
            actions.Children.Add(editBtn);

            var dupBtn = new Button
            {
                Content = "Duplicate",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
            };
            dupBtn.Click += async (_, _) =>
            {
                var dup = await _profileEngine.DuplicateProfileAsync(captured.Id);
                if (dup.IsSuccess && dup.Value is not null)
                {
                    _toastService.Show("Profile Duplicated", $"Created '{dup.Value.Name}' (explicit approvals reset for safety).", DiagnosticSeverity.Healthy);
                    await LoadStateAsync();
                }
            };
            actions.Children.Add(dupBtn);

            if (!profile.IsDefault)
            {
                var delBtn = new Button
                {
                    Content = "Delete",
                    Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                };
                delBtn.Click += async (_, _) => await DeleteProfileAsync(captured);
                actions.Children.Add(delBtn);
            }

            body.Children.Add(actions);

            var chipText = isActive ? "ACTIVE" : !profile.IsEnabled ? "DISABLED" : profile.IsDefault ? "DEFAULT" : "READY";
            var chipTone = isActive ? StatusChipTone.Healthy : !profile.IsEnabled ? StatusChipTone.Warning : StatusChipTone.Neutral;

            ProfilesListHost.Children.Add(new SurfaceCard
            {
                Title = profile.Name,
                Subtitle = profile.IsDefault ? "Protected Global Default Baseline" : "Custom Per-Game Profile",
                IconGlyph = "\uE77B",
                HeaderRight = new StatusChip { Text = chipText, Tone = chipTone },
                CardContent = body,
            });
        }
    }

    private async Task LoadProfileIntoEditorAsync(PersistedProfileRecord profile)
    {
        _editingProfileId = profile.Id;
        _editingCreatedUtc = profile.CreatedUtc;

        EditorNameBox.Text = profile.Name;
        EditorNameBox.IsReadOnly = profile.IsDefault;
        EditorSummaryBox.Text = profile.Summary;
        EditorEnabledToggle.IsOn = profile.IsEnabled;
        EditorPresetCombo.SelectedIndex = (int)profile.SamplingPreset;
        EditorAutoRecordCheck.IsChecked = profile.AutoRecordSession;

        var metrics = _profileEngine.ParseTrackedMetrics(profile).ToHashSet(StringComparer.OrdinalIgnoreCase);
        MetricCpuCheck.IsChecked = metrics.Contains("CPU");
        MetricGpuCheck.IsChecked = metrics.Contains("GPU");
        MetricMemoryCheck.IsChecked = metrics.Contains("Memory");
        MetricStorageCheck.IsChecked = metrics.Contains("Storage");
        MetricTempCheck.IsChecked = metrics.Contains("Temperatures");
        MetricFansCheck.IsChecked = metrics.Contains("Fans");

        var notifs = _profileEngine.ParseNotifications(profile);
        NotifyThermalCheck.IsChecked = notifs.ThermalAlerts;
        NotifyMemoryCheck.IsChecked = notifs.MemoryPressureAlerts;
        NotifySuppressCheck.IsChecked = notifs.SuppressNonCriticalDuringGame;

        var planIndex = 0;
        if (!string.IsNullOrWhiteSpace(profile.TargetPowerPlanGuid) &&
            Guid.TryParse(profile.TargetPowerPlanGuid, out var targetGuid))
        {
            var foundIdx = _availablePlans.FindIndex(p => p.SchemeGuid == targetGuid);
            if (foundIdx >= 0)
            {
                planIndex = foundIdx + 1;
            }
        }

        EditorPowerPlanCombo.SelectedIndex = planIndex;
        EditorPowerPlanApprovedCheck.IsChecked = profile.PowerPlanApproved;

        _editingCompanions = _profileEngine.ParseCompanionApps(profile).ToList();
        _editingBgRules = _profileEngine.ParseBackgroundRules(profile).ToList();
        _editingLinkedGameIds = _games
            .Where(g => string.Equals(g.AssignedProfileId, profile.Id, StringComparison.Ordinal))
            .Select(g => g.Id)
            .ToHashSet(StringComparer.Ordinal);

        RenderEditorCompanions();
        RenderEditorBackgroundRules();
        RenderEditorLinkedGames(profile.IsDefault);
        await RenderEditorPreviewAsync(profile.Id);
    }

    private void RenderEditorLinkedGames(bool isGlobalDefault)
    {
        EditorLinkedGamesHost.Children.Clear();
        if (isGlobalDefault)
        {
            EditorLinkedGamesHost.Children.Add(new TextBlock
            {
                Text = "The Global Default Profile automatically applies as the baseline fallback for every game that does not have a custom profile assigned.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var activeGames = _games.Where(g => !g.IsIgnored).ToList();
        if (activeGames.Count == 0)
        {
            EditorLinkedGamesHost.Children.Add(new TextBlock
            {
                Text = "No active games indexed yet. Add or scan games in Game Library to link them to this profile.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var game in activeGames)
        {
            var cb = new CheckBox
            {
                Content = $"{game.Title} ({game.Launcher})",
                IsChecked = _editingLinkedGameIds.Contains(game.Id),
            };
            var capturedId = game.Id;
            cb.Checked += (_, _) => _editingLinkedGameIds.Add(capturedId);
            cb.Unchecked += (_, _) => _editingLinkedGameIds.Remove(capturedId);
            EditorLinkedGamesHost.Children.Add(cb);
        }
    }

    private void RenderEditorCompanions()
    {
        EditorCompanionsHost.Children.Clear();
        if (_editingCompanions.Count == 0)
        {
            EditorCompanionsHost.Children.Add(new TextBlock
            {
                Text = "No companion apps configured for this profile.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            });
            return;
        }

        for (var i = 0; i < _editingCompanions.Count; i++)
        {
            var app = _editingCompanions[i];
            var idx = i;
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var row = new SensorRow
            {
                IconGlyph = "\uEA86",
                Label = app.DisplayName,
                SourceLabel = $"{app.ExecutablePath}  •  {(app.CloseGracefullyOnExit ? "Graceful close on exit" : "Leave open on exit")}",
                ValueDisplay = app.IsApproved ? "APPROVED" : "UNAPPROVED",
            };
            Grid.SetColumn(row, 0);

            var rm = new Button { Content = "Remove", Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"], VerticalAlignment = VerticalAlignment.Center };
            rm.Click += (_, _) =>
            {
                _editingCompanions.RemoveAt(idx);
                RenderEditorCompanions();
            };
            Grid.SetColumn(rm, 1);

            grid.Children.Add(row);
            grid.Children.Add(rm);
            EditorCompanionsHost.Children.Add(grid);
        }
    }

    private void RenderEditorBackgroundRules()
    {
        EditorBackgroundRulesHost.Children.Clear();
        if (_editingBgRules.Count == 0)
        {
            EditorBackgroundRulesHost.Children.Add(new TextBlock
            {
                Text = "No background application allowlist rules configured.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            });
            return;
        }

        for (var i = 0; i < _editingBgRules.Count; i++)
        {
            var rule = _editingBgRules[i];
            var idx = i;
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var modeText = rule.Mode == BackgroundRuleMode.NotifyOnly
                ? "Notify Only (Safe)"
                : "Graceful Close + Relaunch";

            var row = new SensorRow
            {
                IconGlyph = "\uE838",
                Label = rule.ProcessName,
                SourceLabel = string.IsNullOrWhiteSpace(rule.ExecutablePath) ? modeText : $"{modeText}  •  Relaunch: {rule.ExecutablePath}",
                ValueDisplay = rule.Mode == BackgroundRuleMode.NotifyOnly ? "SAFE" : (rule.IsApproved ? "APPROVED" : "UNAPPROVED"),
            };
            Grid.SetColumn(row, 0);

            var rm = new Button { Content = "Remove", Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"], VerticalAlignment = VerticalAlignment.Center };
            rm.Click += (_, _) =>
            {
                _editingBgRules.RemoveAt(idx);
                RenderEditorBackgroundRules();
            };
            Grid.SetColumn(rm, 1);

            grid.Children.Add(row);
            grid.Children.Add(rm);
            EditorBackgroundRulesHost.Children.Add(grid);
        }
    }

    private async Task RenderEditorPreviewAsync(string? profileId)
    {
        EditorPreviewHost.Children.Clear();
        if (string.IsNullOrWhiteSpace(profileId))
        {
            EditorPreviewHost.Children.Add(new TextBlock
            {
                Text = "Save this new profile first to inspect its live capability-checked action preview.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var previewResult = await _profileEngine.BuildActivationPreviewAsync(profileId);
        if (previewResult.IsFailure || previewResult.Value is null)
        {
            EditorPreviewHost.Children.Add(new TextBlock
            {
                Text = previewResult.Error?.Message ?? "Preview unavailable.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            });
            return;
        }

        foreach (var act in previewResult.Value.Actions)
        {
            var status = act.WillExecute ? "WILL APPLY" : "SKIPPED";
            var detail = act.BlockReason is not null
                ? $"{act.CurrentValue} → {act.ProposedValue}  •  {act.BlockReason}"
                : $"{act.CurrentValue} → {act.ProposedValue}  •  {act.ReversibilityNote}";

            EditorPreviewHost.Children.Add(new SensorRow
            {
                IconGlyph = act.WillExecute ? "\uE73E" : "\uE946",
                Label = act.TargetDisplay,
                SourceLabel = detail,
                ValueDisplay = status,
            });
        }
    }

    private void RenderRestorationHistory()
    {
        RestorationListHost.Children.Clear();
        if (_journalHistory.Count == 0)
        {
            RestorationListHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE81C",
                Title = "No Restoration Journal Entries Yet",
                Description = "When reversible profile actions run, every original value, applied state, and restored timestamp is recorded durably in SQLite WAL and displayed here.",
                StatusText = "CLEAN STATE",
                StatusTone = StatusChipTone.Healthy,
            });
            return;
        }

        foreach (var rec in _journalHistory)
        {
            var stamp = rec.AppliedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var restoredStamp = rec.RestoredUtc.HasValue
                ? $"  •  Restored {rec.RestoredUtc.Value.ToLocalTime():HH:mm:ss}"
                : string.Empty;
            var err = !string.IsNullOrWhiteSpace(rec.ErrorMessage) ? $"  •  {rec.ErrorMessage}" : string.Empty;

            RestorationListHost.Children.Add(new SensorRow
            {
                IconGlyph = rec.State == ProfileJournalStates.RestoreFailed ? "\uEA39" : rec.State == ProfileJournalStates.Applied ? "\uE7BA" : "\uE73E",
                Label = $"{rec.ActionType} — {rec.TargetKey}",
                SourceLabel = $"Original: {rec.OriginalValue}  →  Applied: {rec.AppliedValue}  •  {stamp}{restoredStamp}{err}",
                ValueDisplay = rec.State.ToUpperInvariant(),
            });
        }
    }

    private async Task<PersistedProfileRecord?> SaveCurrentEditorProfileAsync()
    {
        var metrics = new List<string>();
        if (MetricCpuCheck.IsChecked == true)
        {
            metrics.Add("CPU");
        }

        if (MetricGpuCheck.IsChecked == true)
        {
            metrics.Add("GPU");
        }

        if (MetricMemoryCheck.IsChecked == true)
        {
            metrics.Add("Memory");
        }

        if (MetricStorageCheck.IsChecked == true)
        {
            metrics.Add("Storage");
        }

        if (MetricTempCheck.IsChecked == true)
        {
            metrics.Add("Temperatures");
        }

        if (MetricFansCheck.IsChecked == true)
        {
            metrics.Add("Fans");
        }

        var notifs = new ProfileNotificationPreferences(
            ThermalAlerts: NotifyThermalCheck.IsChecked == true,
            MemoryPressureAlerts: NotifyMemoryCheck.IsChecked == true,
            SuppressNonCriticalDuringGame: NotifySuppressCheck.IsChecked == true);

        string? selectedPowerGuid = null;
        if (EditorPowerPlanCombo.SelectedIndex > 0 && EditorPowerPlanCombo.SelectedIndex <= _availablePlans.Count)
        {
            selectedPowerGuid = _availablePlans[EditorPowerPlanCombo.SelectedIndex - 1].SchemeGuid.ToString("D");
        }

        var isDefault = string.Equals(_editingProfileId, "global-default", StringComparison.Ordinal);
        var record = new PersistedProfileRecord(
            Id: _editingProfileId ?? $"profile-{Guid.NewGuid():N}",
            Name: EditorNameBox.Text,
            Summary: EditorSummaryBox.Text,
            SamplingPreset: (MonitoringPreset)Math.Clamp(EditorPresetCombo.SelectedIndex, 0, 2),
            IsDefault: isDefault,
            AutoRecordSession: EditorAutoRecordCheck.IsChecked == true,
            TargetPowerPlanGuid: selectedPowerGuid,
            PowerPlanApproved: selectedPowerGuid is not null && EditorPowerPlanApprovedCheck.IsChecked == true,
            CreatedUtc: _editingCreatedUtc,
            UpdatedUtc: DateTimeOffset.UtcNow,
            IsEnabled: EditorEnabledToggle.IsOn,
            TrackedMetricsJson: _profileEngine.SerializeTrackedMetrics(metrics),
            NotificationsJson: _profileEngine.SerializeNotifications(notifs),
            CompanionAppsJson: _profileEngine.SerializeCompanionApps(_editingCompanions),
            BackgroundRulesJson: _profileEngine.SerializeBackgroundRules(_editingBgRules));

        var saved = await _profileEngine.SaveProfileAsync(record);
        if (saved.IsFailure || saved.Value is null)
        {
            _toastService.Show("Profile Validation Failed", saved.Error?.Message ?? "Unable to save profile.", DiagnosticSeverity.Warning);
            return null;
        }

        var savedProfile = saved.Value;
        _editingProfileId = savedProfile.Id;

        if (!savedProfile.IsDefault)
        {
            foreach (var game in _games.Where(g => !g.IsIgnored))
            {
                var shouldLink = _editingLinkedGameIds.Contains(game.Id);
                var currentlyLinked = string.Equals(game.AssignedProfileId, savedProfile.Id, StringComparison.Ordinal);
                if (shouldLink && !currentlyLinked)
                {
                    await _profileEngine.AssignProfileToGameAsync(game.Id, savedProfile.Id);
                }
                else if (!shouldLink && currentlyLinked)
                {
                    await _profileEngine.AssignProfileToGameAsync(game.Id, null);
                }
            }
        }

        await LoadStateAsync();
        await RenderEditorPreviewAsync(savedProfile.Id);
        return savedProfile;
    }

    private async Task ActivateProfileWithFeedbackAsync(string profileId)
    {
        var result = await _profileEngine.ActivateProfileAsync(profileId, ProfileActivationTrigger.Manual);
        if (result.IsSuccess && result.Value is not null)
        {
            var note = result.Value.ExecutionNotices.Count > 0
                ? $" ({result.Value.ExecutionNotices[0]})"
                : string.Empty;
            _toastService.Show(
                "Profile Activated",
                $"'{result.Value.ProfileName}' is active with {result.Value.ActiveJournalEntryIds.Count} journaled reversible action(s).{note}",
                DiagnosticSeverity.Healthy);
            await LoadStateAsync();
        }
        else
        {
            _toastService.Show("Profile Activation Blocked", result.Error?.Message ?? "Could not activate profile.", DiagnosticSeverity.Warning);
        }
    }

    private async Task RunRecoveryAsync(bool includeConflicts)
    {
        var result = await _profileEngine.RecoverUnfinishedJournalAsync(includeConflicts);
        if (result.IsSuccess && result.Value is not null)
        {
            var r = result.Value;
            var severity = r.FailedCount > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Healthy;
            _toastService.Show(
                "Profile Recovery Complete",
                $"Restored {r.RestoredCount}, already original {r.AlreadyRestoredCount}, skipped conflicts {r.SkippedConflictCount}, failed {r.FailedCount}.",
                severity);
            await LoadStateAsync();
        }
    }

    private async Task DeleteProfileAsync(PersistedProfileRecord profile)
    {
        var options = await _settingsStore.LoadAsync();
        if (options.ConfirmDestructiveActions)
        {
            var ok = await _dialogService.ShowConfirmationAsync(
                $"Delete '{profile.Name}'?",
                "Linked games will fall back to the Global Default Profile. Existing restoration journal history is preserved.",
                "Delete Profile");
            if (!ok)
            {
                return;
            }
        }

        var res = await _profileEngine.DeleteProfileAsync(profile.Id);
        if (res.IsSuccess)
        {
            if (string.Equals(_editingProfileId, profile.Id, StringComparison.Ordinal))
            {
                _editingProfileId = null;
            }

            _toastService.Show("Profile Deleted", $"Deleted profile '{profile.Name}'.", DiagnosticSeverity.Information);
            await LoadStateAsync();
        }
    }

    private string ResolvePlanFriendlyName(string guidText)
    {
        if (Guid.TryParse(guidText, out var parsed))
        {
            var match = _availablePlans.FirstOrDefault(p => p.SchemeGuid == parsed);
            if (match is not null)
            {
                return match.FriendlyName;
            }
        }

        return guidText;
    }

    private async void OnSaveProfileClick(object sender, RoutedEventArgs e)
    {
        var saved = await SaveCurrentEditorProfileAsync();
        if (saved is not null)
        {
            _toastService.Show("Profile Saved", $"Saved '{saved.Name}' to local SQLite storage.", DiagnosticSeverity.Healthy);
        }
    }

    private async void OnSaveAndActivateClick(object sender, RoutedEventArgs e)
    {
        var saved = await SaveCurrentEditorProfileAsync();
        if (saved is not null)
        {
            await ActivateProfileWithFeedbackAsync(saved.Id);
            SubNavBar.SelectTab("overview");
        }
    }

    private async void OnDeactivateActiveClick(object sender, RoutedEventArgs e)
    {
        var res = await _profileEngine.DeactivateActiveProfileAsync("ManualDeactivation");
        if (res.IsSuccess && res.Value is not null)
        {
            var r = res.Value;
            _toastService.Show(
                "Profile Deactivated & Restored",
                $"Restored {r.RestoredCount} tracked setting(s) ({r.FailedCount} failed).",
                r.FailedCount > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Healthy);
            await LoadStateAsync();
        }
    }

    private async void OnRestoreAllNowClick(object sender, RoutedEventArgs e)
    {
        if (_profileEngine.ActiveProfile is not null)
        {
            await _profileEngine.DeactivateActiveProfileAsync("ManualRestoreAll");
        }

        if (_pendingRecovery.Count > 0)
        {
            await _profileEngine.RecoverUnfinishedJournalAsync(includeConflictingEntries: false);
        }

        _toastService.Show("Restoration Complete", "Checked and restored all safe tracked profile settings.", DiagnosticSeverity.Healthy);
        await LoadStateAsync();
    }

    private async void OnBrowseCompanionExeClick(object sender, RoutedEventArgs e)
    {
        var picked = await _filePicker.PickExecutableAsync();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            NewCompanionPathBox.Text = picked;
        }
    }

    private void OnAddCompanionAppClick(object sender, RoutedEventArgs e)
    {
        var rawPath = NewCompanionPathBox.Text.Trim();
        var check = _profileEngine.ValidateCompanionAppPath(rawPath);
        if (check.IsFailure)
        {
            _toastService.Show("Companion App Rejected", check.Error?.Message ?? "Invalid path.", DiagnosticSeverity.Warning);
            return;
        }

        var rule = new CompanionAppRule(
            ExecutablePath: Path.GetFullPath(rawPath),
            DisplayName: Path.GetFileNameWithoutExtension(rawPath),
            Arguments: null,
            CloseGracefullyOnExit: NewCompanionCloseCheck.IsChecked == true,
            IsApproved: NewCompanionApproveCheck.IsChecked == true);

        _editingCompanions.Add(rule);
        NewCompanionPathBox.Text = string.Empty;
        RenderEditorCompanions();
    }

    private async void OnBrowseBgRuleExeClick(object sender, RoutedEventArgs e)
    {
        var picked = await _filePicker.PickExecutableAsync();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            NewBgExePathBox.Text = picked;
            if (string.IsNullOrWhiteSpace(NewBgProcessBox.Text))
            {
                NewBgProcessBox.Text = Path.GetFileName(picked);
            }
        }
    }

    private void OnAddBackgroundRuleClick(object sender, RoutedEventArgs e)
    {
        var procName = NewBgProcessBox.Text.Trim();
        var exePath = string.IsNullOrWhiteSpace(NewBgExePathBox.Text) ? null : NewBgExePathBox.Text.Trim();
        var check = _profileEngine.ValidateBackgroundRuleTarget(procName, exePath);
        if (check.IsFailure)
        {
            _toastService.Show("Protected Process Guardrail", check.Error?.Message ?? "Blocked by safety denylist.", DiagnosticSeverity.Warning);
            return;
        }

        var mode = NewBgModeCombo.SelectedIndex == 1
            ? BackgroundRuleMode.GracefulCloseAndRelaunch
            : BackgroundRuleMode.NotifyOnly;

        if (mode == BackgroundRuleMode.GracefulCloseAndRelaunch &&
            (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)))
        {
            _toastService.Show(
                "Restoration Path Required",
                "Graceful Close + Relaunch requires a verified local .exe path so the app can be restored on exit. Use 'Notify Only' if no executable path is available.",
                DiagnosticSeverity.Warning);
            return;
        }

        _editingBgRules.Add(new BackgroundAppRule(
            ProcessName: Path.GetFileName(procName),
            ExecutablePath: exePath,
            Mode: mode,
            IsApproved: mode == BackgroundRuleMode.GracefulCloseAndRelaunch));

        NewBgProcessBox.Text = string.Empty;
        NewBgExePathBox.Text = string.Empty;
        RenderEditorBackgroundRules();
    }

    private async void OnCreateProfileClick(object sender, RoutedEventArgs e)
    {
        _editingProfileId = null;
        _editingCreatedUtc = default;
        _editingCompanions = [];
        _editingBgRules = [];
        _editingLinkedGameIds = new HashSet<string>(StringComparer.Ordinal);

        EditorNameBox.IsReadOnly = false;
        EditorNameBox.Text = string.Empty;
        EditorSummaryBox.Text = string.Empty;
        EditorEnabledToggle.IsOn = true;
        EditorPresetCombo.SelectedIndex = 0;
        EditorAutoRecordCheck.IsChecked = false;
        EditorPowerPlanCombo.SelectedIndex = 0;
        EditorPowerPlanApprovedCheck.IsChecked = false;

        RenderEditorCompanions();
        RenderEditorBackgroundRules();
        RenderEditorLinkedGames(isGlobalDefault: false);
        await RenderEditorPreviewAsync(null);
        SubNavBar.SelectTab("editor");
    }

    private void OnBackToOverviewClick(object sender, RoutedEventArgs e) => SubNavBar.SelectTab("overview");
}
