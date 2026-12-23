using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TRex.GamePilot.App.Controls;

public enum StatusChipTone
{
    Neutral = 0,
    Healthy = 1,
    Info = 2,
    Warning = 3,
    Critical = 4,
}

public sealed partial class StatusChip : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(StatusChip),
        new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone),
        typeof(StatusChipTone),
        typeof(StatusChip),
        new PropertyMetadata(StatusChipTone.Neutral, OnVisualPropertyChanged));

    public StatusChip()
    {
        InitializeComponent();
        ApplyVisualState();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public StatusChipTone Tone
    {
        get => (StatusChipTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatusChip chip)
        {
            chip.ApplyVisualState();
        }
    }

    private void ApplyVisualState()
    {
        var text = Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            PillBorder.Visibility = Visibility.Collapsed;
            LabelText.Text = string.Empty;
            AutomationProperties.SetName(this, string.Empty);
            return;
        }

        PillBorder.Visibility = Visibility.Visible;
        LabelText.Text = text;
        AutomationProperties.SetName(this, $"{Tone}: {text}");

        var resources = Application.Current.Resources;
        var (bgKey, borderKey, dotKey, textKey) = Tone switch
        {
            StatusChipTone.Healthy => ("StatusHealthyBgBrush", "StatusHealthyBorderBrush", "StatusHealthyBrush", "StatusHealthyBrush"),
            StatusChipTone.Info => ("StatusInfoBgBrush", "StatusInfoBorderBrush", "StatusInfoBrush", "StatusInfoBrush"),
            StatusChipTone.Warning => ("StatusWarningBgBrush", "StatusWarningBorderBrush", "StatusWarningBrush", "StatusWarningBrush"),
            StatusChipTone.Critical => ("StatusCriticalBgBrush", "StatusCriticalBorderBrush", "StatusCriticalBrush", "StatusCriticalBrush"),
            _ => ("StatusNeutralBgBrush", "StatusNeutralBorderBrush", "TextMutedBrush", "TextSecondaryBrush"),
        };

        if (resources.TryGetValue(bgKey, out var bg) && bg is Brush bgBrush)
        {
            PillBorder.Background = bgBrush;
        }

        if (resources.TryGetValue(borderKey, out var bd) && bd is Brush bdBrush)
        {
            PillBorder.BorderBrush = bdBrush;
        }

        if (resources.TryGetValue(dotKey, out var dt) && dt is Brush dtBrush)
        {
            StatusDot.Fill = dtBrush;
        }

        if (resources.TryGetValue(textKey, out var tx) && tx is Brush txBrush)
        {
            LabelText.Foreground = txBrush;
        }
    }
}
