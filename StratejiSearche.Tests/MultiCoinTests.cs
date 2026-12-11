using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class MultiCoinTests
{
    private static readonly DateTime T0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Sinüs dalgası üzerine eğim: EMA kesişim stratejisinin işlem açacağı yapay veri.</summary>
    private static List<Candle> Wave(int n, double drift, double start = 100)
    {
        var list = new List<Candle>();
        double prev = start;
        for (int i = 0; i < n; i++)
        {
            double c = start * (1 + drift * i / n) + 8 * Math.Sin(i / 15.0);
            decimal o = (decimal)prev, cl = (decimal)c;
            list.Add(new Candle(T0.AddHours(i), o, Math.Max(o, cl) + 0.5m, Math.Min(o, cl) - 0.5m, cl, 100m));
            prev = c;
        }
        return list;
    }

    private static StrategyDefinition EmaCross() => new()
    {
        Name = "EMA test",
        LongEntry = new RuleGroup { Conditions = { new Condition { Left = Operand.Of(IndicatorKind.Ema, 5), Op = Comparator.CrossesAbove, Right = Operand.Of(IndicatorKind.Ema, 20) } } },
        LongExit = new RuleGroup { Conditions = { new Condition { Left = Operand.Of(IndicatorKind.Ema, 5), Op = Comparator.CrossesBelow, Right = Operand.Of(IndicatorKind.Ema, 20) } } },
    };

    private static BacktestSettings Settings() => new() { AllowShort = false, FundingRatePer8h = 0 };

    [Fact]
    public void Evaluate_matches_a_normal_backtest()
    {
        var candles = Wave(1000, 0.5);
        var def = EmaCross();
        var row = MultiCoinScan.Evaluate(def, "AAAUSDT", candles, Settings());
        var direct = new BacktestEngine().Run(candles, new RuleBasedStrategy(def).GenerateTargets(candles), Settings());

        Assert.True(row.Ok);
        Assert.Equal(direct.Trades.Count, row.Trades);
        Assert.True(row.Trades > 0);
        Assert.Equal(Math.Round((double)direct.TotalReturnPct, 2), row.ReturnPct);
        Assert.Equal(Math.Round((double)(candles[^1].Close / candles[0].Close - 1) * 100, 2), row.BuyHoldPct);
        Assert.Equal(row.ReturnPct - row.BuyHoldPct, row.ExcessPct, 9);
    }

    [Fact]
    public void Too_little_data_is_an_error_and_short_history_is_flagged()
    {
        var row = MultiCoinScan.Evaluate(EmaCross(), "NEWUSDT", Wave(50, 0), Settings());
        Assert.False(row.Ok);

        var late = MultiCoinScan.Evaluate(EmaCross(), "NEWUSDT", Wave(400, 0), Settings(), requestedFromUtc: T0.AddDays(-30));
        Assert.True(late.Ok);
        Assert.True(late.ShortHistory);
        var full = MultiCoinScan.Evaluate(EmaCross(), "OLDUSDT", Wave(400, 0), Settings(), requestedFromUtc: T0);
        Assert.False(full.ShortHistory);
    }

    [Fact]
    public void Rank_puts_low_trade_and_failed_rows_last()
    {
        var rows = new List<MultiCoinRow>
        {
            new() { Symbol = "A", ReturnPct = 10, Trades = 20, MaxDrawdownPct = 20 },
            new() { Symbol = "B", ReturnPct = 50, Trades = 2 },                       // az işlem
            new() { Symbol = "C", ReturnPct = 30, Trades = 15, MaxDrawdownPct = 5 },
            new() { Symbol = "D", Error = "veri yok" },
            new() { Symbol = "E", ReturnPct = -5, Trades = 10, MaxDrawdownPct = 8 },
        };
        Assert.Equal(new[] { "C", "A", "E", "B", "D" }, MultiCoinScan.Rank(rows, MultiCoinMetric.Return, 5).Select(r => r.Symbol));
        // getiri / düşüş: C = 6, A = 0.5
        Assert.Equal("C", MultiCoinScan.Rank(rows, MultiCoinMetric.ReturnOverDrawdown, 5)[0].Symbol);
        // en az işlem 0: B en üste çıkar
        Assert.Equal("B", MultiCoinScan.Rank(rows, MultiCoinMetric.Return, 0)[0].Symbol);
    }

    [Fact]
    public void Summary_counts_profitable_and_buy_hold_beaters()
    {
        var rows = new List<MultiCoinRow>
        {
            new() { Symbol = "A", ReturnPct = 10, BuyHoldPct = 20, MaxDrawdownPct = 10 },
            new() { Symbol = "B", ReturnPct = 30, BuyHoldPct = -10, MaxDrawdownPct = 20 },
            new() { Symbol = "C", ReturnPct = -6, BuyHoldPct = -20, MaxDrawdownPct = 30 },
            new() { Symbol = "D", Error = "x" },
        };
        var s = MultiCoinScan.Summarize(rows);
        Assert.Equal(3, s.Tested);
        Assert.Equal(1, s.Failed);
        Assert.Equal(2, s.Profitable);
        Assert.Equal(2, s.BeatBuyHold);
        Assert.Equal(10, s.MedianReturn);
        Assert.Equal(11.33, s.AverageReturn);
        Assert.Equal(20, s.MedianDrawdown);
    }

    [Fact]
    public async Task RunAsync_tests_every_symbol_and_reports_download_errors()
    {
        var data = new Dictionary<string, List<Candle>>
        {
            ["UPUSDT"] = Wave(800, 1.0),
            ["FLATUSDT"] = Wave(800, 0),
        };
        var rows = await MultiCoinScan.RunAsync(EmaCross(), new[] { "UPUSDT", "FLATUSDT", "BADUSDT" },
            (s, _) => data.TryGetValue(s, out var c) ? Task.FromResult(c) : throw new HttpRequestException("400"),
            Settings(), T0, null, CancellationToken.None);

        Assert.Equal(3, rows.Count);
        Assert.True(rows.Single(r => r.Symbol == "UPUSDT").Ok);
        Assert.True(rows.Single(r => r.Symbol == "FLATUSDT").Ok);
        Assert.Contains("veri alınamadı", rows.Single(r => r.Symbol == "BADUSDT").Error);
    }

    [Fact]
    public async Task RunAsync_can_be_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MultiCoinScan.RunAsync(EmaCross(), new[] { "A" },
            (_, _) => Task.FromResult(Wave(300, 0)), Settings(), T0, null, cts.Token));
    }

    private static MarketTicker T(string s, decimal qv) => new(s, 1m, 0, 0, 1, 1, 1, qv);

    [Fact]
    public void Top_by_volume_skips_stablecoins_fiat_and_leveraged_tokens()
    {
        var tickers = new[]
        {
            T("BTCUSDT", 900), T("USDCUSDT", 2000), T("FDUSDUSDT", 1500), T("EURUSDT", 800), T("ETHUSDT", 700),
            T("BTCUPUSDT", 650), T("ETHDOWNUSDT", 640), T("JUPUSDT", 300), T("ETHBTC", 5000), T("SOLUSDT", 600), T("DEADUSDT", 0)
        };
        Assert.Equal(new[] { "BTCUSDT", "ETHUSDT", "SOLUSDT", "JUPUSDT" }, MultiCoinScan.TopByVolume(tickers, 10));
        Assert.Equal(new[] { "BTCUSDT", "ETHUSDT" }, MultiCoinScan.TopByVolume(tickers, 2));
    }

    [Fact]
    public void Parse_symbols_adds_usdt_when_missing()
    {
        Assert.Equal(new[] { "BTCUSDT", "ETHUSDT", "SOLBTC", "BNBUSDT", "DOGEUSDT" },
            MultiCoinScan.ParseSymbols("btc, ETHUSDT ; solbtc\nBNB  doge btc"));
    }
}
