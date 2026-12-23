using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.Core.Navigation;

namespace TRex.GamePilot.App.Controls;

public sealed partial class SidebarNavItem : UserControl
{
    public static readonly DependencyProperty RouteProperty = DependencyProperty.Register(
        nameof(Route), typeof(NavigationRoute), typeof(SidebarNavItem), new PropertyMetadata(NavigationRoute.Overview));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(SidebarNavItem), new PropertyMetadata(string.Empty, OnVisualChanged));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(SidebarNavItem), new PropertyMetadata(string.Empty, OnVisualChanged));

    public static readonly DependencyProperty TooltipTextProperty = DependencyProperty.Register(
        nameof(TooltipText), typeof(string), typeof(SidebarNavItem), new PropertyMetadata(string.Empty, OnVisualChanged));

    public static readonly DependencyProperty ItemAutomationIdProperty = DependencyProperty.Register(
        nameof(ItemAutomationId), typeof(string), typeof(SidebarNavItem), new PropertyMetadata(string.Empty, OnVisualChanged));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(SidebarNavItem), new PropertyMetadata(false, OnVisualChanged));

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(SidebarNavItem), new PropertyMetadata(false, OnVisualChanged));

    public static readonly DependencyProperty BadgeCountProperty = DependencyProperty.Register(
        nameof(BadgeCount), typeof(int), typeof(SidebarNavItem), new PropertyMetadata(0, OnVisualChanged));

    public SidebarNavItem()
    {
        InitializeComponent();
        ApplyVisualState();
    }

    public event EventHandler<NavigationRoute>? Invoked;

    public NavigationRoute Route
    {
        get => (NavigationRoute)GetValue(RouteProperty);
        set => SetValue(RouteProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string TooltipText
    {
        get => (string)GetValue(TooltipTextProperty);
        set => SetValue(TooltipTextProperty, value);
    }

    public string ItemAutomationId
    {
        get => (string)GetValue(ItemAutomationIdProperty);
        set => SetValue(ItemAutomationIdProperty, value);
    }

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public int BadgeCount
    {
        get => (int)GetValue(BadgeCountProperty);
        set => SetValue(BadgeCountProperty, value);
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SidebarNavItem item)
        {
            item.ApplyVisualState();
        }
    }

    private void OnNavButtonClick(object sender, RoutedEventArgs e)
    {
        Invoked?.Invoke(this, Route);
    }

    private void ApplyVisualState()
    {
        ItemIcon.Glyph = Glyph ?? string.Empty;
        ItemLabel.Text = Title ?? string.Empty;
        ItemLabel.Visibility = IsCompact ? Visibility.Collapsed : Visibility.Visible;

        NavButton.Padding = IsCompact ? new Thickness(4, 7, 4, 7) : new Thickness(8, 7, 10, 7);
        NavButton.HorizontalContentAlignment = IsCompact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

        var tip = string.IsNullOrWhiteSpace(TooltipText) ? Title : TooltipText;
        ToolTipService.SetToolTip(NavButton, tip);
        AutomationProperties.SetName(NavButton, Title ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(ItemAutomationId))
        {
            AutomationProperties.SetAutomationId(NavButton, ItemAutomationId);
        }

        BadgeBorder.Visibility = !IsCompact && BadgeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        BadgeText.Text = BadgeCount.ToString(System.Globalization.CultureInfo.InvariantCulture);

        ActiveBar.Visibility = IsSelected ? Visibility.Visible : Visibility.Collapsed;

        var resources = Application.Current.Resources;
        if (IsSelected)
        {
            if (resources.TryGetValue("NavSelectedBgBrush", out var bg) && bg is Brush bgBrush)
            {
                NavButton.Background = bgBrush;
            }

            if (resources.TryGetValue("NavSelectedBorderBrush", out var bd) && bd is Brush bdBrush)
            {
                NavButton.BorderBrush = bdBrush;
            }

            if (resources.TryGetValue("AccentSecondaryBrush", out var iconAccent) && iconAccent is Brush iconBrush)
            {
                ItemIcon.Foreground = iconBrush;
            }

            if (resources.TryGetValue("TextPrimaryBrush", out var fg) && fg is Brush fgBrush)
            {
                ItemLabel.Foreground = fgBrush;
            }

            ItemLabel.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }
        else
        {
            NavButton.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            NavButton.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

            if (resources.TryGetValue("TextSecondaryBrush", out var fg) && fg is Brush fgBrush)
            {
                ItemIcon.Foreground = fgBrush;
                ItemLabel.Foreground = fgBrush;
            }

            ItemLabel.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        }
    }
}
