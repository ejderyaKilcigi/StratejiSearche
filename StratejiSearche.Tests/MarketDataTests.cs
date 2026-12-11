using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class MarketDataTests
{
    [Fact]
    public void Parses_binance_24h_ticker_json()
    {
        const string json = """
        [{"symbol":"BTCUSDT","priceChange":"-277.68000000","priceChangePercent":"-0.592","lastPrice":"46642.57000000",
          "highPrice":"47441.16000000","lowPrice":"46211.53000000","volume":"12345.678","quoteVolume":"575000000.12"},
         {"symbol":"XRPUSDT","priceChange":"-0.00190000","priceChangePercent":"-0.243","lastPrice":"0.77900000",
          "highPrice":"0.79","lowPrice":"0.77","volume":"1","quoteVolume":"0.78"}]
        """;
        var t = MarketDataService.ParseTickers(json);

        Assert.Equal(2, t.Count);
        Assert.Equal("BTCUSDT", t[0].Symbol);
        Assert.Equal(46642.57m, t[0].LastPrice);
        Assert.Equal(-277.68m, t[0].PriceChange);
        Assert.Equal(-0.592m, t[0].PriceChangePercent);
        Assert.Equal(0.779m, t[1].LastPrice);
    }

    [Fact]
    public void Settings_round_trip_with_indicators_and_groups()
    {
        var s = new MarketWatchSettings();
        s.ChartIndicators.Add(new ChartIndicator { Op = Operand.Of(IndicatorKind.Ichimoku, 9, 26, 52, 2), Visible = false, Width = 2.5f, Colors = { "#112233" } });
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var back = System.Text.Json.JsonSerializer.Deserialize<MarketWatchSettings>(System.Text.Json.JsonSerializer.Serialize(s, options), options)!;

        Assert.Equal(s.ChartIndicators.Select(o => o.Op.Key()), back.ChartIndicators.Select(o => o.Op.Key()));
        Assert.False(back.ChartIndicators[^1].Visible);
        Assert.Equal(2.5f, back.ChartIndicators[^1].Width);
        Assert.Equal("#112233", back.ChartIndicators[^1].Colors[0]);
        Assert.Equal(s.Groups.Count, back.Groups.Count);
        Assert.Contains("BTCUSDT", back.Groups[0].Symbols);
    }

    [Theory]
    [InlineData(IndicatorKind.Rsi, new[] { 30.0, 70.0 })]
    [InlineData(IndicatorKind.Ema, new double[0])]
    public void Guide_levels_for_oscillators(IndicatorKind kind, double[] expected)
    {
        Assert.Equal(expected, MarketWatchSettings.GuideLevels(kind));
    }
}
