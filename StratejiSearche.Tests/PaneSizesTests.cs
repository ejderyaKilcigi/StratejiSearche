using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class PaneSizesTests
{
    [Fact]
    public void Defaults_when_nothing_saved()
    {
        Assert.Equal(new[] { 100.0, 40 }, PaneSizes.Weights(new[] { "price", "rsi" }, null));
        Assert.Equal(new[] { 100.0, 30, 30 }, PaneSizes.Weights(new[] { "price", "rsi", "macd" }, null));
    }

    [Fact]
    public void New_panel_gets_average_of_saved_ones()
    {
        var saved = new Dictionary<string, double> { ["price"] = 100, ["rsi"] = 200, ["macd"] = 100 };
        Assert.Equal(new[] { 100.0, 200, 100, 150 }, PaneSizes.Weights(new[] { "price", "rsi", "macd", "cci" }, saved));
    }

    [Fact]
    public void First_divider_scales_all_oscillators_together()
    {
        Assert.Equal(new[] { 300.0, 400, 200 }, PaneSizes.Drag(new[] { 600.0, 200, 100 }, 0, -300, 50));
    }

    [Fact]
    public void Other_dividers_change_only_neighbours()
    {
        Assert.Equal(new[] { 600.0, 150, 150 }, PaneSizes.Drag(new[] { 600.0, 200, 100 }, 1, -50, 50));
        Assert.Equal(new[] { 600.0, 250, 50 }, PaneSizes.Drag(new[] { 600.0, 200, 100 }, 1, 500, 50));
    }

    [Theory]
    [InlineData(-5000)]
    [InlineData(5000)]
    [InlineData(130)]
    public void No_panel_goes_below_minimum_and_total_is_kept(double dy)
    {
        var h = PaneSizes.Drag(new[] { 600.0, 200, 60 }, 0, dy, 50);
        Assert.All(h, v => Assert.True(v >= 50 - 1e-9));
        Assert.Equal(860, h.Sum(), 6);
    }

    [Fact]
    public void Tiny_window_does_not_throw_or_shrink_further()
    {
        var h = PaneSizes.Drag(new[] { 40.0, 30, 20 }, 0, 25, 50);
        Assert.Equal(new[] { 40.0, 30, 20 }, h);
    }

    [Fact]
    public void Settings_roundtrip()
    {
        var s = new MarketWatchSettings { GuideLines = true, PaneHeights = PaneSizes.ToWeights(new[] { "price", "rsi" }, new[] { 400.0, 600 }) };
        var r = MarketWatchSettings.FromJson(s.ToJson());
        Assert.True(r.GuideLines);
        Assert.Equal(150, r.PaneHeights!["rsi"]);
        Assert.Null(MarketWatchSettings.FromJson("{}").PaneHeights);
    }
}
