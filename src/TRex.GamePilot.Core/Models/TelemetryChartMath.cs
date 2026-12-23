namespace TRex.GamePilot.Core.Models;

public readonly record struct ChartPlotPoint(double X, double Y, double Value);

public readonly record struct ChartCubicSegment(
    double Control1X,
    double Control1Y,
    double Control2X,
    double Control2Y,
    double EndX,
    double EndY);

public readonly record struct ChartSeriesStats(double Min, double Average, double Peak);

/// <summary>
/// Pure, deterministic geometry and scaling math for TelemetryChartFrame and MetricTile sparklines.
/// Never fabricates values: every control point strictly interpolates real sensor readings using
/// Fritsch-Carlson monotone cubic Hermite splines (zero overshoot past local peaks or valleys).
/// </summary>
public static class TelemetryChartMath
{
    public const int DefaultMinLiveSlots = 30;

    public static bool IsTemperatureUnit(string? unitSuffix)
    {
        if (string.IsNullOrWhiteSpace(unitSuffix))
        {
            return false;
        }

        var trimmed = unitSuffix.Trim();
        return string.Equals(trimmed, "°C", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "C", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "°F", StringComparison.OrdinalIgnoreCase);
    }

    public static (double MinY, double MaxY) ComputeSmartRange(
        IReadOnlyList<double> primary,
        IReadOnlyList<double> secondary,
        string? unitSuffix,
        bool autoScale)
    {
        var isTemp = IsTemperatureUnit(unitSuffix);
        var isPercent = string.Equals(unitSuffix?.Trim(), "%", StringComparison.Ordinal);

        if (!autoScale)
        {
            if (isTemp)
            {
                return (0.0, 110.0);
            }

            if (isPercent)
            {
                return (0.0, 100.0);
            }
        }

        var hasAny = false;
        var minVal = double.MaxValue;
        var maxVal = double.MinValue;

        ScanSeries(primary, ref hasAny, ref minVal, ref maxVal);
        ScanSeries(secondary, ref hasAny, ref minVal, ref maxVal);

        if (!hasAny)
        {
            return isTemp ? (20.0, 100.0) : (0.0, 100.0);
        }

        if (isPercent)
        {
            // Keep baseline anchored at 0% for intuitive load reading, but auto-zoom upper ceiling
            // (e.g., 0-40%, 0-60%, 0-80%, 0-100%) so real idle/gaming spikes remain crisp and dramatic.
            var paddedMax = Math.Max(20.0, maxVal * 1.25);
            var ceiling = Math.Ceiling(paddedMax / 20.0) * 20.0;
            ceiling = Math.Clamp(ceiling, 20.0, 100.0);
            return (0.0, ceiling);
        }

        if (isTemp)
        {
            // Tight rounded thermal framing (minimum 20°C window) so 4-10°C changes are unmistakably visible.
            var low = Math.Floor(Math.Max(0.0, minVal - 8.0) / 10.0) * 10.0;
            var high = Math.Ceiling(Math.Min(120.0, maxVal + 10.0) / 10.0) * 10.0;
            if ((high - low) < 20.0)
            {
                high = Math.Min(120.0, low + 20.0);
                if ((high - low) < 20.0)
                {
                    low = Math.Max(0.0, high - 20.0);
                }
            }

            return (low, high);
        }

        // Generic positive metric (RPM, Mbps, GB, etc.)
        var genericMin = minVal >= 0.0 ? 0.0 : Math.Floor(minVal);
        var genericSpan = Math.Max(1.0, (maxVal - genericMin) * 1.2);
        var step = ComputeNiceStep(genericSpan / 4.0);
        var niceMax = Math.Ceiling((genericMin + genericSpan) / step) * step;
        return (genericMin, Math.Max(genericMin + 1.0, niceMax));
    }

    public static ChartSeriesStats? ComputeSeriesStats(IReadOnlyList<double> values)
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        var count = 0;
        var min = double.MaxValue;
        var max = double.MinValue;
        var sum = 0.0;

        for (var i = 0; i < values.Count; i++)
        {
            var v = values[i];
            if (!double.IsFinite(v))
            {
                continue;
            }

            count++;
            sum += v;
            if (v < min)
            {
                min = v;
            }

            if (v > max)
            {
                max = v;
            }
        }

