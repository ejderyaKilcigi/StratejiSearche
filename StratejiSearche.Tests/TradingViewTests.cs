using System.Text.Json;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class TradingViewTests
{
    [Fact]
    public void Frames_and_splits_messages()
    {
        string a = TradingViewService.Frame("{\"m\":\"x\"}");
        Assert.Equal("~m~9~m~{\"m\":\"x\"}", a);
        var parts = TradingViewService.SplitFrames(a + "~m~4~m~~h~7");
        Assert.Equal(2, parts.Count);
        Assert.Equal("{\"m\":\"x\"}", parts[0]);
        Assert.Equal("~h~7", parts[1]);
    }

    [Fact]
    public void Merges_series_bars_and_updates_same_time()
    {
        var list = new List<Candle>();
        using var d1 = JsonDocument.Parse("""
        {"m":"timescale_update","p":["cs_1",{"sds_1":{"s":[
          {"i":0,"v":[1765670400,57.1,57.5,56.9,57.2,0]},
          {"i":1,"v":[1765756800,57.2,57.9,57.0,57.8,0]}],"ns":{"d":"","indexes":[]},"t":"s1"}}]}
        """);
        TradingViewService.MergeSeries(list, d1.RootElement);
        using var d2 = JsonDocument.Parse("""
        {"m":"du","p":["cs_1",{"sds_1":{"s":[{"i":1,"v":[1765756800,57.2,58.1,57.0,58.0]}]}}]}
        """);
        TradingViewService.MergeSeries(list, d2.RootElement);

        Assert.Equal(2, list.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765670400).UtcDateTime, list[0].OpenTime);
        Assert.Equal(57.1m, list[0].Open);
        Assert.Equal(58.1m, list[1].High);
        Assert.Equal(58.0m, list[1].Close);
    }

    [Fact]
    public void Maps_symbols_and_intervals()
    {
        Assert.Equal("CRYPTOCAP:USDT.D", TradingViewService.TvSymbol("usdt.d"));
        Assert.Equal("240", TradingViewService.TvInterval("4h"));
        Assert.Equal("1D", TradingViewService.TvInterval("1d"));
        Assert.True(AssetCatalog.IsDominance("TOTAL3"));
        Assert.Equal(AssetSource.Dominance, AssetCatalog.Classify("others.d"));
    }
}
