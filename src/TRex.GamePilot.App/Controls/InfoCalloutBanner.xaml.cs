using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TRex.GamePilot.App.Controls;

public sealed partial class InfoCalloutBanner : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InfoCalloutBanner), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(InfoCalloutBanner), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(StatusChipTone), typeof(InfoCalloutBanner), new PropertyMetadata(StatusChipTone.Info, OnChanged));

    public InfoCalloutBanner()
    {
        InitializeComponent();
        ApplyVisuals();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public StatusChipTone Tone
    {
        get => (StatusChipTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InfoCalloutBanner banner)
        {
            banner.ApplyVisuals();
        }
    }

    private void ApplyVisuals()
    {
        TitleText.Text = Title ?? string.Empty;
        TitleText.Visibility = string.IsNullOrWhiteSpace(Title) ? Visibility.Collapsed : Visibility.Visible;
        MessageText.Text = Message ?? string.Empty;

        var resources = Application.Current.Resources;
        var (bgKey, borderKey, accentKey, glyph) = Tone switch
        {
            StatusChipTone.Healthy => ("StatusHealthyBgBrush", "StatusHealthyBorderBrush", "StatusHealthyBrush", "\uE73E"),
            StatusChipTone.Warning => ("StatusWarningBgBrush", "StatusWarningBorderBrush", "StatusWarningBrush", "\uE7BA"),
            StatusChipTone.Critical => ("StatusCriticalBgBrush", "StatusCriticalBorderBrush", "StatusCriticalBrush", "\uEA39"),
            StatusChipTone.Neutral => ("StatusNeutralBgBrush", "StatusNeutralBorderBrush", "TextSecondaryBrush", "\uE946"),
            _ => ("StatusInfoBgBrush", "StatusInfoBorderBrush", "StatusInfoBrush", "\uE946"),
        };

        BannerIcon.Glyph = glyph;
        if (resources.TryGetValue(bgKey, out var bg) && bg is Brush bgBrush)
        {
            BannerBorder.Background = bgBrush;
        }

        if (resources.TryGetValue(borderKey, out var bd) && bd is Brush bdBrush)
        {
            BannerBorder.BorderBrush = bdBrush;
        }

        if (resources.TryGetValue(accentKey, out var ac) && ac is Brush acBrush)
        {
            BannerIcon.Foreground = acBrush;
        }
    }
}