        return count > 0 ? new ChartSeriesStats(min, sum / count, max) : null;
    }

    /// <summary>
    /// Maps raw sensor values into pixel coordinates.
    /// In live-scrolling mode (stretchToFill=false), points anchor to the right edge (0s) at fixed slot width
    /// so early startup ticks never stretch into a flat straight line across the entire chart.
    /// </summary>
    public static List<ChartPlotPoint> MapPointsToPlot(
        IReadOnlyList<double> values,
        double width,
        double height,
        double padY,
        double minY,
        double maxY,
        int slotCapacity,
        bool stretchToFill)
    {
        var result = new List<ChartPlotPoint>();
        if (values is null || values.Count == 0 || width <= 2.0 || height <= 2.0)
        {
            return result;
        }

        var usableH = Math.Max(1.0, height - (padY * 2.0));
        var rangeY = Math.Max(0.0001, maxY - minY);
        var count = values.Count;

        if (count == 1)
        {
            if (!double.IsFinite(values[0]))
            {
                return result;
            }

            var v = values[0];
            var y = ValueToY(v, minY, rangeY, padY, usableH);
            result.Add(new ChartPlotPoint(width, y, v));
            return result;
        }

        var effectiveSlots = stretchToFill
            ? Math.Max(1, count - 1)
            : Math.Max(Math.Max(DefaultMinLiveSlots, slotCapacity) - 1, count - 1);
        var stepX = width / effectiveSlots;

        for (var i = 0; i < count; i++)
        {
            var v = values[i];
            if (!double.IsFinite(v))
            {
                continue;
            }

            var x = stretchToFill
                ? i * stepX
                : width - ((count - 1 - i) * stepX);
            x = Math.Clamp(x, 0.0, width);

            var y = ValueToY(v, minY, rangeY, padY, usableH);
            result.Add(new ChartPlotPoint(x, y, v));
        }

        return result;
    }

    /// <summary>
    /// Computes Fritsch-Carlson monotone cubic Hermite Bezier segments connecting real plot points.
    /// Guarantees C1 smoothness while strictly preserving local peaks and troughs (zero overshoot).
    /// </summary>
    public static List<ChartCubicSegment> ComputeMonotoneCubicSegments(IReadOnlyList<ChartPlotPoint> points)
    {
        var n = points.Count;
        var segments = new List<ChartCubicSegment>(Math.Max(0, n - 1));
        if (n < 2)
        {
            return segments;
        }

        if (n == 2)
        {
            var p0 = points[0];
            var p1 = points[1];
            var dx = (p1.X - p0.X) / 3.0;
            segments.Add(new ChartCubicSegment(p0.X + dx, p0.Y, p1.X - dx, p1.Y, p1.X, p1.Y));
            return segments;
        }

        var dxs = new double[n - 1];
        var dys = new double[n - 1];
        var slopes = new double[n - 1];

        for (var i = 0; i < n - 1; i++)
        {
            dxs[i] = Math.Max(0.0001, points[i + 1].X - points[i].X);
            dys[i] = points[i + 1].Y - points[i].Y;
            slopes[i] = dys[i] / dxs[i];
        }

        var tangents = new double[n];
        tangents[0] = slopes[0];
        tangents[n - 1] = slopes[n - 2];

        for (var i = 1; i < n - 1; i++)
        {
            if (slopes[i - 1] * slopes[i] <= 0.0)
            {
                // Local extremum (peak or valley): horizontal tangent prevents any overshoot.
                tangents[i] = 0.0;
            }
            else
            {
                var common = dxs[i - 1] + dxs[i];
                tangents[i] = (3.0 * common) / (((common + dxs[i]) / slopes[i - 1]) + ((common + dxs[i - 1]) / slopes[i]));
            }
        }

        // Fritsch-Carlson monotonicity clamp
        for (var i = 0; i < n - 1; i++)
        {
            var m = slopes[i];
            if (Math.Abs(m) < 1e-9)
            {
                tangents[i] = 0.0;
                tangents[i + 1] = 0.0;
                continue;
            }

            var alpha = tangents[i] / m;
            var beta = tangents[i + 1] / m;
            var normSq = (alpha * alpha) + (beta * beta);
            if (normSq > 9.0)
            {
                var tau = 3.0 / Math.Sqrt(normSq);
                tangents[i] = tau * alpha * m;
                tangents[i + 1] = tau * beta * m;
            }
        }

        for (var i = 0; i < n - 1; i++)
        {
            var p0 = points[i];
            var p1 = points[i + 1];
            var dx = dxs[i] / 3.0;

            var minSegY = Math.Min(p0.Y, p1.Y);
            var maxSegY = Math.Max(p0.Y, p1.Y);

            var c1y = Math.Clamp(p0.Y + (tangents[i] * dx), minSegY, maxSegY);
            var c2y = Math.Clamp(p1.Y - (tangents[i + 1] * dx), minSegY, maxSegY);

            segments.Add(new ChartCubicSegment(
                Control1X: p0.X + dx,
                Control1Y: c1y,
                Control2X: p1.X - dx,
                Control2Y: c2y,
                EndX: p1.X,
                EndY: p1.Y));
        }

        return segments;
    }

    private static double ValueToY(double value, double minY, double rangeY, double padY, double usableH)
    {
        var normalized = Math.Clamp((value - minY) / rangeY, 0.0, 1.0);
        return padY + (usableH * (1.0 - normalized));
    }

    private static void ScanSeries(IReadOnlyList<double> values, ref bool hasAny, ref double minVal, ref double maxVal)
    {
        if (values is null)
        {
            return;
        }

        for (var i = 0; i < values.Count; i++)
        {
            var v = values[i];
            if (!double.IsFinite(v))
            {
                continue;
            }

            hasAny = true;
            if (v < minVal)
            {
                minVal = v;
            }

            if (v > maxVal)
            {
                maxVal = v;
            }
        }
    }

    private static double ComputeNiceStep(double rawStep)
    {
        if (rawStep <= 0.0 || !double.IsFinite(rawStep))
        {
            return 1.0;
        }

        var exponent = Math.Floor(Math.Log10(rawStep));
        var power = Math.Pow(10.0, exponent);
        var fraction = rawStep / power;

        var niceFraction = fraction switch
        {
            <= 1.0 => 1.0,
            <= 2.0 => 2.0,
            <= 5.0 => 5.0,
            _ => 10.0,
        };

        return niceFraction * power;
    }
}
