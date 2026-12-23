using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.Core.Models;
using Windows.Foundation;
using Windows.UI;

namespace TRex.GamePilot.App.Controls;

public sealed partial class TelemetryChartFrame : UserControl
{
    private const double PlotPadY = 8.0;

    // Utilization palette: T-Rex Neon Lime + Electric Blue
    private static readonly Color UtilPrimaryColor = Color.FromArgb(0xFF, 0xA3, 0xE6, 0x35);
    private static readonly Color UtilSecondaryColor = Color.FromArgb(0xFF, 0x3B, 0x82, 0xF6);

    // Thermal palette: Warm Amber + Sky Cyan (instantly distinguishes thermal from load charts)
    private static readonly Color TempPrimaryColor = Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B);
    private static readonly Color TempSecondaryColor = Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8);

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(TelemetryChartFrame), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty PrimaryLegendProperty = DependencyProperty.Register(
        nameof(PrimaryLegend), typeof(string), typeof(TelemetryChartFrame), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty SecondaryLegendProperty = DependencyProperty.Register(
        nameof(SecondaryLegend), typeof(string), typeof(TelemetryChartFrame), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty UnitSuffixProperty = DependencyProperty.Register(
        nameof(UnitSuffix), typeof(string), typeof(TelemetryChartFrame), new PropertyMetadata("%", OnChanged));

    public static readonly DependencyProperty EmptyMessageProperty = DependencyProperty.Register(
        nameof(EmptyMessage),
        typeof(string),
        typeof(TelemetryChartFrame),
        new PropertyMetadata("No supported sensor data found", OnChanged));

    private IReadOnlyList<double> _primaryPoints = [];
    private IReadOnlyList<double> _secondaryPoints = [];
    private List<ChartPlotPoint> _mappedPrimary = [];
    private List<ChartPlotPoint> _mappedSecondary = [];

    private bool _suppressVisualRefresh;
    private bool _autoScale = true;
    private bool _stretchToFill;
    private int _slotCapacity = 45;
    private int _windowSeconds = 60;
    private bool _paletteIsThermal;
    private bool _paletteInitialized;

    public TelemetryChartFrame()
    {
        InitializeComponent();
        ApplyPalette(isThermal: false);
        ApplyVisuals();
    }

    public bool AutoScale
    {
        get => _autoScale;
        set
        {
            if (_autoScale != value)
            {
                _autoScale = value;
                ScaleToggleButton.Content = _autoScale ? "AUTO" : "0–100";
                RenderSeries();
            }
        }
    }

    /// <summary>
    /// Set true for completed historical session replay charts; leave false for live right-aligned scrolling charts.
    /// </summary>
    public bool StretchToFill
    {
        get => _stretchToFill;
        set
        {
            if (_stretchToFill != value)
            {
                _stretchToFill = value;
                RenderSeries();
            }
        }
    }

    public int SlotCapacity
    {
        get => _slotCapacity;
        set => _slotCapacity = Math.Clamp(value, 15, 180);
    }

    /// <summary>
    /// Batch-updates chart header/legend metadata and refreshes visuals once (eliminates 5 redundant updates per tick).
    /// </summary>
    public void ApplyMetadata(
        string title,
        string primaryLegend,
        string secondaryLegend,
        string unitSuffix,
        string emptyMessage)
    {
        _suppressVisualRefresh = true;
        try
        {
            Title = title;
            PrimaryLegend = primaryLegend;
            SecondaryLegend = secondaryLegend;
            UnitSuffix = unitSuffix;
            EmptyMessage = emptyMessage;
        }
        finally
        {
            _suppressVisualRefresh = false;
        }

        ApplyVisuals();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string PrimaryLegend
    {
        get => (string)GetValue(PrimaryLegendProperty);
        set => SetValue(PrimaryLegendProperty, value);
    }

    public string SecondaryLegend
    {
        get => (string)GetValue(SecondaryLegendProperty);
        set => SetValue(SecondaryLegendProperty, value);
    }

    public string UnitSuffix
    {
        get => (string)GetValue(UnitSuffixProperty);
        set => SetValue(UnitSuffixProperty, value);
    }

    public string EmptyMessage
    {
        get => (string)GetValue(EmptyMessageProperty);
        set => SetValue(EmptyMessageProperty, value);
    }

    public void SetSeries(IReadOnlyList<double> primaryPoints, IReadOnlyList<double>? secondaryPoints = null)
    {
        _primaryPoints = primaryPoints ?? [];
        _secondaryPoints = secondaryPoints ?? [];
        RenderSeries();
    }

    public void SetTimeWindowSeconds(int totalSeconds)
    {
        _windowSeconds = Math.Max(4, totalSeconds);
        SetXAxisLabels(
            $"{_windowSeconds}s",
            $"{(int)Math.Round(_windowSeconds * 0.75)}s",
            $"{(int)Math.Round(_windowSeconds * 0.50)}s",
            $"{(int)Math.Round(_windowSeconds * 0.25)}s",
            "0s");
    }

    public void SetXAxisLabels(string l0, string l1, string l2, string l3, string l4)
    {
        X0Label.Text = l0;
        X1Label.Text = l1;
        X2Label.Text = l2;
        X3Label.Text = l3;
        X4Label.Text = l4;
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TelemetryChartFrame chart && !chart._suppressVisualRefresh)
        {
            chart.ApplyVisuals();
        }
    }

    private void OnScaleToggleClick(object sender, RoutedEventArgs e)
    {
        AutoScale = !AutoScale;
    }

    private void OnPlotCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderSeries();
    }

    private void ApplyVisuals()
    {
        ChartTitleText.Text = Title ?? string.Empty;
        PrimaryLegendText.Text = PrimaryLegend ?? string.Empty;
        SecondaryLegendText.Text = SecondaryLegend ?? string.Empty;
        SecondaryLegendPanel.Visibility = string.IsNullOrWhiteSpace(SecondaryLegend) ? Visibility.Collapsed : Visibility.Visible;
        EmptyStateText.Text = EmptyMessage ?? string.Empty;

        var isThermal = TelemetryChartMath.IsTemperatureUnit(UnitSuffix);
        if (!_paletteInitialized || _paletteIsThermal != isThermal)
        {
            ApplyPalette(isThermal);
        }

        ScaleToggleButton.Content = _autoScale ? "AUTO" : (isThermal ? "0–110°" : "0–100");
        AutomationProperties.SetName(ScaleToggleButton, _autoScale ? "Chart scale: Auto-zoom" : "Chart scale: Fixed range");

        var (minY, maxY) = TelemetryChartMath.ComputeSmartRange(_primaryPoints, _secondaryPoints, UnitSuffix, _autoScale);
        UpdateYAxisLabels(minY, maxY);
    }

    private void ApplyPalette(bool isThermal)
    {
        _paletteInitialized = true;
        _paletteIsThermal = isThermal;

        var primary = isThermal ? TempPrimaryColor : UtilPrimaryColor;
        var secondary = isThermal ? TempSecondaryColor : UtilSecondaryColor;

        var primarySolid = new SolidColorBrush(primary);
        var secondarySolid = new SolidColorBrush(secondary);

        PrimaryLegendDot.Fill = primarySolid;
        SecondaryLegendDot.Fill = secondarySolid;

        PrimaryStrokePath.Stroke = primarySolid;
        PrimaryGlowPath.Stroke = new SolidColorBrush(Color.FromArgb(0x40, primary.R, primary.G, primary.B));
        PrimaryAreaPath.Fill = CreateAreaGradient(primary, topAlpha: 0x56);
        PrimaryLiveDot.Fill = primarySolid;
        PrimaryLiveHalo.Fill = new SolidColorBrush(Color.FromArgb(0x44, primary.R, primary.G, primary.B));
        HoverPrimaryDot.Fill = primarySolid;

        SecondaryStrokePath.Stroke = secondarySolid;
        SecondaryGlowPath.Stroke = new SolidColorBrush(Color.FromArgb(0x36, secondary.R, secondary.G, secondary.B));
        SecondaryAreaPath.Fill = CreateAreaGradient(secondary, topAlpha: 0x3C);
        SecondaryLiveDot.Fill = secondarySolid;
        SecondaryLiveHalo.Fill = new SolidColorBrush(Color.FromArgb(0x3E, secondary.R, secondary.G, secondary.B));
        HoverSecondaryDot.Fill = secondarySolid;
    }

    private static LinearGradientBrush CreateAreaGradient(Color baseColor, byte topAlpha)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
        };
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(topAlpha, baseColor.R, baseColor.G, baseColor.B), Offset = 0.0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb((byte)(topAlpha / 3), baseColor.R, baseColor.G, baseColor.B), Offset = 0.65 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x00, baseColor.R, baseColor.G, baseColor.B), Offset = 1.0 });
        return brush;
    }

    private void RenderSeries()
    {
        var hasData = _primaryPoints.Count >= 1 || _secondaryPoints.Count >= 1;
        EmptyOverlay.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;

        var (minY, maxY) = TelemetryChartMath.ComputeSmartRange(_primaryPoints, _secondaryPoints, UnitSuffix, _autoScale);
        UpdateYAxisLabels(minY, maxY);
        UpdateStatsSummary();

        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (!hasData || width <= 4 || height <= 4)
        {
            ClearPaths();
            return;
        }

        var effectiveSlots = Math.Max(_slotCapacity, Math.Max(_primaryPoints.Count, _secondaryPoints.Count));
        var plotWidth = Math.Max(8.0, width - 6.0);
        var plotBottomY = Math.Max(8.0, height - 1.0);
        _mappedPrimary = TelemetryChartMath.MapPointsToPlot(_primaryPoints, plotWidth, height, PlotPadY, minY, maxY, effectiveSlots, _stretchToFill);
        _mappedSecondary = TelemetryChartMath.MapPointsToPlot(_secondaryPoints, plotWidth, height, PlotPadY, minY, maxY, effectiveSlots, _stretchToFill);

        RenderSingleSeries(_mappedSecondary, plotBottomY, SecondaryStrokePath, SecondaryGlowPath, SecondaryAreaPath, SecondaryLiveDot, SecondaryLiveHalo);
        RenderSingleSeries(_mappedPrimary, plotBottomY, PrimaryStrokePath, PrimaryGlowPath, PrimaryAreaPath, PrimaryLiveDot, PrimaryLiveHalo);
    }

    private static void RenderSingleSeries(
        List<ChartPlotPoint> pts,
        double canvasHeight,
        Microsoft.UI.Xaml.Shapes.Path strokePath,
        Microsoft.UI.Xaml.Shapes.Path glowPath,
        Microsoft.UI.Xaml.Shapes.Path areaPath,
        Microsoft.UI.Xaml.Shapes.Ellipse liveDot,
        Microsoft.UI.Xaml.Shapes.Ellipse liveHalo)
    {
        if (pts.Count == 0)
        {
            strokePath.Data = null;
            glowPath.Data = null;
            areaPath.Data = null;
            liveDot.Visibility = Visibility.Collapsed;
            liveHalo.Visibility = Visibility.Collapsed;
            return;
        }

        // Leading-edge live indicator dot on the newest sample
        var last = pts[^1];
        Canvas.SetLeft(liveDot, last.X - (liveDot.Width / 2.0));
        Canvas.SetTop(liveDot, last.Y - (liveDot.Height / 2.0));
        liveDot.Visibility = Visibility.Visible;

        Canvas.SetLeft(liveHalo, last.X - (liveHalo.Width / 2.0));
        Canvas.SetTop(liveHalo, last.Y - (liveHalo.Height / 2.0));
        liveHalo.Visibility = Visibility.Visible;

        if (pts.Count == 1)
        {
            // Single first sample: draw a crisp 10px leading stub so the live reading is immediately visible on tick 1.
            var stubStart = new Point(Math.Max(0, last.X - 10.0), last.Y);
            var stubEnd = new Point(last.X, last.Y);
            strokePath.Data = BuildSingleLineGeometry(stubStart, stubEnd);
            glowPath.Data = BuildSingleLineGeometry(stubStart, stubEnd);
            areaPath.Data = null;
            return;
        }

        var segments = TelemetryChartMath.ComputeMonotoneCubicSegments(pts);
        strokePath.Data = BuildCurveGeometry(pts[0], segments, closeToBottomY: null);
        glowPath.Data = BuildCurveGeometry(pts[0], segments, closeToBottomY: null);
        areaPath.Data = BuildCurveGeometry(pts[0], segments, closeToBottomY: canvasHeight);
    }

    private static PathGeometry BuildSingleLineGeometry(Point start, Point end)
    {
        var fig = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        fig.Segments.Add(new LineSegment { Point = end });
        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        return geom;
    }

    private static PathGeometry BuildCurveGeometry(
        ChartPlotPoint start,
        List<ChartCubicSegment> segments,
        double? closeToBottomY)
    {
        var figure = new PathFigure
        {
            StartPoint = new Point(start.X, start.Y),
            IsClosed = closeToBottomY.HasValue,
            IsFilled = closeToBottomY.HasValue,
        };

        var bezierPoints = new PointCollection();
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            bezierPoints.Add(new Point(seg.Control1X, seg.Control1Y));
            bezierPoints.Add(new Point(seg.Control2X, seg.Control2Y));
            bezierPoints.Add(new Point(seg.EndX, seg.EndY));
        }

        figure.Segments.Add(new PolyBezierSegment { Points = bezierPoints });

        if (closeToBottomY.HasValue && segments.Count > 0)
        {
            var endX = segments[^1].EndX;
            figure.Segments.Add(new LineSegment { Point = new Point(endX, closeToBottomY.Value) });
            figure.Segments.Add(new LineSegment { Point = new Point(start.X, closeToBottomY.Value) });
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private void ClearPaths()
    {
        _mappedPrimary = [];
        _mappedSecondary = [];
        PrimaryStrokePath.Data = null;
        PrimaryGlowPath.Data = null;
        PrimaryAreaPath.Data = null;
        SecondaryStrokePath.Data = null;
        SecondaryGlowPath.Data = null;
        SecondaryAreaPath.Data = null;
        PrimaryLiveDot.Visibility = Visibility.Collapsed;
        PrimaryLiveHalo.Visibility = Visibility.Collapsed;
        SecondaryLiveDot.Visibility = Visibility.Collapsed;
        SecondaryLiveHalo.Visibility = Visibility.Collapsed;
        HideHoverOverlay();
    }

    private void UpdateYAxisLabels(double minY, double maxY)
    {
        var unit = UnitSuffix ?? string.Empty;
        var span = maxY - minY;
        YMaxLabel.Text = $"{FormatTick(maxY)}{unit}";
        Y75Label.Text = $"{FormatTick(minY + (span * 0.75))}{unit}";
        Y50Label.Text = $"{FormatTick(minY + (span * 0.50))}{unit}";
        Y25Label.Text = $"{FormatTick(minY + (span * 0.25))}{unit}";
        Y0Label.Text = $"{FormatTick(minY)}{unit}";
    }

    private void UpdateStatsSummary()
    {
        var stats = TelemetryChartMath.ComputeSeriesStats(_primaryPoints);
        if (stats is null)
        {
            StatsSummaryText.Text = string.Empty;
            InspectHintText.Visibility = Visibility.Collapsed;
            return;
        }

        InspectHintText.Visibility = Visibility.Visible;
        var unit = UnitSuffix ?? string.Empty;
        StatsSummaryText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"Min {stats.Value.Min:0}{unit}  •  Avg {stats.Value.Average:0}{unit}  •  Peak {stats.Value.Peak:0}{unit}");
    }

    private void OnPlotCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_mappedPrimary.Count == 0 && _mappedSecondary.Count == 0)
        {
            HideHoverOverlay();
            return;
        }

        var pos = e.GetCurrentPoint(PlotCanvas).Position;
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width <= 4 || height <= 4)
        {
            return;
        }

        var nearestPrimary = FindNearestByX(_mappedPrimary, pos.X);
        var nearestSecondary = FindNearestByX(_mappedSecondary, pos.X);
        if (nearestPrimary is null && nearestSecondary is null)
        {
            HideHoverOverlay();
            return;
        }

        var snapX = nearestPrimary?.Point.X ?? nearestSecondary!.Value.Point.X;
        HoverCrosshairLine.X1 = snapX;
        HoverCrosshairLine.X2 = snapX;
        HoverCrosshairLine.Y1 = 0;
        HoverCrosshairLine.Y2 = height;
        HoverCrosshairLine.Visibility = Visibility.Visible;

        if (nearestPrimary is { } pMatch)
        {
            Canvas.SetLeft(HoverPrimaryDot, pMatch.Point.X - (HoverPrimaryDot.Width / 2.0));
            Canvas.SetTop(HoverPrimaryDot, pMatch.Point.Y - (HoverPrimaryDot.Height / 2.0));
            HoverPrimaryDot.Visibility = Visibility.Visible;
        }
        else
        {
            HoverPrimaryDot.Visibility = Visibility.Collapsed;
        }

        if (nearestSecondary is { } sMatch)
        {
            Canvas.SetLeft(HoverSecondaryDot, sMatch.Point.X - (HoverSecondaryDot.Width / 2.0));
            Canvas.SetTop(HoverSecondaryDot, sMatch.Point.Y - (HoverSecondaryDot.Height / 2.0));
            HoverSecondaryDot.Visibility = Visibility.Visible;
        }
        else
        {
            HoverSecondaryDot.Visibility = Visibility.Collapsed;
        }

        var unit = UnitSuffix ?? string.Empty;
        var parts = new List<string>(3);
        if (_stretchToFill)
        {
            var idx = nearestPrimary?.Index ?? nearestSecondary!.Value.Index;
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"#{idx + 1}"));
        }
        else
        {
            var secondsAgo = Math.Max(0, (int)Math.Round(((width - snapX) / width) * _windowSeconds));
            parts.Add(secondsAgo == 0 ? "Now" : string.Create(CultureInfo.InvariantCulture, $"-{secondsAgo}s"));
        }

        if (nearestPrimary is { } pv)
        {
            var prefix = ExtractSeriesLabelPrefix(PrimaryLegend, "Primary");
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{prefix}: {pv.Point.Value:0.0}{unit}"));
        }

        if (nearestSecondary is { } sv && !string.IsNullOrWhiteSpace(SecondaryLegend))
        {
            var prefix = ExtractSeriesLabelPrefix(SecondaryLegend, "Secondary");
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{prefix}: {sv.Point.Value:0.0}{unit}"));
        }

        HoverTooltipText.Text = string.Join("  •  ", parts);
        HoverTooltipBorder.Visibility = Visibility.Visible;
        HoverTooltipBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var tipWidth = HoverTooltipBorder.DesiredSize.Width;

        var tipX = (snapX + 12 + tipWidth <= width) ? snapX + 10 : Math.Max(4, snapX - tipWidth - 10);
        Canvas.SetLeft(HoverTooltipBorder, tipX);
        Canvas.SetTop(HoverTooltipBorder, 6);
    }

    private void OnPlotCanvasPointerExited(object sender, PointerRoutedEventArgs e)
    {
        HideHoverOverlay();
    }

    private void HideHoverOverlay()
    {
        HoverCrosshairLine.Visibility = Visibility.Collapsed;
        HoverPrimaryDot.Visibility = Visibility.Collapsed;
        HoverSecondaryDot.Visibility = Visibility.Collapsed;
        HoverTooltipBorder.Visibility = Visibility.Collapsed;
    }

    private static (ChartPlotPoint Point, int Index)? FindNearestByX(List<ChartPlotPoint> points, double targetX)
    {
        if (points.Count == 0)
        {
            return null;
        }

        var bestIndex = 0;
        var bestDist = Math.Abs(points[0].X - targetX);
        for (var i = 1; i < points.Count; i++)
        {
            var dist = Math.Abs(points[i].X - targetX);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIndex = i;
            }
        }

        return bestDist <= 28.0 ? (points[bestIndex], bestIndex) : null;
    }

    private static string ExtractSeriesLabelPrefix(string? legend, string fallback)
    {
        if (string.IsNullOrWhiteSpace(legend))
        {
            return fallback;
        }

        var colon = legend.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? legend[..colon].Trim() : legend.Trim();
    }

    private static string FormatTick(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.05
            ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.0", CultureInfo.InvariantCulture);
}
