using StratejiSearche.Core;

namespace StratejiSearche.Tests;

[Collection("AssetCatalog")]   // AssetCatalog sabit (static) durum tutar
public class AssetDataTests
{
    private static void LoadSampleBinance() => AssetCatalog.SetBinanceSymbols(new()
    {
        ("BTCUSDT", "BTC", "USDT"), ("BTCTRY", "BTC", "TRY"), ("ETHBTC", "ETH", "BTC"),
        ("ETHUSDT", "ETH", "USDT"), ("SOLUSDT", "SOL", "USDT"), ("BTCFDUSD", "BTC", "FDUSD"),
    });

    [Fact]
    public void Classifies_symbols_by_source()
    {
        LoadSampleBinance();
        Assert.Equal(AssetSource.Binance, AssetCatalog.Classify("btcusdt"));
        Assert.Equal(AssetSource.Dominance, AssetCatalog.Classify("BTC.D"));
        Assert.Equal(AssetSource.Dominance, AssetCatalog.Classify("usdt.d"));
        Assert.Equal(AssetSource.Yahoo, AssetCatalog.Classify("THYAO.IS"));
        Assert.Equal(AssetSource.Yahoo, AssetCatalog.Classify("AAPL"));
        Assert.Equal(AssetSource.Yahoo, AssetCatalog.Classify("^GSPC"));
    }

    [Fact]
    public void Local_suggestions_rank_exact_and_usdt_first()
    {
        LoadSampleBinance();
        var s = AssetCatalog.MatchLocal("btc");
        Assert.Equal("BTCUSDT", s[0].Symbol);
        Assert.Contains(s, x => x.Symbol == "BTC.D");
        Assert.Contains(s, x => x.Symbol == "BTCTRY");

        var d = AssetCatalog.MatchLocal("usdt.");
        Assert.Equal("USDT.D", d[0].Symbol);
        Assert.Equal(AssetSource.Dominance, d[0].Source);

        Assert.Empty(AssetCatalog.MatchLocal("   "));
    }

    [Fact]
    public void Folds_turkish_letters_for_search()
    {
        Assert.Equal("Turk Hava Yollari", AssetCatalog.FoldTurkish("Türk Hava Yolları"));
        Assert.Equal("ISCI SOGUK", AssetCatalog.FoldTurkish("İŞÇİ SOĞUK"));
    }

    private const string YahooChart = """
    {"chart":{"result":[{"meta":{"currency":"TRY","symbol":"THYAO.IS","fullExchangeName":"Istanbul",
      "regularMarketPrice":332.75,"regularMarketChangePercent":-0.374,"regularMarketDayHigh":339.75,
      "regularMarketDayLow":329.25,"regularMarketVolume":347931,"longName":"Turk Hava Yollari A.O.","chartPreviousClose":330},
      "timestamp":[1797238800,1797242400,1797246000,1797249600],
      "indicators":{"quote":[{"open":[330,331,null,333],"high":[332,334,null,335],"low":[329,330,null,332],
        "close":[331,333,null,334],"volume":[100,200,null,300]}]}}],"error":null}}
    """;

