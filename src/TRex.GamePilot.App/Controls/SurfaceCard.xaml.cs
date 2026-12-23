using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace TRex.GamePilot.App.Controls;

[ContentProperty(Name = nameof(CardContent))]
public sealed partial class SurfaceCard : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(SurfaceCard),
        new PropertyMetadata(string.Empty, OnHeaderChanged));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle),
        typeof(string),
        typeof(SurfaceCard),
        new PropertyMetadata(string.Empty, OnHeaderChanged));

    public static readonly DependencyProperty IconGlyphProperty = DependencyProperty.Register(
        nameof(IconGlyph),
        typeof(string),
        typeof(SurfaceCard),
        new PropertyMetadata(string.Empty, OnHeaderChanged));

    public static readonly DependencyProperty HeaderRightProperty = DependencyProperty.Register(
        nameof(HeaderRight),
        typeof(object),
        typeof(SurfaceCard),
        new PropertyMetadata(null, OnHeaderChanged));

    public static readonly DependencyProperty CardContentProperty = DependencyProperty.Register(
        nameof(CardContent),
        typeof(object),
        typeof(SurfaceCard),
        new PropertyMetadata(null, OnBodyChanged));

    public SurfaceCard()
    {
        InitializeComponent();
        UpdateHeaderVisibility();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string IconGlyph
    {
        get => (string)GetValue(IconGlyphProperty);
        set => SetValue(IconGlyphProperty, value);
    }

    public object? HeaderRight
    {
        get => GetValue(HeaderRightProperty);
        set => SetValue(HeaderRightProperty, value);
    }

    public object? CardContent
    {
        get => GetValue(CardContentProperty);
        set => SetValue(CardContentProperty, value);
    }

    private static void OnHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SurfaceCard card)
        {
            card.UpdateHeaderVisibility();
        }
    }

    private static void OnBodyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SurfaceCard card)
        {
            card.BodyPresenter.Content = e.NewValue;
        }
    }

    private void UpdateHeaderVisibility()
    {
        var hasTitle = !string.IsNullOrWhiteSpace(Title);
        var hasSubtitle = !string.IsNullOrWhiteSpace(Subtitle);
        var hasIcon = !string.IsNullOrWhiteSpace(IconGlyph);
        var hasRight = HeaderRight is not null;

        TitleText.Text = Title ?? string.Empty;
        TitleText.Visibility = hasTitle ? Visibility.Visible : Visibility.Collapsed;

        SubtitleText.Text = Subtitle ?? string.Empty;
        SubtitleText.Visibility = hasSubtitle ? Visibility.Visible : Visibility.Collapsed;

        HeaderIcon.Glyph = IconGlyph ?? string.Empty;
        HeaderIcon.Visibility = hasIcon ? Visibility.Visible : Visibility.Collapsed;

        HeaderRightPresenter.Content = HeaderRight;
        HeaderRow.Visibility = hasTitle || hasSubtitle || hasIcon || hasRight
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}
