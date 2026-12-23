using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TRex.GamePilot.App.Controls;

public sealed partial class EmptyStateView : UserControl
{
    public static readonly DependencyProperty IconGlyphProperty = DependencyProperty.Register(
        nameof(IconGlyph), typeof(string), typeof(EmptyStateView), new PropertyMetadata("\uE946", OnChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(EmptyStateView), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(EmptyStateView), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(
        nameof(StatusText), typeof(string), typeof(EmptyStateView), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty StatusToneProperty = DependencyProperty.Register(
        nameof(StatusTone), typeof(StatusChipTone), typeof(EmptyStateView), new PropertyMetadata(StatusChipTone.Neutral, OnChanged));

    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
        nameof(IsLoading), typeof(bool), typeof(EmptyStateView), new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty ActionLabelProperty = DependencyProperty.Register(
        nameof(ActionLabel), typeof(string), typeof(EmptyStateView), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand), typeof(ICommand), typeof(EmptyStateView), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty ActionCommandParameterProperty = DependencyProperty.Register(
        nameof(ActionCommandParameter), typeof(object), typeof(EmptyStateView), new PropertyMetadata(null, OnChanged));

    public EmptyStateView()
    {
        InitializeComponent();
        ApplyVisuals();
    }

    public string IconGlyph
    {
        get => (string)GetValue(IconGlyphProperty);
        set => SetValue(IconGlyphProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string StatusText
    {
        get => (string)GetValue(StatusTextProperty);
        set => SetValue(StatusTextProperty, value);
    }

    public StatusChipTone StatusTone
    {
        get => (StatusChipTone)GetValue(StatusToneProperty);
        set => SetValue(StatusToneProperty, value);
    }

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public string ActionLabel
    {
        get => (string)GetValue(ActionLabelProperty);
        set => SetValue(ActionLabelProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => (ICommand?)GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    public object? ActionCommandParameter
    {
        get => GetValue(ActionCommandParameterProperty);
        set => SetValue(ActionCommandParameterProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyStateView view)
        {
            view.ApplyVisuals();
        }
    }

    private void ApplyVisuals()
    {
        StateIcon.Glyph = IconGlyph ?? string.Empty;
        TitleText.Text = Title ?? string.Empty;
        DescriptionText.Text = Description ?? string.Empty;

        IconBadge.Visibility = IsLoading ? Visibility.Collapsed : Visibility.Visible;
        LoadingSpinner.IsActive = IsLoading;
        LoadingSpinner.Visibility = IsLoading ? Visibility.Visible : Visibility.Collapsed;

        var hasStatus = !string.IsNullOrWhiteSpace(StatusText);
        StateChip.Visibility = hasStatus ? Visibility.Visible : Visibility.Collapsed;
        StateChip.Text = StatusText ?? string.Empty;
        StateChip.Tone = StatusTone;

        var hasAction = !string.IsNullOrWhiteSpace(ActionLabel);
        ActionPanel.Visibility = hasAction ? Visibility.Visible : Visibility.Collapsed;
        PrimaryActionButton.Content = ActionLabel ?? string.Empty;
        PrimaryActionButton.IsEnabled = ActionCommand?.CanExecute(ActionCommandParameter) ?? false;
    }

    private void OnActionButtonClick(object sender, RoutedEventArgs e)
    {
        if (ActionCommand?.CanExecute(ActionCommandParameter) == true)
        {
            ActionCommand.Execute(ActionCommandParameter);
        }
    }
}
