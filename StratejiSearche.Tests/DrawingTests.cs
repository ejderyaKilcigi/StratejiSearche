using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class DrawingTests
{
    private static ChartDrawing D(DrawingKind k, params (double X, double Y)[] pts)
    {
        var d = new ChartDrawing { Kind = k };
        foreach (var (x, y) in pts) { d.X.Add(x); d.Y.Add(y); }
        return d;
    }

    [Fact]
    public void Retracement_levels_run_from_second_point_to_first()
    {
        // 100'den 200'e yükseliş: 0 = 200, 0.5 = 150, 0.618 = 138.2, 1 = 100
        Assert.Equal(200, DrawingGeometry.RetracementPrice(100, 200, 0), 9);
        Assert.Equal(150, DrawingGeometry.RetracementPrice(100, 200, 0.5), 9);
        Assert.Equal(138.2, DrawingGeometry.RetracementPrice(100, 200, 0.618), 9);
        Assert.Equal(100, DrawingGeometry.RetracementPrice(100, 200, 1), 9);

        var s = DrawingGeometry.Build(D(DrawingKind.FibRetracement, (0, 100), (10, 200)), 1);
        Assert.Equal(DrawingGeometry.RetracementLevels.Length, s.Labels.Count);
        Assert.Contains(s.Segments, g => Math.Abs(g.Y1 - 138.2) < 1e-9 && g.X1 == 0 && g.X2 == 10);
    }

    [Fact]
    public void Extension_projects_ab_move_from_c()
    {
        // A=100, B=200, C=150: 1.0 -> 250, 1.618 -> 311.8
        Assert.Equal(250, DrawingGeometry.ExtensionPrice(100, 200, 150, 1), 9);
        Assert.Equal(311.8, DrawingGeometry.ExtensionPrice(100, 200, 150, 1.618), 9);
        var partial = DrawingGeometry.Build(D(DrawingKind.FibExtension, (0, 100), (5, 200)), 1);
        Assert.Empty(partial.Labels);   // C noktası yokken seviye çizilmez
        var full = DrawingGeometry.Build(D(DrawingKind.FibExtension, (0, 100), (5, 200), (8, 150)), 1);
        Assert.Equal(DrawingGeometry.ExtensionLevels.Length, full.Labels.Count);
    }

    [Fact]
    public void Time_zones_follow_fibonacci_numbers()
    {
        var s = DrawingGeometry.Build(D(DrawingKind.FibTimeZones, (10, 1), (12, 1)), 1);
        Assert.Equal(DrawingGeometry.TimeZoneNumbers.Select(z => 10 + 2.0 * z), s.VLines);
    }

    [Fact]
    public void Fan_rays_pass_through_levels_at_second_point_time()
    {
        var s = DrawingGeometry.Build(D(DrawingKind.FibFan, (0, 100), (10, 200)), 1);
        // 0.5 ışını, B'nin zamanında 150'den geçer: eğim 5/birim, x=40'ta 300
        Assert.Contains(s.Segments, g => g.X1 == 0 && g.Y1 == 100 && Math.Abs(g.X2 - 40) < 1e-9 && Math.Abs(g.Y2 - 300) < 1e-9);
    }

    [Fact]
    public void Measure_reports_change_percent_bars_and_duration()
    {
        double hour = 1.0 / 24;
        string t = DrawingGeometry.MeasureText(0, 100, 12 * hour, 110, hour);
        Assert.Contains("+10,00%", t);
        Assert.Contains("12 mum", t);
        Assert.Contains("12sa 0dk", t);
        Assert.Contains("−", DrawingGeometry.MeasureText(0, 100, hour, 95, hour));
    }

    [Fact]
    public void Points_needed_and_single_point_tools()
    {
        Assert.Equal(1, ChartDrawing.PointsNeeded(DrawingKind.HorizontalLine));
        Assert.Equal(3, ChartDrawing.PointsNeeded(DrawingKind.FibExtension));
        Assert.Single(DrawingGeometry.Build(D(DrawingKind.HorizontalLine, (0, 42)), 1).HLines);
    }

    [Fact]
    public void Distance_to_segment()
    {
        Assert.Equal(5, DrawingGeometry.DistanceToSegment(5, 5, 0, 0, 10, 0), 9);
        Assert.Equal(5, DrawingGeometry.DistanceToSegment(-3, 4, 0, 0, 10, 0), 9);   // uca olan uzaklık
    }

    [Fact]
    public void Drawings_and_column_order_survive_json_round_trip()
    {
        var s = new MarketWatchSettings { ColumnOrder = new() { "last", "sym", "pct", "chg" } };
        s.Drawings["BTCUSDT"] = new() { D(DrawingKind.TrendLine, (45000.5, 100), (45001.5, 110)) };
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var back = System.Text.Json.JsonSerializer.Deserialize<MarketWatchSettings>(json)!;
        Assert.Equal(new[] { "last", "sym", "pct", "chg" }, back.ColumnOrder);
        var d = Assert.Single(back.Drawings["BTCUSDT"]);
        Assert.Equal(DrawingKind.TrendLine, d.Kind);
        Assert.Equal(new[] { 100.0, 110.0 }, d.Y);
    }

    [Fact]
    public void Per_line_width_and_opacity_fall_back_to_defaults()
    {
        var ind = new ChartIndicator { Width = 2f, Widths = { 3f }, Opacities = { 40, 150 } };
        Assert.Equal(3f, ind.WidthOf(0));
        Assert.Equal(2f, ind.WidthOf(1));      // eksik: genel kalınlık
        Assert.Equal(40, ind.OpacityOf(0));
        Assert.Equal(100, ind.OpacityOf(1));   // 0-100 arasına sıkıştırılır
        Assert.Equal(100, ind.OpacityOf(2));   // eksik: tam opak

        var back = System.Text.Json.JsonSerializer.Deserialize<ChartIndicator>(System.Text.Json.JsonSerializer.Serialize(ind))!;
        Assert.Equal(new[] { 3f }, back.Widths);
        Assert.Equal(new[] { 40, 150 }, back.Opacities);
    }
}