    [Fact]
    public void Parses_yahoo_chart_and_skips_empty_rows()
    {
        var (c, meta) = YahooFinanceService.ParseChart(YahooChart);
        Assert.Equal(3, c.Count);
        Assert.Equal(331m, c[1].Open);
        Assert.Equal(334m, c[2].Close);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797238800).UtcDateTime, c[0].OpenTime);
        Assert.NotNull(meta);
        Assert.Equal("Turk Hava Yollari A.O.", meta!.Name);
        Assert.Equal("TRY", meta.Currency);
    }

    [Fact]
    public void Yahoo_ticker_uses_daily_change_percent()
    {
        var t = YahooFinanceService.ParseTicker("THYAO.IS", YahooChart);
        Assert.NotNull(t);
        Assert.Equal(332.75m, t!.LastPrice);
        Assert.Equal(-0.374m, t.PriceChangePercent);
        Assert.True(t.PriceChange < 0 && t.PriceChange > -2);
        Assert.Equal(339.75m, t.HighPrice);
    }

    [Fact]
    public void Yahoo_chart_error_is_reported()
    {
        const string json = """{"chart":{"result":null,"error":{"code":"Not Found","description":"No data found, symbol may be delisted"}}}""";
        var ex = Assert.Throws<InvalidOperationException>(() => YahooFinanceService.ParseChart(json));
        Assert.Contains("delisted", ex.Message);
    }

    [Fact]
    public void Aggregates_hourly_bars_to_four_hours()
    {
        var t0 = new DateTime(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc);
        var src = Enumerable.Range(0, 6).Select(i => new Candle(t0.AddHours(i), 10 + i, 20 + i, 5 + i, 11 + i, 1)).ToList();
        var a = YahooFinanceService.Aggregate(src, TimeSpan.FromHours(4));
        Assert.Equal(2, a.Count);
        Assert.Equal(t0, a[0].OpenTime);
        Assert.Equal(10m, a[0].Open);
        Assert.Equal(23m, a[0].High);
        Assert.Equal(5m, a[0].Low);
        Assert.Equal(14m, a[0].Close);
        Assert.Equal(4m, a[0].Volume);
        Assert.Equal(t0.AddHours(4), a[1].OpenTime);
    }

    [Fact]
    public void Parses_yahoo_search_with_bist_first()
    {
        const string json = """
        {"quotes":[{"symbol":"TKGBY","shortname":"Turkiye Garanti Bankasi","quoteType":"EQUITY","exchDisp":"OQX"},
          {"symbol":"GARAN.IS","shortname":"GARANTI BANKASI","quoteType":"EQUITY","exchDisp":"IST"},
          {"symbol":"BTC-USD","shortname":"Bitcoin USD","quoteType":"CRYPTOCURRENCY","exchDisp":"CCC"}]}
        """;
        var s = YahooFinanceService.ParseSearch(json);
        Assert.Equal(2, s.Count);
        Assert.Equal("GARAN.IS", s[0].Symbol);
        Assert.Equal("IST · Hisse", s[0].Exchange);
    }

    [Fact]
    public void Parses_coingecko_global_dominance()
    {
        const string json = """
        {"data":{"market_cap_percentage":{"btc":57.123456,"eth":11.2,"usdt":4.85},"updated_at":1797260000}}
        """;
        var (v, at) = DominanceService.ParseGlobal(json);
        Assert.Equal(57.1235m, v["BTC.D"]);
        Assert.Equal(4.85m, v["USDT.D"]);
        Assert.False(v.ContainsKey("SOL.D"));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797260000).UtcDateTime, at);
    }

    [Fact]
    public void Builds_dominance_candles_from_snapshots()
    {
        var t0 = new DateTime(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc);
        var pts = new List<(DateTime, decimal)>
        {
            (t0.AddMinutes(1), 57.0m), (t0.AddMinutes(20), 57.4m), (t0.AddMinutes(50), 56.9m),
            (t0.AddMinutes(70), 57.2m)
        };
        var c = DominanceService.BuildCandles(pts, TimeSpan.FromHours(1));
        Assert.Equal(2, c.Count);
        Assert.Equal(57.0m, c[0].Open);
        Assert.Equal(57.4m, c[0].High);
        Assert.Equal(56.9m, c[0].Low);
        Assert.Equal(56.9m, c[0].Close);
        Assert.Equal(56.9m, c[1].Open);   // bir önceki kapanıştan açılır
        Assert.Equal(57.2m, c[1].Close);
    }

    [Fact]
    public void Lab_symbol_normalization_keeps_stocks_and_fixes_crypto()
    {
        LoadSampleBinance();
        Assert.Equal("BTCUSDT", AssetCatalog.NormalizeLabSymbol("btc"));
        Assert.Equal("BTCUSDT", AssetCatalog.NormalizeLabSymbol("BTC/USDT"));
        Assert.Equal("ETHBTC", AssetCatalog.NormalizeLabSymbol("eth-btc"));
        Assert.Equal("ASELS.IS", AssetCatalog.NormalizeLabSymbol(" asels.is "));
        Assert.Equal("AAPL", AssetCatalog.NormalizeLabSymbol("aapl"));
        Assert.Equal("BRK-B", AssetCatalog.NormalizeLabSymbol("BRK-B"));
        Assert.Equal("^XU100", AssetCatalog.NormalizeLabSymbol("^xu100"));
        Assert.Equal("BTC.D", AssetCatalog.NormalizeLabSymbol("btc.d"));
        Assert.Equal(AssetSource.Yahoo, AssetCatalog.Classify(AssetCatalog.NormalizeLabSymbol("asels.is")));
    }

    [Fact]
    public void Lab_symbol_normalization_without_binance_list()
    {
        AssetCatalog.SetBinanceSymbols(new());
        try
        {
            Assert.Equal("AVAXUSDT", AssetCatalog.NormalizeLabSymbol("avax"));
            Assert.Equal("ASELS.IS", AssetCatalog.NormalizeLabSymbol("asels.is"));   // eskiden ASELS.ISUSDT oluyordu
            Assert.Equal("USDT.D", AssetCatalog.NormalizeLabSymbol("usdt.d"));
        }
        finally { LoadSampleBinance(); }
    }

    [Fact]
    public void Backtest_history_keeps_only_closed_candles_after_start()
    {
        var day = TimeSpan.FromDays(1);
        var t0 = new DateTime(2026, 3, 2, 7, 0, 0, DateTimeKind.Utc);
        var list = Enumerable.Range(0, 5).Select(i => new Candle(t0.AddDays(i), 1, 1, 1, 1, 1)).ToList();
        var now = t0.AddDays(4).AddHours(3);   // son mum henüz kapanmadı
        var res = AssetDataService.ClosedSince(list, t0.AddHours(1), day, now);
        Assert.Equal(3, res.Count);
        Assert.Equal(t0.AddDays(1), res[0].OpenTime);
        Assert.Equal(t0.AddDays(3), res[^1].OpenTime);
    }

    [Fact]
    public void Periods_per_year_follow_trading_days()
    {
        // yalnızca hafta içi günlük mumlar (borsa): yılda ~260
        var list = new List<Candle>();
        for (var d = new DateTime(2025, 1, 1, 7, 0, 0, DateTimeKind.Utc); d < new DateTime(2026, 1, 1); d = d.AddDays(1))
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) list.Add(new Candle(d, 1, 1, 1, 1, 1));
        double py = AssetDataService.EstimatePeriodsPerYear(list, 365);
        Assert.InRange(py, 250, 265);
        Assert.Equal(365, AssetDataService.EstimatePeriodsPerYear(list.Take(10).ToList(), 365));   // az veri: varsayılan
    }

    [Fact]
    public void Dominance_history_is_stored_locally()
    {
        string db = Path.Combine(Path.GetTempPath(), $"dom_{Guid.NewGuid():N}.db");
        try
        {
            var svc = new DominanceService(db);
            var t = new DateTime(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc);
            svc.Record(new() { ["BTC.D"] = 57m }, t);
            svc.Record(new() { ["BTC.D"] = 57m }, t);   // aynı an tekrar yazılmaz
            Assert.Equal(t, svc.HistoryStart("btc.d"));
            Assert.Null(svc.HistoryStart("ETH.D"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(db); } catch { }
        }
    }
}
