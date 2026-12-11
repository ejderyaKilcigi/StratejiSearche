using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class TrendBotTests
{
    private static readonly DateTime T0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static List<Candle> FromCloses(IEnumerable<double> closes, double wick = 0.3)
    {
        var list = new List<Candle>();
        double? prev = null;
        int i = 0;
        foreach (var c in closes)
        {
            double o = prev ?? c;
            list.Add(new Candle(T0.AddHours(i++), (decimal)o, (decimal)(Math.Max(o, c) + wick), (decimal)(Math.Min(o, c) - wick), (decimal)c, 1m));
            prev = c;
        }
        return list;
    }

    /// <summary>Yatay (sinüs) → güçlü yükseliş → tepe ve sert düşüş.</summary>
    private static List<double> RangeThenTrend()
    {
        var p = new List<double>();
        // gürültülü, ortalamaya dönen yatay piyasa (ADX düşük)
        var rnd = new Random(42);
        double x = 100;
        for (int i = 0; i < 300; i++) { x += 0.3 * (100 - x) + (rnd.NextDouble() - 0.5) * 2.5; p.Add(x); }
        double last = p[^1];
        for (int i = 1; i <= 200; i++) p.Add(last + i * 0.6 + Math.Sin(i / 3.0));
        last = p[^1];
        for (int i = 1; i <= 60; i++) p.Add(last - i * 1.5);
        return p;
    }

    [Fact]
    public void Breakout_enters_on_channel_break_and_exits_on_trailing_stop()
    {
        var c = FromCloses(RangeThenTrend());
        var s = new BreakoutSettings { EntryPeriod = 20, ExitPeriod = 0, AtrPeriod = 14, AtrMultiplier = 3, FeeRate = 0 };
        var r = BreakoutBot.Run(c, s);
        Assert.NotEmpty(r.Trades);
        // trendin büyük kısmı tek bir long işlemle yakalanır ve iz süren stopla kapanır
        var best = r.Trades.MaxBy(t => t.Pnl)!;
        Assert.Equal(1, best.Direction);
        Assert.Equal("İz süren stop", best.ExitReason);
        Assert.True(best.ExitPrice > best.EntryPrice * 1.5m);
        Assert.True(r.ReturnPct > 40);
        Assert.All(r.Trades, t => Assert.Equal(1, t.Direction));   // short kapalı
    }

    [Fact]
    public void Trailing_stop_only_moves_in_the_trade_direction()
    {
        var c = FromCloses(RangeThenTrend());
        var r = BreakoutBot.Run(c, new BreakoutSettings { EntryPeriod = 20, ExitPeriod = 0, FeeRate = 0 });
        var t = r.Trades.MaxBy(x => x.Pnl)!;
        var trail = r.StopTrail.Where(x => x.Time >= t.EntryTime && x.Time < t.ExitTime).Select(x => x.Stop).ToList();
        for (int i = 1; i < trail.Count; i++) Assert.True(trail[i] >= trail[i - 1] - 1e-9);
    }

    [Fact]
    public void Breakout_short_side_and_gap_through_stop_exits_at_open()
    {
        var p = new List<double>();
        for (int i = 0; i < 60; i++) p.Add(100 + Math.Sin(i / 2.0));
        for (int i = 1; i <= 40; i++) p.Add(100 - i * 1.0);
        var c = FromCloses(p);
        // son mum: yukarı boşlukla açılır, stopun çok üstünde
        var last = c[^1];
        c.Add(new Candle(last.OpenTime.AddHours(1), last.Close + 30, last.Close + 31, last.Close + 29, last.Close + 30, 1));
        var r = BreakoutBot.Run(c, new BreakoutSettings { EntryPeriod = 20, ExitPeriod = 0, AllowLong = false, AllowShort = true, FeeRate = 0 });
        var t = r.Trades[^1];
        Assert.Equal(-1, t.Direction);
        Assert.Equal("İz süren stop", t.ExitReason);
        Assert.Equal(last.Close + 30, t.ExitPrice);   // stoptan değil, boşluklu açılıştan çıkılır
        Assert.Contains(r.Trades, x => x.Direction == -1 && x.Pnl > 0);   // düşüş trendi short ile kazanılır
    }

    [Fact]
    public void Breakout_equity_matches_trades_and_fees_reduce_result()
    {
        var c = FromCloses(RangeThenTrend());
        var noFee = BreakoutBot.Run(c, new BreakoutSettings { FeeRate = 0, Capital = 1000 });
        Assert.Equal(1000 + noFee.Trades.Sum(t => (double)t.Pnl), noFee.Equity[^1], 6);
        var fee = BreakoutBot.Run(c, new BreakoutSettings { FeeRate = 0.002, Capital = 1000 });
        Assert.True(fee.Equity[^1] < noFee.Equity[^1]);
        Assert.True(fee.Fees > 0);
    }

    [Fact]
    public void Regime_bot_grids_in_range_and_breaks_out_in_trend()
    {
        var c = FromCloses(RangeThenTrend());
        var s = new RegimeSettings
        {
            TrendOn = 25, TrendOff = 20, GridLookback = 60, Grids = 10,
            Breakout = new BreakoutSettings { EntryPeriod = 20, ExitPeriod = 0, FeeRate = 0.001, Capital = 1000 }
        };
        var r = RegimeBot.Run(c, s);
        Assert.Contains(r.Switches, x => x.To == MarketRegime.Range);
        Assert.Contains(r.Switches, x => x.To == MarketRegime.Trend);
        Assert.True(r.GridRoundTrips > 0);
        Assert.NotEmpty(r.Trades);
        Assert.True(r.TrendTimePct > 0 && r.RangeTimePct > 0);
        // hesaplar tutarlı: sonuç = sermaye + grid sonucu + kırılım sonucu
        Assert.Equal(1000 + r.GridPnl + r.BreakoutPnl, r.Equity[^1], 6);
        Assert.Equal(r.Regimes.Length, c.Count);
    }

    [Fact]
    public void Regime_switches_respect_hysteresis()
    {
        var c = FromCloses(RangeThenTrend());
        var s = new RegimeSettings { TrendOn = 25, TrendOff = 20, GridLookback = 60, Breakout = new BreakoutSettings { FeeRate = 0 } };
        var r = RegimeBot.Run(c, s);
        foreach (var sw in r.Switches.Skip(1))
        {
            if (sw.To == MarketRegime.Trend) Assert.True(sw.Adx >= 25);
            else Assert.True(sw.Adx < 20);
        }
        for (int i = 1; i < r.Switches.Count; i++) Assert.NotEqual(r.Switches[i - 1].To, r.Switches[i].To);
        Assert.Throws<ArgumentException>(() => RegimeBot.Run(c, new RegimeSettings { TrendOn = 20, TrendOff = 25 }));
    }
}
