using TRex.GamePilot.Core.Models;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class TelemetryChartMathTests
{
    [Fact]
    public void MapPointsToPlot_LiveModeAnchorsRight_NeverStretchesTwoPointsFullWidth()
    {
        var points = TelemetryChartMath.MapPointsToPlot(
            values: [50.0, 15.0],
            width: 300.0,
            height: 120.0,
            padY: 8.0,
            minY: 0.0,
            maxY: 100.0,
            slotCapacity: 30,
            stretchToFill: false);

        Assert.Equal(2, points.Count);
        Assert.Equal(300.0, points[1].X, precision: 2);
        // Second-to-last point sits 1 slot left of right edge (~289.66), NOT at X = 0!
        Assert.True(points[0].X > 280.0 && points[0].X < 300.0);

        // Stretch-to-fill replay mode spans [0, width].
        var replay = TelemetryChartMath.MapPointsToPlot([50.0, 15.0], 300.0, 120.0, 8.0, 0.0, 100.0, 30, stretchToFill: true);
        Assert.Equal(0.0, replay[0].X, precision: 2);
        Assert.Equal(300.0, replay[1].X, precision: 2);
    }

    [Fact]
    public void ComputeSmartRange_AutoZoomsLowUtilizationAndTightTemperatures_AndHonorsFixedScale()
    {
        // Idle CPU fluctuating 8%..24% zooms to 0..40% so spikes stand out cleanly.
        var (lowUtilMin, lowUtilMax) = TelemetryChartMath.ComputeSmartRange([8.0, 14.0, 24.0, 12.0], [2.0, 4.0], "%", autoScale: true);
        Assert.Equal(0.0, lowUtilMin);
        Assert.Equal(40.0, lowUtilMax);

        // Heavy load 78% expands smoothly to 0..100%.
        var (highUtilMin, highUtilMax) = TelemetryChartMath.ComputeSmartRange([45.0, 78.0, 82.0], [], "%", autoScale: true);
        Assert.Equal(0.0, highUtilMin);
        Assert.Equal(100.0, highUtilMax);

        // Thermal readings 58°C..66°C frame tightly (50°C..80°C) instead of flat 0..100°C.
        var (tempMin, tempMax) = TelemetryChartMath.ComputeSmartRange([58.0, 61.0, 66.0, 63.0], [], "°C", autoScale: true);
        Assert.Equal(50.0, tempMin);
        Assert.Equal(80.0, tempMax);

        // Fixed scale returns exact 0..100.
        var (fixedMin, fixedMax) = TelemetryChartMath.ComputeSmartRange([8.0, 24.0], [], "%", autoScale: false);
        Assert.Equal(0.0, fixedMin);
        Assert.Equal(100.0, fixedMax);
    }

    [Fact]
    public void ComputeMonotoneCubicSegments_PreservesExactPeaksAndNeverOvershoots()
    {
        // Sharp spike pattern: low -> sharp peak -> valley -> spike
        var pts = TelemetryChartMath.MapPointsToPlot(
            [10.0, 12.0, 85.0, 15.0, 70.0, 18.0],
            width: 300.0,
            height: 120.0,
            padY: 8.0,
            minY: 0.0,
            maxY: 100.0,
            slotCapacity: 30,
            stretchToFill: true);

        var segments = TelemetryChartMath.ComputeMonotoneCubicSegments(pts);
        Assert.Equal(pts.Count - 1, segments.Count);

        for (var i = 0; i < segments.Count; i++)
        {
            var p0 = pts[i];
            var p1 = pts[i + 1];
            var seg = segments[i];
            var segMinY = Math.Min(p0.Y, p1.Y) - 0.001;
            var segMaxY = Math.Max(p0.Y, p1.Y) + 0.001;

            Assert.InRange(seg.Control1Y, segMinY, segMaxY);
            Assert.InRange(seg.Control2Y, segMinY, segMaxY);
            Assert.Equal(p1.X, seg.EndX, precision: 3);
            Assert.Equal(p1.Y, seg.EndY, precision: 3);
        }
    }

    [Fact]
    public void ComputeSeriesStats_ComputesExactMinAvgPeak_AndIgnoresNonFinite()
    {
        var stats = TelemetryChartMath.ComputeSeriesStats([10.0, double.NaN, 30.0, 50.0, double.PositiveInfinity]);
        Assert.NotNull(stats);
        Assert.Equal(10.0, stats!.Value.Min);
        Assert.Equal(30.0, stats.Value.Average);
        Assert.Equal(50.0, stats.Value.Peak);
        Assert.Null(TelemetryChartMath.ComputeSeriesStats([]));
    }
}
