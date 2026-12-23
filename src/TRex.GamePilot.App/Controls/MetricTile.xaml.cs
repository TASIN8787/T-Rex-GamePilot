using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.Core.Models;
using Windows.Foundation;
using Windows.UI;

namespace TRex.GamePilot.App.Controls;

public enum MetricAccentTone
{
    Neutral = 0,
    Lime = 1,
    Blue = 2,
}

public enum MetricVisualMode
{
    Sparkline = 0,
    RingGauge = 1,
    CapacityBar = 2,
}

public sealed partial class MetricTile : UserControl
{
    private static readonly Color LimeSparkColor = Color.FromArgb(0xFF, 0xA3, 0xE6, 0x35);
    private static readonly Color BlueSparkColor = Color.FromArgb(0xFF, 0x4E, 0x88, 0xFF);
    private static readonly Color NeutralSparkColor = Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8);
    private static readonly Color WarningFillColor = Color.FromArgb(0xFF, 0xF0, 0xB8, 0x56);
    private static readonly Color CriticalFillColor = Color.FromArgb(0xFF, 0xED, 0x6A, 0x70);

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(MetricTile), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty DeviceSubtitleProperty = DependencyProperty.Register(
        nameof(DeviceSubtitle), typeof(string), typeof(MetricTile), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty IconGlyphProperty = DependencyProperty.Register(
        nameof(IconGlyph), typeof(string), typeof(MetricTile), new PropertyMetadata("\uE950", OnChanged));

    public static readonly DependencyProperty PrimaryValueProperty = DependencyProperty.Register(
        nameof(PrimaryValue), typeof(string), typeof(MetricTile), new PropertyMetadata("—", OnChanged));

    public static readonly DependencyProperty SecondaryValueProperty = DependencyProperty.Register(
        nameof(SecondaryValue), typeof(string), typeof(MetricTile), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty FooterDetailProperty = DependencyProperty.Register(
        nameof(FooterDetail), typeof(string), typeof(MetricTile), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(
        nameof(StatusText), typeof(string), typeof(MetricTile), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty StatusToneProperty = DependencyProperty.Register(
        nameof(StatusTone), typeof(StatusChipTone), typeof(MetricTile), new PropertyMetadata(StatusChipTone.Neutral, OnChanged));

    public static readonly DependencyProperty AccentToneProperty = DependencyProperty.Register(
        nameof(AccentTone), typeof(MetricAccentTone), typeof(MetricTile), new PropertyMetadata(MetricAccentTone.Neutral, OnChanged));

    public static readonly DependencyProperty TrendHintProperty = DependencyProperty.Register(
        nameof(TrendHint), typeof(string), typeof(MetricTile), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty VisualModeProperty = DependencyProperty.Register(
        nameof(VisualMode), typeof(MetricVisualMode), typeof(MetricTile), new PropertyMetadata(MetricVisualMode.Sparkline, OnChanged));

    private IReadOnlyList<double> _sparklinePoints = [];
    private double? _gaugePercent;
    private double? _lastRenderedRingPct;
    private int _lastRingTone = -1;
    private int _lastBarTone = -1;
    private bool _suppressVisualRefresh;
    private bool _sparkBrushesInitialized;
    private MetricAccentTone _sparkBrushTone;
    private Brush? _ringNormalBrush;
    private Brush? _ringWarnBrush;
    private Brush? _ringCritBrush;
    private Brush? _barNormalBrush;
    private Brush? _barWarnBrush;
    private Brush? _barCritBrush;

    public MetricTile()
    {
        InitializeComponent();
        ApplyVisuals();
    }

    /// <summary>
    /// Batch-updates all tile fields, visual mode, and optional sparkline/gauge values in a single refresh pass.
    /// </summary>
    public void Apply(
        string title,
        string deviceSubtitle,
        string iconGlyph,
        string primaryValue,
        string secondaryValue,
        string statusText,
        StatusChipTone statusTone,
        MetricAccentTone accentTone,
        string trendHint,
        string footerDetail,
        IReadOnlyList<double>? sparklinePoints = null,
        MetricVisualMode visualMode = MetricVisualMode.Sparkline,
        double? gaugePercent = null)
    {
        _suppressVisualRefresh = true;
        try
        {
            Title = title;
            DeviceSubtitle = deviceSubtitle;
            IconGlyph = iconGlyph;
            PrimaryValue = primaryValue;
            SecondaryValue = secondaryValue;
            StatusText = statusText;
            StatusTone = statusTone;
            AccentTone = accentTone;
            TrendHint = trendHint;
            FooterDetail = footerDetail;
            VisualMode = visualMode;
            _gaugePercent = gaugePercent;
            if (sparklinePoints is not null)
            {
                _sparklinePoints = sparklinePoints;
            }
        }
        finally
        {
            _suppressVisualRefresh = false;
        }

        ApplyVisuals();
    }

    public void SetSparkline(IReadOnlyList<double>? points)
    {
        _sparklinePoints = points ?? [];
        if (VisualMode == MetricVisualMode.Sparkline)
        {
            RenderSparkline();
        }
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string DeviceSubtitle
    {
        get => (string)GetValue(DeviceSubtitleProperty);
        set => SetValue(DeviceSubtitleProperty, value);
    }

    public string IconGlyph
    {
        get => (string)GetValue(IconGlyphProperty);
        set => SetValue(IconGlyphProperty, value);
    }

    public string PrimaryValue
    {
        get => (string)GetValue(PrimaryValueProperty);
        set => SetValue(PrimaryValueProperty, value);
    }

    public string SecondaryValue
    {
        get => (string)GetValue(SecondaryValueProperty);
        set => SetValue(SecondaryValueProperty, value);
    }

    public string FooterDetail
    {
        get => (string)GetValue(FooterDetailProperty);
        set => SetValue(FooterDetailProperty, value);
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

    public MetricAccentTone AccentTone
    {
        get => (MetricAccentTone)GetValue(AccentToneProperty);
        set => SetValue(AccentToneProperty, value);
    }

    public string TrendHint
    {
        get => (string)GetValue(TrendHintProperty);
        set => SetValue(TrendHintProperty, value);
    }

    public MetricVisualMode VisualMode
    {
        get => (MetricVisualMode)GetValue(VisualModeProperty);
        set => SetValue(VisualModeProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MetricTile tile && !tile._suppressVisualRefresh)
        {
            tile.ApplyVisuals();
        }
    }

    private void OnSparkCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (VisualMode == MetricVisualMode.Sparkline)
        {
            RenderSparkline();
        }
    }

    private void OnCapacityTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (VisualMode == MetricVisualMode.CapacityBar)
        {
            RenderCapacityBar();
        }
    }

    private void ApplyVisuals()
    {
        TitleText.Text = Title ?? string.Empty;
        DeviceSubtitleText.Text = DeviceSubtitle ?? string.Empty;
        TileIcon.Glyph = IconGlyph ?? string.Empty;
        PrimaryValueText.Text = PrimaryValue ?? "—";
        SecondaryValueText.Text = SecondaryValue ?? string.Empty;
        FooterText.Text = FooterDetail ?? string.Empty;
        AvailabilityChip.Text = StatusText ?? string.Empty;
        AvailabilityChip.Tone = StatusTone;
        TrendHintText.Text = TrendHint ?? string.Empty;

        var valueBrushKey = AccentTone switch
        {
            MetricAccentTone.Lime => "AccentLimeBrush",
            MetricAccentTone.Blue => "AccentSecondaryBrush",
            _ => "TextPrimaryBrush",
        };

        if (Application.Current.Resources.TryGetValue(valueBrushKey, out var obj) && obj is Brush brush)
        {
            PrimaryValueText.Foreground = brush;
        }

        var mode = VisualMode;
        StandardValueRow.Visibility = mode == MetricVisualMode.RingGauge ? Visibility.Collapsed : Visibility.Visible;
        RingGaugeContainer.Visibility = mode == MetricVisualMode.RingGauge ? Visibility.Visible : Visibility.Collapsed;
        SparklineContainer.Visibility = mode == MetricVisualMode.Sparkline ? Visibility.Visible : Visibility.Collapsed;
        CapacityBarContainer.Visibility = mode == MetricVisualMode.CapacityBar ? Visibility.Visible : Visibility.Collapsed;

        switch (mode)
        {
            case MetricVisualMode.RingGauge:
                RenderRingGauge();
                break;
            case MetricVisualMode.CapacityBar:
                RenderCapacityBar();
                break;
            default:
                RenderSparkline();
                break;
        }

        var statusPart = string.IsNullOrWhiteSpace(StatusText) ? string.Empty : $" ({StatusText})";
        AutomationProperties.SetName(this, $"{Title}: {PrimaryValue} {SecondaryValue}{statusPart}".Trim());
    }

    private void RenderRingGauge()
    {
        RingPrimaryValueText.Text = PrimaryValue ?? "—";
        RingUnitText.Text = SecondaryValue ?? string.Empty;
        RingSubLabelText.Text = TrendHint ?? string.Empty;

        if (_gaugePercent is not { } rawPct || !double.IsFinite(rawPct))
        {
            RingPercentText.Text = "—";
            RingArcPath.Data = null;
            _lastRenderedRingPct = null;
            return;
        }

        var pct = Math.Clamp(rawPct, 0.0, 100.0);
        RingPercentText.Text = string.Create(CultureInfo.InvariantCulture, $"{pct:0}%");

        var tone = pct >= 90.0 ? 2 : pct >= 80.0 ? 1 : 0;
        if (_lastRingTone != tone)
        {
            _lastRingTone = tone;
            RingArcPath.Stroke = tone switch
            {
                2 => _ringCritBrush ??= new SolidColorBrush(CriticalFillColor),
                1 => _ringWarnBrush ??= new SolidColorBrush(WarningFillColor),
                _ => _ringNormalBrush ??= new SolidColorBrush(LimeSparkColor),
            };
        }

        var rounded = Math.Round(pct, 1);
        if (_lastRenderedRingPct.HasValue && Math.Abs(_lastRenderedRingPct.Value - rounded) < 0.05)
        {
            return;
        }

        _lastRenderedRingPct = rounded;

        if (pct < 0.5)
        {
            RingArcPath.Data = null;
            return;
        }

        const double cx = 28.0;
        const double cy = 28.0;
        const double radius = 23.5;

        // Avoid degenerate 360-degree arc where start == end point.
        var sweepDeg = Math.Min(359.5, (pct / 100.0) * 360.0);
        var startRad = -Math.PI / 2.0;
        var endRad = startRad + (sweepDeg * Math.PI / 180.0);

        var startPt = new Point(cx + (radius * Math.Cos(startRad)), cy + (radius * Math.Sin(startRad)));
        var endPt = new Point(cx + (radius * Math.Cos(endRad)), cy + (radius * Math.Sin(endRad)));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false, IsFilled = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Size(radius, radius),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise,
        });

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        RingArcPath.Data = geom;
    }

    private void RenderCapacityBar()
    {
        CapacityCaptionText.Text = TrendHint ?? string.Empty;

        if (_gaugePercent is not { } rawPct || !double.IsFinite(rawPct))
        {
            CapacityPercentText.Text = "—";
            CapacityFillBar.Width = 0;
            return;
        }

        var pct = Math.Clamp(rawPct, 0.0, 100.0);
        CapacityPercentText.Text = string.Create(CultureInfo.InvariantCulture, $"{pct:0}%");

        var trackWidth = CapacityTrackBorder.ActualWidth;
        CapacityFillBar.Width = (trackWidth > 0 && pct > 0.0) ? Math.Max(3.0, trackWidth * (pct / 100.0)) : 0.0;

        var tone = pct >= 92.0 ? 2 : pct >= 82.0 ? 1 : 0;
        if (_lastBarTone != tone)
        {
            _lastBarTone = tone;
            CapacityFillBar.Background = tone switch
            {
                2 => _barCritBrush ??= new SolidColorBrush(CriticalFillColor),
                1 => _barWarnBrush ??= new SolidColorBrush(WarningFillColor),
                _ => _barNormalBrush ??= CreateBarNormalGradient(),
            };
        }
    }

    private static LinearGradientBrush CreateBarNormalGradient()
    {
        var grad = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0x33, 0x5C, 0xE6), Offset = 0.0 });
        grad.GradientStops.Add(new GradientStop { Color = NeutralSparkColor, Offset = 1.0 });
        return grad;
    }

    private void RenderSparkline()
    {
        var width = SparkCanvas.ActualWidth;
        var height = SparkCanvas.ActualHeight;
        if (_sparklinePoints.Count == 0 || width <= 8 || height <= 8)
        {
            SparkLinePath.Data = null;
            SparkAreaPath.Data = null;
            SparkLiveDot.Visibility = Visibility.Collapsed;
            BaselineGuide.Visibility = Visibility.Visible;
            TrendHintPill.VerticalAlignment = VerticalAlignment.Center;
            TrendHintPill.HorizontalAlignment = HorizontalAlignment.Right;
            TrendHintPill.Visibility = string.IsNullOrWhiteSpace(TrendHint) ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        BaselineGuide.Visibility = Visibility.Collapsed;
        TrendHintPill.VerticalAlignment = VerticalAlignment.Top;
        TrendHintPill.HorizontalAlignment = HorizontalAlignment.Left;
        TrendHintPill.Visibility = string.IsNullOrWhiteSpace(TrendHint) ? Visibility.Collapsed : Visibility.Visible;

        if (!_sparkBrushesInitialized || _sparkBrushTone != AccentTone)
        {
            _sparkBrushesInitialized = true;
            _sparkBrushTone = AccentTone;

            var color = AccentTone switch
            {
                MetricAccentTone.Lime => LimeSparkColor,
                MetricAccentTone.Blue => BlueSparkColor,
                _ => NeutralSparkColor,
            };

            var strokeBrush = new SolidColorBrush(color);
            var areaBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            areaBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x46, color.R, color.G, color.B), Offset = 0.0 });
            areaBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x00, color.R, color.G, color.B), Offset = 1.0 });

            SparkLinePath.Stroke = strokeBrush;
            SparkAreaPath.Fill = areaBrush;
            SparkLiveDot.Fill = strokeBrush;
        }

        var (minY, maxY) = TelemetryChartMath.ComputeSmartRange(_sparklinePoints, [], SecondaryValue, autoScale: true);
        var pts = TelemetryChartMath.MapPointsToPlot(_sparklinePoints, width - 4, height, padY: 4.0, minY, maxY, slotCapacity: 30, stretchToFill: false);
        if (pts.Count == 0)
        {
            SparkLinePath.Data = null;
            SparkAreaPath.Data = null;
            SparkLiveDot.Visibility = Visibility.Collapsed;
            return;
        }

        var last = pts[^1];
        Canvas.SetLeft(SparkLiveDot, last.X - (SparkLiveDot.Width / 2.0));
        Canvas.SetTop(SparkLiveDot, last.Y - (SparkLiveDot.Height / 2.0));
        SparkLiveDot.Visibility = Visibility.Visible;

        if (pts.Count == 1)
        {
            var stubFig = new PathFigure { StartPoint = new Point(Math.Max(0, last.X - 8), last.Y) };
            stubFig.Segments.Add(new LineSegment { Point = new Point(last.X, last.Y) });
            var stubGeom = new PathGeometry();
            stubGeom.Figures.Add(stubFig);
            SparkLinePath.Data = stubGeom;
            SparkAreaPath.Data = null;
            return;
        }

        var segments = TelemetryChartMath.ComputeMonotoneCubicSegments(pts);
        SparkLinePath.Data = BuildSparkGeometry(pts[0], segments, closeBottomY: null);
        SparkAreaPath.Data = BuildSparkGeometry(pts[0], segments, closeBottomY: Math.Max(4.0, height - 1.0));
    }

    private static PathGeometry BuildSparkGeometry(ChartPlotPoint start, List<ChartCubicSegment> segments, double? closeBottomY)
    {
        var fig = new PathFigure
        {
            StartPoint = new Point(start.X, start.Y),
            IsClosed = closeBottomY.HasValue,
            IsFilled = closeBottomY.HasValue,
        };

        var bezier = new PointCollection();
        for (var i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            bezier.Add(new Point(s.Control1X, s.Control1Y));
            bezier.Add(new Point(s.Control2X, s.Control2Y));
            bezier.Add(new Point(s.EndX, s.EndY));
        }

        fig.Segments.Add(new PolyBezierSegment { Points = bezier });
        if (closeBottomY.HasValue && segments.Count > 0)
        {
            fig.Segments.Add(new LineSegment { Point = new Point(segments[^1].EndX, closeBottomY.Value) });
            fig.Segments.Add(new LineSegment { Point = new Point(start.X, closeBottomY.Value) });
        }

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        return geom;
    }
}
