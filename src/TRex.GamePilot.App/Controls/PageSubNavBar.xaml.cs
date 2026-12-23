using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TRex.GamePilot.App.Controls;

public sealed record SubTabItem(string Key, string Label);

public sealed partial class PageSubNavBar : UserControl
{
    private readonly List<(string Key, Button Button)> _buttons = [];
    private string _selectedKey = string.Empty;

    public PageSubNavBar()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? SelectionChanged;

    public string SelectedKey => _selectedKey;

    public void SetTabs(IReadOnlyList<SubTabItem> items, string? initialKey = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        TabsHost.Children.Clear();
        _buttons.Clear();

        foreach (var item in items)
        {
            var button = new Button
            {
                Content = item.Label,
                Padding = new Thickness(12, 6, 12, 6),
                MinHeight = 30,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                UseSystemFocusVisuals = true,
            };

            AutomationProperties.SetName(button, item.Label);
            AutomationProperties.SetAutomationId(button, $"SubTab_{item.Key}");

            var tabKey = item.Key;
            button.Click += (_, _) => SelectTab(tabKey, raiseEvent: true);

            TabsHost.Children.Add(button);
            _buttons.Add((tabKey, button));
        }

        var target = initialKey ?? (items.Count > 0 ? items[0].Key : string.Empty);
        SelectTab(target, raiseEvent: false);
    }

    public void SelectTab(string key, bool raiseEvent = true)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        _selectedKey = key;
        var resources = Application.Current.Resources;
        var activeBg = resources["AccentPrimaryBrush"] as Brush;
        var activeBorder = resources["AccentSecondaryBrush"] as Brush;
        var primaryText = resources["TextPrimaryBrush"] as Brush;
        var secondaryText = resources["TextSecondaryBrush"] as Brush;

        foreach (var (tabKey, button) in _buttons)
        {
            var isActive = string.Equals(tabKey, _selectedKey, StringComparison.Ordinal);
            button.Background = isActive ? activeBg : new SolidColorBrush(Colors.Transparent);
            button.BorderBrush = isActive ? activeBorder : new SolidColorBrush(Colors.Transparent);
            button.Foreground = isActive ? primaryText : secondaryText;
            button.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium;
        }

        if (raiseEvent)
        {
            SelectionChanged?.Invoke(this, _selectedKey);
        }
    }
}
