using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TRex.GamePilot.App.Controls;

public sealed partial class SensorRow : UserControl
{
    public static readonly DependencyProperty IconGlyphProperty = DependencyProperty.Register(
        nameof(IconGlyph), typeof(string), typeof(SensorRow), new PropertyMetadata("\uE9CA", OnChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(SensorRow), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty SourceLabelProperty = DependencyProperty.Register(
        nameof(SourceLabel), typeof(string), typeof(SensorRow), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty ValueDisplayProperty = DependencyProperty.Register(
        nameof(ValueDisplay), typeof(string), typeof(SensorRow), new PropertyMetadata("—", OnChanged));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(SensorRow), new PropertyMetadata(string.Empty, OnChanged));

    public SensorRow()
    {
        InitializeComponent();
        ApplyVisuals();
    }

    public string IconGlyph
    {
        get => (string)GetValue(IconGlyphProperty);
        set => SetValue(IconGlyphProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string SourceLabel
    {
        get => (string)GetValue(SourceLabelProperty);
        set => SetValue(SourceLabelProperty, value);
    }

    public string ValueDisplay
    {
        get => (string)GetValue(ValueDisplayProperty);
        set => SetValue(ValueDisplayProperty, value);
    }

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SensorRow row)
        {
            row.ApplyVisuals();
        }
    }

    private void ApplyVisuals()
    {
        RowIcon.Glyph = IconGlyph ?? string.Empty;
        LabelText.Text = Label ?? string.Empty;
        SourceText.Text = SourceLabel ?? string.Empty;
        SourceText.Visibility = string.IsNullOrWhiteSpace(SourceLabel) ? Visibility.Collapsed : Visibility.Visible;
        ValueText.Text = ValueDisplay ?? "—";
        UnitText.Text = Unit ?? string.Empty;
        UnitText.Visibility = string.IsNullOrWhiteSpace(Unit) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, $"{Label}: {ValueDisplay} {Unit}".Trim());
    }
}
