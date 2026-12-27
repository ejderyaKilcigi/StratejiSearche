using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class AreaFillTests
{
    [Fact]
    public void Single_piece_when_lines_do_not_cross()
    {
        var x = new double[] { 0, 1, 2 };
        var p = AreaFillGeometry.Build(x, new double[] { 5, 6, 7 }, new double[] { 1, 2, 3 });
        var piece = Assert.Single(p);
        Assert.True(piece.Up);
        // önce üst çizgi ileri, sonra alt çizgi geri
        Assert.Equal(new double[] { 0, 1, 2, 2, 1, 0 }, piece.X);
        Assert.Equal(new double[] { 5, 6, 7, 3, 2, 1 }, piece.Y);
    }

    [Fact]
    public void Splits_at_crossing_with_interpolated_point()
    {
        var p = AreaFillGeometry.Build(new double[] { 0, 1 }, new double[] { 1, -1 }, new double[] { 0, 0 });
        Assert.Equal(2, p.Count);
        Assert.True(p[0].Up);
        Assert.False(p[1].Up);
        Assert.Contains(0.5, p[0].X);      // kesişme x=0.5'te
        Assert.Contains(0.5, p[1].X);
    }

    [Fact]
    public void Nan_gap_breaks_the_area()
    {
        var x = new double[] { 0, 1, 2, 3, 4 };
        var a = new double[] { double.NaN, 5, 5, double.NaN, 5 };
        var b = new double[] { 1, 1, 1, 1, 1 };
        var p = AreaFillGeometry.Build(x, a, b);
        Assert.Single(p);   // tek noktalık parça (x=4) çizilmez
        Assert.Equal(new double[] { 1, 2, 2, 1 }, p[0].X);
    }

    [Fact]
    public void Ichimoku_future_matches_shifted_spans_of_later_bars()
    {
        var all = TestData.RandomWalk(300, seed: 7);
        var past = all.Take(250).ToList();
        var opA = Operand.Of(IndicatorKind.Ichimoku, 9, 26, 52, 2);
        var opB = Operand.Of(IndicatorKind.Ichimoku, 9, 26, 52, 3);
        var (fa, fb) = IndicatorLibrary.IchimokuFuture(opA, past);
        var a = IndicatorLibrary.Compute(opA, all);
        var b = IndicatorLibrary.Compute(opB, all);

        Assert.Equal(26, fa.Length);
        for (int k = 0; k < 26; k++)
        {
            Assert.Equal(a[250 + k], fa[k], 9);
            Assert.Equal(b[250 + k], fb[k], 9);
        }
    }

    [Fact]
    public void Ranges_are_suggested_in_order_from_guide_levels()
    {
        var fills = new List<AreaFill>();
        for (int i = 0; i < 3; i++) fills.Add(AreaFill.NextRange(fills, MarketWatchSettings.GuideLevels(IndicatorKind.Rsi)));
        Assert.All(fills, f => Assert.True(f.Band));
        Assert.Equal(new (double?, double?)[] { (30, 70), (null, 30), (70, null) }, fills.Select(f => (f.Min, f.Max)));
        Assert.Equal(fills[1].UpColor, fills[2].UpColor);
        Assert.NotEqual(fills[0].UpColor, fills[1].UpColor);

        // Williams %R seviyeleri büyükten küçüğe tanımlı: alt değer yine küçük olan
        var w = AreaFill.NextRange(new List<AreaFill>(), MarketWatchSettings.GuideLevels(IndicatorKind.WilliamsR));
        Assert.Equal((-80, -20), (w.Min, w.Max));
    }

    [Fact]
    public void Ranges_survive_saving_and_old_records_are_not_ranges()
    {
        var s = new MarketWatchSettings();
        s.ChartIndicators.Add(new ChartIndicator
        {
            Op = Operand.Of(IndicatorKind.Rsi, 14),
            Fills = new() { AreaFill.Range(30, 70, "#00FF00"), AreaFill.Range(null, 30, "#FF0000") }
        });
        var back = MarketWatchSettings.FromJson(s.ToJson()).ChartIndicators[0].Fills!;
        Assert.Equal((true, 30d, 70d, "#00FF00"), (back[0].Band, back[0].Min, back[0].Max, back[0].UpColor));
        Assert.Null(back[1].Min);
        Assert.Equal(30, back[1].Max);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<AreaFill>("{\"From\":0,\"To\":-1,\"Level\":70}")!.Band);
    }

    [Fact]
    public void Ichimoku_has_default_cloud_and_fills_copy_independently()
    {
        Assert.Single(ChartIndicator.DefaultFills(IndicatorKind.Ichimoku));
        Assert.Empty(ChartIndicator.DefaultFills(IndicatorKind.Ema));
        var f = ChartIndicator.DefaultFills(IndicatorKind.Ichimoku)[0];
        Assert.Equal((2, 3), (f.From, f.To));
        var c = f.Copy();
        c.Opacity = 80;
        Assert.NotEqual(c.Opacity, f.Opacity);
    }
}
