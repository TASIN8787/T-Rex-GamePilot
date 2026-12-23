using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.App.Views;

public sealed partial class TroubleshootingPage : UserControl, IActivatablePage
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ILocalDatabaseService _databaseService;
    private readonly ITroubleshootingService _troubleshootingService;
    private readonly ISensorPollingService _pollingService;
    private readonly ISettingsStore _settingsStore;
    private readonly IFilePickerService _filePickerService;
    private readonly IAppDialogService _dialogService;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private readonly IReadOnlyList<TroubleshootingTopicDefinition> _topics;
    private readonly Dictionary<string, TextBox> _questionInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _userAnswers = new(StringComparer.Ordinal);

    private bool _isInitialized;
    private string _selectedTopicId = "thermal";
    private TroubleshootingSessionPlan? _activePlan;
    private int _currentStepIndex;

    public TroubleshootingPage(
        IWorkspacePageDataProvider dataProvider,
        ILocalDatabaseService databaseService,
        ITroubleshootingService troubleshootingService,
        ISensorPollingService pollingService,
        ISettingsStore settingsStore,
        IFilePickerService filePickerService,
        IAppDialogService dialogService,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _troubleshootingService = troubleshootingService ?? throw new ArgumentNullException(nameof(troubleshootingService));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _topics = _troubleshootingService.GetTopics();

        InitializeComponent();
        SubNavBar.SetTabs(
        [
            new("library", "Troubleshooting Library"),
            new("wizard", "Guided Wizard (5-Step)"),
            new("report", "Completion Report"),
        ], "library");
        SubNavBar.SelectionChanged += (_, key) => ApplySubTabVisibility(key);

        TroubleshootChip.Text = $"{_topics.Count} LIVE PLAYBOOKS";
        TroubleshootChip.Tone = StatusChipTone.Healthy;
        _isInitialized = true;

        RenderCategories(string.Empty);
    }

    public void SelectSubTab(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var normalized = key.Trim().ToLowerInvariant() switch
        {
            "library" => "library",
            "wizard" => "wizard",
            "report" or "summary" => "report",
            _ => "library",
        };

        SubNavBar.SelectTab(normalized);
        ApplySubTabVisibility(normalized);

        if (normalized == "wizard" && _activePlan is null)
        {
            _ = LaunchWizardForTopicAsync(_selectedTopicId);
        }
    }

    public void OnNavigatedTo()
    {
        // Library is immediately interactive; live evidence collects on wizard launch.
    }

    public void OnNavigatedFrom()
    {
        // Stateless outside active wizard interactions.
    }

    private void ApplySubTabVisibility(string key)
    {
        LibrarySection.Visibility = key == "library" ? Visibility.Visible : Visibility.Collapsed;
        WizardSection.Visibility = key == "wizard" ? Visibility.Visible : Visibility.Collapsed;
        ReportSection.Visibility = key == "report" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitialized)
        {
            return;
        }

        RenderCategories(CategorySearchBox.Text);
    }

    private void RenderCategories(string filter)
    {
        CategoriesGrid.Children.Clear();
        CategoriesGrid.RowDefinitions.Clear();

        var trimmed = filter.Trim();
        var items = string.IsNullOrEmpty(trimmed)
            ? _topics
            : _topics.Where(c =>
                c.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.Summary.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.FirstCheckGuidance.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();

        if (items.Count == 0)
        {
            CategoriesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var empty = new EmptyStateView
            {
                IconGlyph = "\uE721",
                Title = "No Matching Playbook",
                Description = $"No troubleshooting guide matched \"{trimmed}\".",
            };
            Grid.SetColumnSpan(empty, 2);
            CategoriesGrid.Children.Add(empty);
            return;
        }

        var rows = (int)Math.Ceiling(items.Count / 2.0);
        for (var r = 0; r < rows; r++)
        {
            CategoriesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < items.Count; i++)
        {
            var cat = items[i];
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock { Text = cat.Summary, Style = (Style)Application.Current.Resources["BodyTextStyle"], TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = $"First check: {cat.FirstCheckGuidance}", Style = (Style)Application.Current.Resources["CaptionTextStyle"], TextWrapping = TextWrapping.Wrap });

            var openWizardBtn = new Button
            {
                Content = "Open in Wizard",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0),
            };
            AutomationProperties.SetName(openWizardBtn, $"Open guided wizard for {cat.Title}");
            var capturedTopicId = cat.TopicId;
            openWizardBtn.Click += async (_, _) => await LaunchWizardForTopicAsync(capturedTopicId);
            body.Children.Add(openWizardBtn);

            var card = new SurfaceCard
            {
                Title = cat.Title,
                IconGlyph = cat.IconGlyph,
                CardContent = body,
            };
            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            CategoriesGrid.Children.Add(card);
        }
    }

    private async Task LaunchWizardForTopicAsync(string topicId)
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        if (_databaseService.CurrentHealth.State == DatabaseState.Uninitialized)
        {
            await _databaseService.InitializeAsync();
        }

        _selectedTopicId = topicId;
        _userAnswers.Clear();
        _currentStepIndex = 0;
        _activePlan = await _troubleshootingService.BuildGuidedSessionAsync(topicId, _userAnswers);

        RenderWizardStep();
        SubNavBar.SelectTab("wizard");
        ApplySubTabVisibility("wizard");
    }

    private void RenderWizardStep()
    {
        if (_activePlan is null || _activePlan.Steps.Count == 0)
        {
            return;
        }

        var step = _activePlan.Steps[Math.Clamp(_currentStepIndex, 0, _activePlan.Steps.Count - 1)];
        WizardHeaderCard.Title = $"Guided Troubleshooting — {_activePlan.Topic.Title}";
        WizardHeaderCard.Subtitle = $"Step {step.StepNumber} of {_activePlan.Steps.Count}: {step.Title}";
        WizardInstructionText.Text = step.Instruction;
        WizardSafetyBanner.Message = step.SafetyNotice;

        StepperHost.Children.Clear();
        for (var i = 0; i < _activePlan.Steps.Count; i++)
        {
            var s = _activePlan.Steps[i];
            var tone = i < _currentStepIndex
                ? StatusChipTone.Healthy
                : i == _currentStepIndex
                    ? StatusChipTone.Info
                    : StatusChipTone.Neutral;
            var chip = new StatusChip { Text = $"{s.StepNumber}. {s.Title}", Tone = tone };
            Grid.SetColumn(chip, i);
            StepperHost.Children.Add(chip);
        }

        // Focused context questions only on Step 1 (optional — user can skip straight to Step 2).
        WizardQuestionsPanel.Children.Clear();
        _questionInputs.Clear();
        if (_currentStepIndex == 0 && _activePlan.Topic.GuidedQuestions.Count > 0)
        {
            WizardQuestionsPanel.Visibility = Visibility.Visible;
            for (var qIdx = 0; qIdx < _activePlan.Topic.GuidedQuestions.Count; qIdx++)
            {
                var q = _activePlan.Topic.GuidedQuestions[qIdx];
                var key = $"Q{qIdx + 1}";
                var box = new TextBox
                {
                    Header = q,
                    PlaceholderText = "Optional note (leave blank to skip)...",
                    Text = _userAnswers.TryGetValue(key, out var existing) ? existing : string.Empty,
                };
                AutomationProperties.SetName(box, q);
                _questionInputs[key] = box;
                WizardQuestionsPanel.Children.Add(box);
            }
        }
        else
        {
            WizardQuestionsPanel.Visibility = Visibility.Collapsed;
        }

        WizardEvidencePanel.Children.Clear();
        foreach (var obs in step.VerifiedObservations)
        {
            WizardEvidencePanel.Children.Add(new SensorRow
            {
                IconGlyph = "\uE95E",
                Label = obs,
                ValueDisplay = "Observed",
            });
        }

        WizardCausesPanel.Children.Clear();
        foreach (var cause in step.PossibleOrSuspectedCauses)
        {
            WizardCausesPanel.Children.Add(new TextBlock
            {
                Text = $"• {cause}",
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
        }

        WizardRecommendationsPanel.Children.Clear();
        foreach (var rec in step.SafeRecommendations)
        {
            WizardRecommendationsPanel.Children.Add(new TextBlock
            {
                Text = $"• {rec}",
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
        }

        foreach (var action in step.OptionalProposedActions)
        {
            var captured = action;
            var actionBox = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
            actionBox.Children.Add(new TextBlock
            {
                Text = $"Optional Reversible Action: {action.Title}",
                Style = (Style)Application.Current.Resources["CardTitleTextStyle"],
            });
            actionBox.Children.Add(new TextBlock
            {
                Text = $"Exact Change: {action.ExactChangeDescription}  |  Risk: {action.RiskAssessment}",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            var approveBtn = new Button
            {
                Content = "Review & Approve...",
                Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(approveBtn, $"Review and approve optional action: {action.Title}");
            approveBtn.Click += async (_, _) => await ReviewAndApproveActionAsync(captured);
            actionBox.Children.Add(approveBtn);
            WizardRecommendationsPanel.Children.Add(actionBox);
        }

        WizardBackButton.IsEnabled = _currentStepIndex > 0;
        WizardNextButton.Content = _currentStepIndex >= _activePlan.Steps.Count - 1
            ? "Finish & View Summary"
            : $"Continue: {_activePlan.Steps[_currentStepIndex + 1].Title}";

        ReportTopicRow.ValueDisplay = _activePlan.Topic.Title;
        ReportFindingsRow.ValueDisplay = _activePlan.RelatedFindings.Count.ToString(CultureInfo.InvariantCulture);
        ExportSummaryPickerBtn.IsEnabled = true;
        QuickExportSummaryBtn.IsEnabled = true;
    }

    private async Task ReviewAndApproveActionAsync(DiagnosticProposedAction action)
    {
        var approved = await _dialogService.ShowConfirmationAsync(
            $"Approve Optional Action: {action.Title}?",
            $"Exact Change:\n{action.ExactChangeDescription}\n\nEvidence:\n{action.EvidenceReference}\n\nRisk:\n{action.RiskAssessment}",
            "Approve Action");

        if (!approved)
        {
            return;
        }

        if (string.Equals(action.ActionId, "enable-readonly-monitoring", StringComparison.OrdinalIgnoreCase))
        {
            var opts = await _settingsStore.LoadAsync();
            var saved = await _settingsStore.SaveAsync(opts with { MonitoringEnabled = true, MonitoringPreset = MonitoringPreset.LowResource, PollingIntervalMs = 2000 });
            if (saved.IsSuccess)
            {
                _pollingService.SetPreset(MonitoringPreset.LowResource, 2000);
                await _pollingService.StartAsync();
                _toastService.Show("Monitoring Enabled", "Low Resource read-only monitoring enabled after explicit approval.", DiagnosticSeverity.Healthy);
            }
        }
        else if (string.Equals(action.ActionId, "review-profile-recovery", StringComparison.OrdinalIgnoreCase))
        {
            _navigationService.NavigateTo(NavigationRoute.Profiles);
        }
    }

    private async void OnStartWizardClick(object sender, RoutedEventArgs e)
    {
        await LaunchWizardForTopicAsync(_selectedTopicId);
    }

    private async void OnWizardNextClick(object sender, RoutedEventArgs e)
    {
        if (_activePlan is null)
        {
            return;
        }

        if (_currentStepIndex == 0 && _questionInputs.Count > 0)
        {
            var changed = false;
            foreach (var kv in _questionInputs)
            {
                var val = kv.Value.Text.Trim();
                if (!string.IsNullOrEmpty(val))
                {
                    _userAnswers[kv.Key] = val;
                    changed = true;
                }
            }

            if (changed)
            {
                _activePlan = await _troubleshootingService.BuildGuidedSessionAsync(_selectedTopicId, _userAnswers);
            }
        }

        if (_currentStepIndex < _activePlan.Steps.Count - 1)
        {
            _currentStepIndex++;
            RenderWizardStep();
        }
        else
        {
            SubNavBar.SelectTab("report");
            ApplySubTabVisibility("report");
        }
    }

    private void OnWizardBackClick(object sender, RoutedEventArgs e)
    {
        if (_currentStepIndex > 0)
        {
            _currentStepIndex--;
            RenderWizardStep();
        }
    }

    private void OnExitWizardClick(object sender, RoutedEventArgs e)
    {
        _currentStepIndex = 0;
        SubNavBar.SelectTab("library");
        ApplySubTabVisibility("library");
    }

    private async void OnExportSummaryPickerClick(object sender, RoutedEventArgs e)
    {
        if (_activePlan is null)
        {
            return;
        }

        var suggested = $"gamepilot-troubleshooting-{_activePlan.Topic.TopicId}-{_activePlan.GeneratedUtc:yyyyMMdd-HHmmss}.json";
        var path = await _filePickerService.PickJsonSavePathAsync(suggested);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var res = await _troubleshootingService.ExportTroubleshootingSummaryAsync(_activePlan, path);
        if (res.IsSuccess && res.Value is not null)
        {
            _toastService.Show("Summary Exported", $"Saved redacted local summary to {res.Value.FilePath}.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Export Failed", res.Error?.Message ?? "Could not export summary.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnQuickExportSummaryClick(object sender, RoutedEventArgs e)
    {
        if (_activePlan is null)
        {
            return;
        }

        var res = await _troubleshootingService.ExportTroubleshootingSummaryAsync(_activePlan, destinationFilePath: null);
        if (res.IsSuccess && res.Value is not null)
        {
            _toastService.Show("Summary Exported", $"Saved redacted local summary to {res.Value.FilePath}.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Export Failed", res.Error?.Message ?? "Could not export summary.", DiagnosticSeverity.Warning);
        }
    }
}
