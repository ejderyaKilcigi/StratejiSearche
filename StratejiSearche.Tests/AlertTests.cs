using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class AlertTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static List<Candle> Bars(params double[] closes) =>
        closes.Select((c, i) => new Candle(T0.AddHours(i), (decimal)c, (decimal)c, (decimal)c, (decimal)c, 1m)).ToList();

    [Fact]
    public void Price_cross_needs_previous_price_on_the_other_side()
    {
        Assert.False(AlertEvaluator.PriceHit(Comparator.CrossesAbove, 100, null, 105));    // ilk bakış: geçiş yok
        Assert.True(AlertEvaluator.PriceHit(Comparator.CrossesAbove, 100, 99, 100));
        Assert.False(AlertEvaluator.PriceHit(Comparator.CrossesAbove, 100, 101, 105));     // zaten üstündeydi
        Assert.True(AlertEvaluator.PriceHit(Comparator.CrossesBelow, 100, 101, 99.5));
        Assert.True(AlertEvaluator.PriceHit(Comparator.Above, 100, null, 100.1));
        Assert.True(AlertEvaluator.PriceHit(Comparator.Below, 100, null, 99));
    }

    [Fact]
    public void Percent_move_uses_lookback_closes()
    {
        var c = Bars(100, 110, 99);
        Assert.Equal(-10, AlertEvaluator.PercentMove(c, 1)!.Value, 6);
        Assert.Equal(-1, AlertEvaluator.PercentMove(c, 2)!.Value, 6);
        Assert.Null(AlertEvaluator.PercentMove(c, 3));
    }

    [Fact]
    public void Indicator_condition_is_checked_on_last_bar()
    {
        var cond = new Condition { Left = Operand.Price(), Op = Comparator.CrossesAbove, Right = Operand.Const(105), WithinBars = 1 };
        Assert.True(AlertEvaluator.ConditionAtLast(cond, Bars(100, 101, 106)));
        Assert.False(AlertEvaluator.ConditionAtLast(cond, Bars(100, 106, 107)));
    }

    [Fact]
    public void Interval_and_bar_open()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), AlertEvaluator.IntervalSpan("15m"));
        Assert.Equal(TimeSpan.FromHours(4), AlertEvaluator.IntervalSpan("4h"));
        Assert.Equal(TimeSpan.FromDays(1), AlertEvaluator.IntervalSpan("1d"));
        Assert.Equal(T0.AddHours(4), AlertEvaluator.BarOpen(T0.AddHours(5).AddMinutes(30), TimeSpan.FromHours(4)));
    }

    private sealed class Feed
    {
        public Dictionary<string, decimal> Prices = new();
        public List<Candle> Candles = new();
        public int CandleCalls;
    }

    private static (AlertMonitor M, List<AlertHit> Hits) Monitor(List<PriceAlert> alerts, Feed f)
    {
        var m = new AlertMonitor(() => alerts,
            (syms, _) => Task.FromResult(f.Prices.Where(kv => syms.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value)),
            (_, _, _) => { f.CandleCalls++; return Task.FromResult(f.Candles.ToList()); });
        var hits = new List<AlertHit>();
        m.Triggered += hits.Add;
        return (m, hits);
    }

    [Fact]
    public async Task Once_price_alert_fires_once_and_disables()
    {
        var a = new PriceAlert { Symbol = "BTCUSDT", Interval = "1h", Op = Comparator.CrossesAbove, Level = 100 };
        var f = new Feed();
        var (m, hits) = Monitor(new() { a }, f);

        f.Prices["BTCUSDT"] = 99; await m.TickPricesAsync(T0, default);
        Assert.Empty(hits);
        f.Prices["BTCUSDT"] = 101; await m.TickPricesAsync(T0.AddSeconds(10), default);
        Assert.Single(hits);
        Assert.False(a.Enabled);
        Assert.Equal(1, a.TriggerCount);
        f.Prices["BTCUSDT"] = 99; await m.TickPricesAsync(T0.AddSeconds(20), default);
        f.Prices["BTCUSDT"] = 102; await m.TickPricesAsync(T0.AddSeconds(30), default);
        Assert.Single(hits);
    }

    [Fact]
    public async Task Repeating_alert_fires_at_most_once_per_bar()
    {
        var a = new PriceAlert { Symbol = "ETHUSDT", Interval = "1h", Op = Comparator.Above, Level = 100, Frequency = AlertFrequency.OncePerBar };
        var f = new Feed();
        var (m, hits) = Monitor(new() { a }, f);
        f.Prices["ETHUSDT"] = 101;
        await m.TickPricesAsync(T0.AddMinutes(1), default);
        await m.TickPricesAsync(T0.AddMinutes(30), default);
        Assert.Single(hits);
        await m.TickPricesAsync(T0.AddHours(1).AddMinutes(1), default);   // yeni mum
        Assert.Equal(2, hits.Count);
        Assert.True(a.Enabled);
    }

    [Fact]
    public async Task Candle_alerts_evaluate_only_newly_closed_bars()
    {
        var a = new PriceAlert
        {
            Symbol = "BTCUSDT", Interval = "1h", Kind = AlertKind.PercentMove, MovePct = 5, LookbackBars = 1,
            Frequency = AlertFrequency.OncePerBar
        };
        var f = new Feed { Candles = Bars(100, 100, 110) };   // son kapanan mum T0+2h, %10 hareket
        var (m, hits) = Monitor(new() { a }, f);

        // T0+3h açılan mum devam ediyor: T0+2h mumu az önce kapandı → çalar
        var now = T0.AddHours(3).AddMinutes(1);
        await m.TickCandlesAsync(now, default);
        Assert.Single(hits);
        Assert.Contains("+10", hits[0].Message);

        // aynı saatte tekrar: yeni mum kapanmadı, veri bile istenmez
        int calls = f.CandleCalls;
        await m.TickCandlesAsync(now.AddMinutes(10), default);
        Assert.Equal(calls, f.CandleCalls);
        Assert.Single(hits);
    }

    [Fact]
    public async Task Stale_bar_does_not_fire_on_first_look()
    {
        var a = new PriceAlert { Symbol = "BTCUSDT", Interval = "1h", Kind = AlertKind.PercentMove, MovePct = 5 };
        var f = new Feed { Candles = Bars(100, 100, 110) };   // son mum T0+2h, ama saat çok ileride (veri eski)
        var (m, hits) = Monitor(new() { a }, f);
        await m.TickCandlesAsync(T0.AddHours(10), default);
        Assert.Empty(hits);
        Assert.True(a.Enabled);
    }

    [Fact]
    public async Task Indicator_alert_fires_on_close()
    {
        var a = new PriceAlert
        {
            Symbol = "BTCUSDT", Interval = "1h", Kind = AlertKind.Indicator,
            Condition = new Condition { Left = Operand.Price(), Op = Comparator.CrossesAbove, Right = Operand.Const(105), WithinBars = 1 }
        };
        var f = new Feed { Candles = Bars(100, 101, 106, 50) };   // son eleman (T0+3h) devam eden mum, sayılmaz
        var (m, hits) = Monitor(new() { a }, f);
        await m.TickCandlesAsync(T0.AddHours(3).AddMinutes(2), default);
        Assert.Single(hits);
        Assert.Equal(106m, hits[0].Price);
        Assert.False(a.Enabled);
    }

    [Fact]
    public void Store_round_trips_alerts_with_conditions()
    {
        string path = Path.Combine(Path.GetTempPath(), "alerts-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var list = new List<PriceAlert>
            {
                new() { Symbol = "SOLUSDT", Interval = "4h", Op = Comparator.CrossesBelow, Level = 123.45, Note = "destek" },
                new()
                {
                    Kind = AlertKind.Indicator, Frequency = AlertFrequency.OncePerBar, SendTelegram = false,
                    Condition = new Condition { Left = Operand.Of(IndicatorKind.Rsi, 14), Op = Comparator.CrossesAbove, Right = Operand.Const(70) }
                }
            };
            AlertStore.Save(list, path);
            Assert.Contains("CrossesBelow", File.ReadAllText(path));
            var back = AlertStore.Load(path);
            Assert.Equal(2, back.Count);
            Assert.Equal(123.45, back[0].Level);
            Assert.Equal("destek", back[0].Note);
            Assert.Equal(AlertKind.Indicator, back[1].Kind);
            Assert.Equal(IndicatorKind.Rsi, back[1].Condition!.Left.Kind);
            Assert.False(back[1].SendTelegram);
            Assert.Empty(AlertStore.Load(path + ".missing"));
        }
        finally { File.Delete(path); }
    }
}
