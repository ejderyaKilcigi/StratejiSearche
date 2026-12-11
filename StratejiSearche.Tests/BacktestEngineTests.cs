using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class BacktestEngineTests
{
    [Fact]
    public void Signal_is_executed_at_next_bar_open()
    {
        var c = TestData.Hourly((100, 100, 100, 100), (110, 120, 105, 115), (115, 116, 114, 115));
        var t = new[] { 1, 1, 1 };
        var r = new BacktestEngine().Run(c, t, TestData.NoCost());

        var trade = Assert.Single(r.Trades);
        Assert.Equal(c[1].OpenTime, trade.EntryTime);
        Assert.Equal(110m, trade.EntryPrice);
    }

    [Fact]
    public void Stop_loss_fills_at_open_when_price_gaps_through_stop()
    {
        var c = TestData.Hourly(
            (100, 100, 100, 100),
            (100, 101, 99, 100),     // giriş 100, stop %5 → 95
            (90, 91, 89, 90),        // stop'un altında açılış (gap)
            (90, 90, 90, 90));
        var s = TestData.NoCost();
        s.StopLossPct = 0.05m;

        var r = new BacktestEngine().Run(c, TestData.Fill(4, 1), s);

        var trade = Assert.Single(r.Trades);
        Assert.Equal("Stop-Loss", trade.ExitReason);
        Assert.Equal(90m, trade.ExitPrice);
    }

    [Fact]
    public void Stop_loss_fills_at_stop_price_without_gap()
    {
        var c = TestData.Hourly((100, 100, 100, 100), (100, 101, 94, 96), (96, 96, 96, 96));
        var s = TestData.NoCost();
        s.StopLossPct = 0.05m;

        var r = new BacktestEngine().Run(c, TestData.Fill(3, 1), s);

        Assert.Equal(95m, Assert.Single(r.Trades).ExitPrice);
    }

    [Fact]
    public void Take_profit_fills_at_open_when_price_gaps_through_target()
    {
        var c = TestData.Hourly((100, 100, 100, 100), (100, 101, 99, 100), (120, 121, 119, 120), (120, 120, 120, 120));
        var s = TestData.NoCost();
        s.TakeProfitPct = 0.10m;

        var r = new BacktestEngine().Run(c, TestData.Fill(4, 1), s);

        var trade = Assert.Single(r.Trades);
        Assert.Equal("Take-Profit", trade.ExitReason);
        Assert.Equal(120m, trade.ExitPrice);
    }

    [Fact]
    public void Gap_beyond_liquidation_price_liquidates_even_with_stop()
    {
        var c = TestData.Hourly((100, 100, 100, 100), (100, 101, 99, 100), (80, 81, 79, 80), (80, 80, 80, 80));
        var s = TestData.NoCost();
        s.Leverage = 10;           // likidasyon ≈ %9.5 aşağıda
        s.StopLossPct = 0.05m;

        var r = new BacktestEngine().Run(c, TestData.Fill(4, 1), s);

        Assert.Equal("Likidasyon", Assert.Single(r.Trades).ExitReason);
        Assert.Equal(1, r.Liquidations);
        Assert.Equal(0m, r.EquityCurve[^1]);
    }

    [Theory]
    [InlineData(0, 1, 1)]    // 00:00 açılışlı 1s mum
    [InlineData(1, 1, 0)]    // 01:00
    [InlineData(8, 1, 1)]
    [InlineData(0, 4, 1)]
    [InlineData(4, 4, 0)]
    [InlineData(0, 24, 3)]   // günlük mum
    public void Funding_events_are_counted_at_00_08_16_utc(int hour, int spanHours, int expected)
    {
        var open = TestData.Start.AddHours(hour);
        Assert.Equal(expected, BacktestEngine.FundingEventsInBar(open, TimeSpan.FromHours(spanHours)));
    }

    [Theory]
    [InlineData(1, -1)]   // long öder
    [InlineData(-1, 1)]   // short alır
    public void Funding_is_paid_by_longs_and_received_by_shorts(int direction, int sign)
    {
        // 26 saatlik düz fiyat: pozisyon 01:00'de açılır, 08:00, 16:00 ve ertesi 00:00'da funding işler
        var c = TestData.Flat(26);
        var s = TestData.NoCost();
        s.FundingRatePer8h = 0.0001m;

        var r = new BacktestEngine().Run(c, TestData.Fill(26, direction), s);

        var trade = Assert.Single(r.Trades);
        decimal expected = sign * 3 * 0.0001m * 10_000m;   // 3 funding × oran × nominal
        Assert.Equal(expected, trade.Pnl);
        Assert.Equal(-expected, trade.Funding);
        Assert.Equal(10_000m + expected, r.EquityCurve[^1]);
    }

    [Fact]
    public void Trade_pnls_sum_to_total_equity_change()
    {
        var c = TestData.RandomWalk(2000);
        var strategy = new RuleBasedStrategy(SampleStrategies.EmaCross(10, 30));
        var s = new BacktestSettings { Leverage = 3, StopLossPct = 0.02m, TakeProfitPct = 0.04m };

        var r = new BacktestEngine().Run(c, strategy.GenerateTargets(c), s);

        Assert.True(r.Trades.Count > 10);
        Assert.Equal(r.EquityCurve[^1] - s.InitialCapital, r.Trades.Sum(t => t.Pnl), 6);
    }

    [Fact]
    public void Profit_factor_is_capped_when_there_are_no_losses()
    {
        var c = TestData.Hourly((100, 100, 100, 100), (100, 100, 100, 100), (110, 110, 110, 110));
        var r = new BacktestEngine().Run(c, TestData.Fill(3, 1), TestData.NoCost());

        Assert.Equal(BacktestEngine.ProfitFactorCap, r.ProfitFactor);
    }

    [Fact]
    public void Settings_clone_is_independent_copy()
    {
        var a = new BacktestSettings { FeeRate = 0.001m, FundingRatePer8h = 0.0002m };
        var b = a.Clone();
        b.FeeRate = 0.005m;

        Assert.Equal(0.001m, a.FeeRate);
        Assert.Equal(0.0002m, b.FundingRatePer8h);
    }
}
