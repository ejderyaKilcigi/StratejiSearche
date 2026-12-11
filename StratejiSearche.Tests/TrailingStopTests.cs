using System.Text.Json;
using System.Text.Json.Serialization;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class TrailingStopTests
{
    private static BacktestSettings WithTrailing(TrailingMode mode, double value, bool forLong = true, bool forShort = true)
    {
        var s = TestData.NoCost();
        s.Trailing = new TrailingStopConfig { Mode = mode, Value = value, AtrPeriod = 3, ForLong = forLong, ForShort = forShort };
        return s;
    }

    [Fact]
    public void Percent_trailing_stop_follows_highest_high_and_closes_long()
    {
        // Giriş 100; tepe 120 -> %10 iz stop 108; sonra düşüş 108'i keser
        var c = TestData.Hourly(
            (100, 100, 100, 100),
            (100, 110, 99, 110),
            (110, 120, 109, 118),
            (118, 119, 105, 106),
            (106, 107, 100, 101));
        var r = new BacktestEngine().Run(c, TestData.Fill(5, 1), WithTrailing(TrailingMode.Percent, 10));
        var t = Assert.Single(r.Trades);
        Assert.Equal("İz süren stop", t.ExitReason);
        Assert.Equal(108m, t.ExitPrice);
        Assert.Equal(c[3].OpenTime, t.ExitTime);
    }

    [Fact]
    public void Trailing_stop_never_moves_against_position()
    {
        var c = TestData.Hourly(
            (100, 100, 100, 100),
            (100, 120, 100, 120),
            (120, 121, 110, 111),   // stop 108.9 -> kesilmez, stop geri çekilmez
            (111, 112, 108.5m, 109));
        var r = new BacktestEngine().Run(c, TestData.Fill(4, 1), WithTrailing(TrailingMode.Percent, 10));
        var t = Assert.Single(r.Trades);
        Assert.Equal("İz süren stop", t.ExitReason);
        Assert.Equal(108.9m, t.ExitPrice);
    }

    [Fact]
    public void Percent_trailing_stop_closes_short()
    {
        var c = TestData.Hourly(
            (100, 100, 100, 100),
            (100, 101, 90, 90),
            (90, 91, 80, 82),
            (82, 95, 81, 94));
        var r = new BacktestEngine().Run(c, TestData.Fill(4, -1), WithTrailing(TrailingMode.Percent, 10));
        var t = Assert.Single(r.Trades);
        Assert.Equal(-1, t.Direction);
        Assert.Equal("İz süren stop", t.ExitReason);
        Assert.Equal(88m, t.ExitPrice);
        Assert.True(t.Pnl > 0);
    }

    [Fact]
    public void Long_only_trailing_does_not_touch_shorts()
    {
        var c = TestData.Hourly(
            (100, 100, 100, 100),
            (100, 101, 90, 90),
            (90, 91, 80, 82),
            (82, 95, 81, 94));
        var r = new BacktestEngine().Run(c, TestData.Fill(4, -1), WithTrailing(TrailingMode.Percent, 10, forShort: false));
        var t = Assert.Single(r.Trades);
        Assert.Equal("Test sonu", t.ExitReason);
    }

    [Fact]
    public void Fixed_stop_wins_when_tighter_than_trailing()
    {
        var c = TestData.Hourly(
            (100, 100, 100, 100),
            (100, 100, 97, 98),
            (98, 99, 90, 91));
        var s = WithTrailing(TrailingMode.Percent, 10);
        s.StopLossPct = 0.02m;
        var r = new BacktestEngine().Run(c, TestData.Fill(3, 1), s);
        Assert.Equal("Stop-Loss", r.Trades[0].ExitReason);
        Assert.Equal(98m, r.Trades[0].ExitPrice);
    }

    [Fact]
    public void Atr_trailing_stop_uses_atr_multiple()
    {
        var c = TestData.RandomWalk(400, seed: 5);
        var s = WithTrailing(TrailingMode.Atr, 2);
        var r = new BacktestEngine().Run(c, TestData.Fill(c.Count, 1), s);
        // sinyal hep long: stoptan sonra aynı yöne yeniden girilmez, tek işlem kalır
        var t = Assert.Single(r.Trades);
        Assert.Equal("İz süren stop", t.ExitReason);
        var atr = TradeSimulator.TrailingAtr(s, c)!;
        int exit = c.FindIndex(x => x.OpenTime == t.ExitTime);
        // stop = her kapanışta (en yüksek tepe - 2×ATR) değerlerinin en büyüğü; geri çekilmez
        // (ATR'nin ilk değerleri NaN: o mumlarda stop yoktur)
        double stop = double.NegativeInfinity, high = (double)c[1].Open;
        for (int k = 1; k < exit; k++)
        {
            high = Math.Max(high, (double)c[k].High);
            if (double.IsFinite(atr[k])) stop = Math.Max(stop, high - 2 * atr[k]);
        }
        Assert.Equal(Math.Min((double)c[exit].Open, stop), (double)t.ExitPrice, 6);
    }

    [Fact]
    public void No_trailing_when_disabled()
    {
        var c = TestData.RandomWalk(300, seed: 5);
        var off = new BacktestEngine().Run(c, TestData.Fill(c.Count, 1), TestData.NoCost());
        Assert.DoesNotContain(off.Trades, t => t.ExitReason == "İz süren stop");
    }

    [Fact]
    public void ForStrategy_copies_only_active_trailing()
    {
        var def = SampleStrategies.EmaCross(10, 30);
        Assert.Null(TestData.NoCost().ForStrategy(def).Trailing);
        def.Trailing = new TrailingStopConfig { Mode = TrailingMode.Atr, Value = 2.5, AtrPeriod = 10 };
        var s = TestData.NoCost().ForStrategy(def);
        Assert.NotNull(s.Trailing);
        Assert.NotSame(def.Trailing, s.Trailing);
        Assert.Equal(2.5, s.Trailing!.Value);
        Assert.Equal(TrailingMode.Atr, s.Trailing.Mode);
    }

    [Fact]
    public void Sweep_offers_trailing_slot_and_applies_value()
    {
        var def = SampleStrategies.EmaCross(10, 30);
        Assert.DoesNotContain(ParameterSweep.GetSlots(def), x => x.IsTrailing);
        def.Trailing = new TrailingStopConfig { Mode = TrailingMode.Percent, Value = 3 };
        var slot = Assert.Single(ParameterSweep.GetSlots(def), x => x.IsTrailing);

        var d = ParameterSweep.Clone(def);
        var s = TestData.NoCost();
        ParameterSweep.Apply(d, s, new[] { new SweepRange { Slot = slot, From = 1, To = 5, Step = 1 } }, new[] { 4.0 });
        Assert.Equal(4.0, d.Trailing.Value);
        Assert.Equal(4.0, s.Trailing!.Value);
        Assert.Equal(3, def.Trailing.Value);
    }

    [Fact]
    public void Trailing_config_survives_json_round_trip()
    {
        var def = SampleStrategies.EmaCross(10, 30);
        def.Trailing = new TrailingStopConfig { Mode = TrailingMode.Atr, Value = 1.5, AtrPeriod = 21, ForShort = false };
        var opts = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        var back = JsonSerializer.Deserialize<StrategyDefinition>(JsonSerializer.Serialize(def, opts), opts)!;
        Assert.Equal(TrailingMode.Atr, back.Trailing.Mode);
        Assert.Equal(1.5, back.Trailing.Value);
        Assert.Equal(21, back.Trailing.AtrPeriod);
        Assert.False(back.Trailing.ForShort);

        // eski kayıtlarda alan yok: varsayılan kapalı
        var old = JsonSerializer.Deserialize<StrategyDefinition>("{\"Name\":\"x\"}", opts)!;
        Assert.False(old.Trailing.Active);
    }

    [Theory]
    [InlineData(TrailingMode.Percent)]
    [InlineData(TrailingMode.Atr)]
    public void Paper_session_matches_backtest_with_trailing(TrailingMode mode)
    {
        var H = TimeSpan.FromHours(1);
        var c = TestData.RandomWalk(2000, seed: 11);
        var def = SampleStrategies.EmaCross(10, 30);
        def.Trailing = new TrailingStopConfig { Mode = mode, Value = mode == TrailingMode.Percent ? 1.5 : 2, AtrPeriod = 14 };
        var s = new BacktestSettings { Leverage = 2, StopLossPct = 0, TakeProfitPct = 0, FundingRatePer8h = 0 };
        const int warmup = 400;

        var session = new PaperTradingSession(def, "TEST", "1h", H, s, c.Take(warmup));
        for (int k = warmup; k < c.Count; k++)
        {
            var batch = new List<Candle> { c[k] };
            if (k + 1 < c.Count)
            {
                var n = c[k + 1];
                batch.Add(new Candle(n.OpenTime, n.Open, n.Open, n.Open, n.Open, 0));
            }
            session.OnCandles(batch, c[k].OpenTime + H + TimeSpan.FromSeconds(5));
        }

        // Backtest tüm veri üzerinde (ATR aynı olsun), uyarı bölgesinde işlem yok
        var targets = new RuleBasedStrategy(def).GenerateTargets(c);
        for (int i = 0; i < warmup; i++) targets[i] = 0;
        var bt = new BacktestEngine().Run(c, targets, s.ForStrategy(def));
        var closed = bt.Trades.Where(t => t.ExitReason != "Test sonu").ToList();

        Assert.Contains(closed, t => t.ExitReason == "İz süren stop");
        Assert.Equal(closed, session.Trades);
    }

    [Fact]
    public void Relative_timeframe_x2_on_15m_equals_30m()
    {
        var t0 = new DateTime(2025, 1, 6, 0, 0, 0, DateTimeKind.Utc);
        var rng = new Random(7);
        double p = 100;
        var c = new List<Candle>();
        for (int i = 0; i < 400; i++)
        {
            double o = p; p *= 1 + (rng.NextDouble() - 0.5) * 0.02;
            c.Add(new Candle(t0.AddMinutes(15 * i), (decimal)o, (decimal)Math.Max(o, p) + 0.5m, (decimal)Math.Min(o, p) - 0.5m, (decimal)p, 1));
        }
        var rsi = Operand.Of(IndicatorKind.Rsi, 14);
        var rel = IndicatorLibrary.Compute(rsi.OnTimeframe("x2"), c);
        var abs = IndicatorLibrary.Compute(rsi.OnTimeframe("30m"), c);
        Assert.Equal(abs, rel);
        Assert.Contains(rel, double.IsFinite);
        Assert.Equal(TimeSpan.FromMinutes(45), MultiTimeframe.SpanFor("x3", TimeSpan.FromMinutes(15)));
        Assert.True(MultiTimeframe.IsHigher("x2", TimeSpan.FromHours(4)));
    }

    [Fact]
    public void Relative_timeframe_display_name()
    {
        Assert.Equal("2× grafik", MultiTimeframe.DisplayName("x2"));
        Assert.Equal("Grafikle aynı", MultiTimeframe.DisplayName(""));
        Assert.Equal("4h", MultiTimeframe.DisplayName("4h"));
        Assert.Contains("2× grafik", Operand.Of(IndicatorKind.Rsi, 14).OnTimeframe("x2").Describe());
    }
}
