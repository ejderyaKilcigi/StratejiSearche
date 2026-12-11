using System.Text.Json;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class MultiTimeframeTests
{
    private static readonly DateTime T0 = new(2025, 1, 6, 0, 0, 0, DateTimeKind.Utc);   // pazartesi

    private static List<Candle> Hourly(int n, Func<int, double>? price = null)
    {
        price ??= i => 100 + i;
        return Enumerable.Range(0, n).Select(i =>
        {
            decimal c = (decimal)price(i), o = (decimal)price(Math.Max(0, i - 1));
            return new Candle(T0.AddHours(i), o, Math.Max(o, c) + 1, Math.Min(o, c) - 1, c, 10);
        }).ToList();
    }

    [Fact]
    public void Resample_builds_4h_candles()
    {
        var h = Hourly(10);
        var four = MultiTimeframe.Resample(h, TimeSpan.FromHours(4));
        Assert.Equal(3, four.Count);
        Assert.Equal(T0, four[0].OpenTime);
        Assert.Equal(h[0].Open, four[0].Open);
        Assert.Equal(h[3].Close, four[0].Close);
        Assert.Equal(h.Take(4).Max(x => x.High), four[0].High);
        Assert.Equal(h.Take(4).Min(x => x.Low), four[0].Low);
        Assert.Equal(40, four[0].Volume);
        Assert.Equal(2, h.Skip(8).Count());   // son 4s mumu yarım
        Assert.Equal(T0.AddHours(8), four[2].OpenTime);
    }

    [Fact]
    public void Weekly_buckets_start_on_monday()
    {
        var sunday = new DateTime(2025, 1, 12, 23, 0, 0, DateTimeKind.Utc);
        Assert.Equal(T0, MultiTimeframe.BucketOpen(sunday, TimeSpan.FromDays(7)));
        Assert.Equal(T0.AddDays(7), MultiTimeframe.BucketOpen(sunday.AddHours(1), TimeSpan.FromDays(7)));
    }

    [Fact]
    public void Higher_timeframe_value_uses_only_closed_candles()
    {
        var h = Hourly(12);
        // 4s kapanış fiyatı: 00-04 mumu 04:00'te kapanır (kapanış = h[3].Close = 103)
        var v = IndicatorLibrary.Compute(Operand.Price().OnTimeframe("4h"), h);
        Assert.True(double.IsNaN(v[0]) && double.IsNaN(v[2]));   // ilk 4s mumu henüz kapanmadı
        Assert.Equal(103, v[3]);                                  // 03:00 mumunun kapanışında (04:00) kapandı
        Assert.Equal(103, v[6]);
        Assert.Equal(107, v[7]);
        Assert.Equal(111, v[11]);
    }

    [Fact]
    public void Indicator_on_higher_timeframe_equals_indicator_on_resampled_candles()
    {
        var h = Hourly(24 * 40, i => 100 + 10 * Math.Sin(i / 30.0) + i * 0.01);
        var op = Operand.Of(IndicatorKind.Ema, 10).OnTimeframe("1d");
        var mapped = IndicatorLibrary.Compute(op, h);
        var daily = MultiTimeframe.Resample(h, TimeSpan.FromDays(1));
        var direct = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Ema, 10), daily);
        // 5. günün son saatlik mumu (kapanış = 6. gün 00:00) 5. günlük mumun değerini görür
        int idx = 24 * 5 + 23;
        Assert.Equal(direct[5], mapped[idx], 9);
        Assert.Equal(direct[4], mapped[idx - 1], 9);              // bir saat önce gün henüz kapanmamıştı
    }

    [Fact]
    public void Same_or_lower_timeframe_is_ignored()
    {
        var h = Hourly(50);
        var plain = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Sma, 5), h);
        Assert.Equal(plain, IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Sma, 5).OnTimeframe("1h"), h));
        Assert.Equal(plain, IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Sma, 5).OnTimeframe("15m"), h));
    }

    [Fact]
    public void Key_describe_and_json_include_timeframe()
    {
        var a = Operand.Of(IndicatorKind.Ema, 50);
        var b = a.OnTimeframe("4h");
        Assert.NotEqual(a.Key(), b.Key());
        Assert.EndsWith("[4h]", b.Describe());
        Assert.Equal(a.Key(), b.WithoutTimeframe().Key());
        var back = JsonSerializer.Deserialize<Operand>(JsonSerializer.Serialize(b))!;
        Assert.Equal("4h", back.Timeframe);
        // eski kayıtlar (Timeframe alanı yok) sorunsuz okunur
        var old = JsonSerializer.Deserialize<Operand>("{\"Kind\":4,\"P1\":20}")!;
        Assert.Null(old.Timeframe);
        Assert.False(old.HasTimeframe);
        Assert.False(Operand.Const(5).OnTimeframe("4h").HasTimeframe);
    }

    [Fact]
    public void Mtf_sample_strategy_takes_only_trend_direction_trades()
    {
        // 4s trend yukarı: sinüslü yükseliş; short olmamalı
        var h = Hourly(24 * 30, i => 100 + i * 0.2 + 8 * Math.Sin(i / 5.0));
        var targets = new RuleBasedStrategy(StrategyStore.MtfSample()).GenerateTargets(h);
        Assert.Contains(1, targets);
        Assert.DoesNotContain(-1, targets.Skip(24 * 10));
    }
}
