using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class BotTests
{
    private static readonly DateTime T0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Açılış, en yüksek, en düşük, kapanış dizisinden mumlar.</summary>
    private static List<Candle> Bars(params (double O, double H, double L, double C)[] b) =>
        b.Select((x, i) => new Candle(T0.AddHours(i), (decimal)x.O, (decimal)x.H, (decimal)x.L, (decimal)x.C, 1m)).ToList();

    private static List<Candle> Closes(params double[] closes)
    {
        var list = new List<Candle>();
        double prev = closes[0];
        for (int i = 0; i < closes.Length; i++)
        {
            double o = prev, c = closes[i];
            list.Add(new Candle(T0.AddHours(i), (decimal)o, (decimal)Math.Max(o, c), (decimal)Math.Min(o, c), (decimal)c, 1m));
            prev = c;
        }
        return list;
    }

    [Fact]
    public void Grid_levels_arithmetic_and_geometric()
    {
        var a = GridBot.Levels(new GridBotSettings { Lower = 100, Upper = 200, Grids = 4 });
        Assert.Equal(new[] { 100.0, 125, 150, 175, 200 }, a);
        var g = GridBot.Levels(new GridBotSettings { Lower = 100, Upper = 400, Grids = 2, Spacing = GridSpacing.Geometric });
        Assert.Equal(200, g[1], 9);
        Assert.Throws<ArgumentException>(() => GridBot.Levels(new GridBotSettings { Lower = 200, Upper = 100 }));
    }

    [Fact]
    public void Grid_buys_on_the_way_down_and_sells_one_level_up()
    {
        // aralık 90-110, 2 ızgara: seviyeler 90, 100, 110. Başlangıç 105 → 100-110 ızgarası 100'de alış bekler, 90-100 de 90'da
        var s = new GridBotSettings { Lower = 90, Upper = 110, Grids = 2, Investment = 1000, FeeRate = 0 };
        var c = Bars((105, 105, 99, 100), (100, 101, 100, 101), (101, 111, 101, 110));
        var r = GridBot.Run(c, s);
        Assert.Equal(2, r.Fills.Count);                              // 100'de al, 110'da sat
        Assert.Equal(1, r.Fills[0].Side);
        Assert.Equal(100, r.Fills[0].Price);
        Assert.Equal(-1, r.Fills[1].Side);
        Assert.Equal(110, r.Fills[1].Price);
        Assert.Equal(1, r.RoundTrips);
        double q = 1000.0 / (100 + 90);
        Assert.Equal(q * 10, r.GridProfit, 6);
        Assert.Equal(1000 + q * 10, r.Equity[^1], 6);
        Assert.Equal(q * 10 / 10, r.ReturnPct, 6);
    }

    [Fact]
    public void Grid_buys_upper_grids_at_start_and_counts_fees()
    {
        // başlangıç 95: 100-110 ızgarası başta alınır (110'da satılacak)
        var s = new GridBotSettings { Lower = 90, Upper = 110, Grids = 2, Investment = 1000, FeeRate = 0.001 };
        var r = GridBot.Run(Closes(95, 100, 105, 110), s);
        Assert.Equal(1, r.Fills[0].Side);
        Assert.Equal(-1, r.Fills[0].Grid);                            // başlangıç alımı
        Assert.Equal(95, r.Fills[0].Price);
        Assert.Contains(r.Fills, f => f.Side == -1 && f.Price == 110);
        Assert.True(r.GridProfit > 0);
        Assert.True(r.Fees > 0);
        Assert.Equal(1, r.RoundTrips);
    }

    [Fact]
    public void Grid_stop_loss_sells_everything_and_stops()
    {
        var s = new GridBotSettings { Lower = 90, Upper = 110, Grids = 4, Investment = 1000, FeeRate = 0, StopLoss = 85 };
        var r = GridBot.Run(Closes(100, 95, 88, 80, 120), s);
        Assert.Equal("Stop", r.StopReason);
        Assert.Equal(0, r.FinalBase, 9);
        Assert.Equal(-1, r.Fills[^1].Side);
        Assert.Equal(85, r.Fills[^1].Price);
        // durduktan sonra fiyat yükselse de işlem olmaz
        Assert.Equal(r.Equity[^2], r.Equity[^1], 9);
    }

    [Fact]
    public void Grid_round_trips_in_a_sideways_market_make_money()
    {
        var prices = new List<double>();
        for (int k = 0; k < 20; k++) prices.AddRange(new double[] { 100, 104, 108, 104, 100, 96, 92, 96 });
        var r = GridBot.Run(Closes(prices.ToArray()), new GridBotSettings { Lower = 90, Upper = 110, Grids = 10, Investment = 1000, FeeRate = 0.001 });
        Assert.True(r.RoundTrips > 50);
        Assert.True(r.ReturnPct > 0);
        Assert.Equal(100, r.InRangePct);
    }

    [Fact]
    public void Dca_required_capital_and_deviation()
    {
        var s = new DcaBotSettings { BaseOrder = 100, SafetyOrder = 50, MaxSafetyOrders = 3, VolumeScale = 2, DeviationPct = 2, StepScale = 1.5 };
        Assert.Equal(100 + 50 + 100 + 200, DcaBot.RequiredCapital(s), 9);
        Assert.Equal(2, DcaBot.TotalDeviationPct(s, 1), 9);
        Assert.Equal(2 + 3 + 4.5, DcaBot.TotalDeviationPct(s, 3), 9);
    }

    [Fact]
    public void Dca_averages_down_and_takes_profit_from_average()
    {
        var s = new DcaBotSettings
        {
            BaseOrder = 100, SafetyOrder = 100, MaxSafetyOrders = 2, DeviationPct = 10, StepScale = 1, VolumeScale = 1,
            TakeProfitPct = 5, FeeRate = 0, CooldownBars = 1000
        };
        // 100'de al, 90'da güvenlik emri 1, ort. ≈ 94.74 → hedef ≈ 99.47
        var c = Bars((100, 100, 95, 96), (96, 96, 89, 90), (90, 100, 90, 99.9), (99.9, 100, 99, 99.5));
        var r = DcaBot.Run(c, s);
        Assert.Single(r.Deals);
        var d = r.Deals[0];
        Assert.Equal(1, d.SafetyOrders);
        double qty = 1 + 100.0 / 90;
        double avg = 200 / qty;
        Assert.Equal(avg, d.AvgPrice, 6);
        Assert.Equal("Hedef", d.Exit);
        Assert.Equal(avg * 1.05, d.ExitPrice, 6);
        Assert.Equal(10, d.Profit, 6);                                   // kâr = yatırılan × %5
        Assert.Equal(300, r.RequiredCapital);
        Assert.Equal(10.0 / 300 * 100, r.ReturnPct, 6);
    }

    [Fact]
    public void Dca_stop_loss_from_base_price()
    {
        var s = new DcaBotSettings { BaseOrder = 100, SafetyOrder = 100, MaxSafetyOrders = 1, DeviationPct = 5, TakeProfitPct = 2, StopLossPct = 10, FeeRate = 0, CooldownBars = 1000 };
        var r = DcaBot.Run(Closes(100, 100, 94, 85, 80), s);
        var d = r.Deals[0];
        Assert.Equal("Stop", d.Exit);
        Assert.Equal(90, d.ExitPrice, 6);
        Assert.Equal(1, d.SafetyOrders);
        Assert.True(d.Profit < 0);
        Assert.Equal(1, r.Stopped);
    }

    [Fact]
    public void Dca_restarts_after_each_deal_and_waits_for_signal_in_signal_mode()
    {
        var c = Closes(100, 102, 104, 106, 108, 110, 112);
        var s = new DcaBotSettings { BaseOrder = 100, MaxSafetyOrders = 0, TakeProfitPct = 1.5, FeeRate = 0 };
        var r = DcaBot.Run(c, s);
        Assert.True(r.Completed >= 3);

        s.Start = DcaStart.StrategySignal;
        var targets = new int[c.Count];
        targets[3] = 1;                                                  // 3. mum kapanışında sinyal → 4. mumda giriş
        var r2 = DcaBot.Run(c, s, targets);
        Assert.Equal(c[4].OpenTime, r2.Deals[0].Start);
        Assert.Throws<ArgumentException>(() => DcaBot.Run(c, s, null));
    }

    [Fact]
    public void Dca_open_deal_at_end_is_valued_at_last_close()
    {
        var s = new DcaBotSettings { BaseOrder = 100, MaxSafetyOrders = 0, TakeProfitPct = 50, FeeRate = 0 };
        var r = DcaBot.Run(Closes(100, 90, 80), s);
        Assert.Equal("Açık", r.Deals[0].Exit);
        Assert.Equal(-20, r.Deals[0].Profit, 6);
        Assert.Equal(-20, r.ReturnPct, 6);
        Assert.Equal(20, r.MaxDrawdownPct, 6);
    }
}
