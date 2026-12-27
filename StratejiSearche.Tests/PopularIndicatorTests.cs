using StratejiSearche.Core;
using StratejiSearche.Core.Pine;

namespace StratejiSearche.Tests;

/// <summary>
/// Ek göstergeler (PopularIndicators.cs), aynı göstergenin TradingView'deki formülünü yazan Pine Script'lerin sonucuyla karşılaştırılır.
/// Pine yorumlayıcısı kütüphaneden bağımsız hesap yapar.
/// </summary>
public class PopularIndicatorTests
{
    private static readonly List<Candle> Data = TestData.RandomWalk(1500, seed: 33);

    private static double[] Lib(IndicatorKind k, int output = 0, IReadOnlyList<Candle>? data = null)
    {
        var o = Operand.WithDefaults(k);
        o.Output = output;
        return IndicatorLibrary.Compute(o, data ?? Data);
    }

    /// <param name="from">EMA/RMA ilk değerleri farklı başlar; karşılaştırma yakınsadıktan sonra başlar.</param>
    private static void Matches(IndicatorKind kind, string body, int from, double tol = 1e-6)
    {
        var plots = PineScript.Compile("//@version=5\nindicator('x')\n" + body).Run(Data);
        int outputs = IndicatorCatalog.Get(kind).Outputs.Length;
        for (int k = 0; k < outputs; k++)
        {
            var actual = Lib(kind, k);
            for (int i = from; i < Data.Count; i++)
                Assert.True(Math.Abs(plots[k][i] - actual[i]) <= tol * Math.Max(1, Math.Abs(plots[k][i])),
                    $"{kind}/{k} i={i}: Pine {plots[k][i]}, kütüphane {actual[i]}");
        }
    }

    [Fact] public void Hma() => Matches(IndicatorKind.Hma, "plot(ta.hma(close, 9))", 20);

    [Fact] public void Dema() => Matches(IndicatorKind.Dema, "e = ta.ema(close, 20)\nplot(2 * e - ta.ema(e, 20))", 500);

    [Fact]
    public void Tema() => Matches(IndicatorKind.Tema,
        "a = ta.ema(close, 20)\nb = ta.ema(a, 20)\nc = ta.ema(b, 20)\nplot(3 * (a - b) + c)", 500);

    [Fact] public void Vwma() => Matches(IndicatorKind.Vwma, "plot(ta.vwma(close, 20))", 20);

    [Fact] public void Alma() => Matches(IndicatorKind.Alma, "plot(ta.alma(close, 9, 0.85, 6))", 9);

    [Fact]
    public void Kama() => Matches(IndicatorKind.Kama, """
        mom = math.abs(ta.change(close, 10))
        vola = math.sum(math.abs(ta.change(close)), 10)
        er = vola != 0 ? mom / vola : 0
        alpha = math.pow(er * (2 / (2 + 1) - 2 / (30 + 1)) + 2 / (30 + 1), 2)
        kama = 0.0
        kama := na(alpha) ? close : alpha * close + (1 - alpha) * nz(kama[1], close)
        plot(kama)
        """, 1000, 1e-5);

    [Fact]
    public void Keltner() => Matches(IndicatorKind.Keltner,
        "m = ta.ema(close, 20)\na = ta.atr(10)\nplot(m + 2 * a)\nplot(m)\nplot(m - 2 * a)", 500);

    [Fact]
    public void Chandelier() => Matches(IndicatorKind.Chandelier, """
        a = 3 * ta.atr(22)
        ls = ta.highest(close, 22) - a
        lsp = nz(ls[1], ls)
        ls := close[1] > lsp ? math.max(ls, lsp) : ls
        ss = ta.lowest(close, 22) + a
        ssp = nz(ss[1], ss)
        ss := close[1] < ssp ? math.min(ss, ssp) : ss
        var int dir = 1
        dir := close > ssp ? 1 : close < lsp ? -1 : dir
        plot(dir == 1 ? ls : ss)
        plot(dir)
        """, 1000);

    [Fact]
    public void Alligator() => Matches(IndicatorKind.Alligator,
        "j = ta.rma(hl2, 13)\nt = ta.rma(hl2, 8)\nl = ta.rma(hl2, 5)\nplot(j[8])\nplot(t[5])\nplot(l[3])", 600);

    [Fact]
    public void StochRsi() => Matches(IndicatorKind.StochRsi,
        "r = ta.rsi(close, 14)\nk = ta.sma(ta.stoch(r, r, r, 14), 3)\nplot(k)\nplot(ta.sma(k, 3))", 40);

    [Fact] public void Awesome() => Matches(IndicatorKind.Awesome, "plot(ta.sma(hl2, 5) - ta.sma(hl2, 34))", 40);

    [Fact]
    public void Aroon() => Matches(IndicatorKind.Aroon,
        "plot(100 * (ta.highestbars(high, 15) + 14) / 14)\nplot(100 * (ta.lowestbars(low, 15) + 14) / 14)", 20);

    [Fact]
    public void Cmf() => Matches(IndicatorKind.Cmf,
        "ad = high == low ? 0 : (2 * close - low - high) / (high - low) * volume\nplot(math.sum(ad, 20) / math.sum(volume, 20))", 20);

    [Fact]
    public void Trix() => Matches(IndicatorKind.Trix,
        "t = 10000 * ta.change(ta.ema(ta.ema(ta.ema(math.log(close), 18), 18), 18))\nplot(t)\nplot(ta.ema(t, 9))", 700);

    [Fact]
    public void Tsi() => Matches(IndicatorKind.Tsi, "t = 100 * ta.tsi(close, 13, 25)\nplot(t)\nplot(ta.ema(t, 13))", 700);

    [Fact]
    public void UltimateOscillator() => Matches(IndicatorKind.UltimateOsc, """
        h = math.max(high, close[1])
        l = math.min(low, close[1])
        bp = close - l
        tr2 = h - l
        a7 = math.sum(bp, 7) / math.sum(tr2, 7)
        a14 = math.sum(bp, 14) / math.sum(tr2, 14)
        a28 = math.sum(bp, 28) / math.sum(tr2, 28)
        plot(100 * (4 * a7 + 2 * a14 + a28) / 7)
        """, 40);

    [Fact]
    public void WaveTrend() => Matches(IndicatorKind.WaveTrend, """
        esa = ta.ema(hlc3, 10)
        d = ta.ema(math.abs(hlc3 - esa), 10)
        wt1 = ta.ema((hlc3 - esa) / (0.015 * d), 21)
        plot(wt1)
        plot(ta.sma(wt1, 4))
        """, 600);

    [Fact]
    public void SqueezeMomentum() => Matches(IndicatorKind.SqueezeMomentum, """
        m = ta.sma(close, 20)
        dev = 2 * ta.stdev(close, 20)
        rng = 1.5 * ta.sma(ta.tr, 20)
        val = ta.linreg(close - math.avg(math.avg(ta.highest(high, 20), ta.lowest(low, 20)), m), 20, 0)
        plot(val)
        plot(m - dev > m - rng and m + dev < m + rng ? 1 : 0)
        """, 60);

    [Fact]
    public void Vortex() => Matches(IndicatorKind.Vortex, """
        s = math.sum(ta.tr, 14)
        plot(math.sum(math.abs(high - low[1]), 14) / s)
        plot(math.sum(math.abs(low - high[1]), 14) / s)
        """, 20);

    [Fact]
    public void Squeeze_state_is_both_on_and_off()
    {
        var v = Lib(IndicatorKind.SqueezeMomentum, 1);
        Assert.Contains(1.0, v);
        Assert.Contains(0.0, v);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Pivots_come_from_the_previous_complete_period(int period)
    {
        // 1 Ocak 2025 Çarşamba 00:00: gün ve ay başı, ama haftanın ortası
        DateTime Key(DateTime t) => period switch
        {
            1 => t.Date.AddDays(-(((int)t.DayOfWeek + 6) % 7)),
            2 => new DateTime(t.Year, t.Month, 1, 0, 0, 0, DateTimeKind.Utc),
            _ => t.Date
        };
        var groups = Data.GroupBy(x => Key(x.OpenTime)).OrderBy(g => g.Key).ToList();
        double[] Get(int output) => IndicatorLibrary.Compute(Operand.Of(IndicatorKind.PivotPoints, period, output: output), Data);
        var outs = Enumerable.Range(0, 5).Select(Get).ToArray();
        int i = 0;
        for (int g = 0; g < groups.Count; g++)
        {
            bool valid = g > (period == 1 ? 1 : 0);
            double h = 0, l = 0, p = 0;
            if (valid)
            {
                h = (double)groups[g - 1].Max(x => x.High);
                l = (double)groups[g - 1].Min(x => x.Low);
                p = (h + l + (double)groups[g - 1].Last().Close) / 3;
            }
            var expected = new[] { p, 2 * p - l, 2 * p - h, p + h - l, p - h + l };
            foreach (var _ in groups[g])
            {
                for (int k = 0; k < 5; k++)
                    if (valid) Assert.Equal(expected[k], outs[k][i], 6); else Assert.True(double.IsNaN(outs[k][i]));
                i++;
            }
        }
    }

    public static IEnumerable<object[]> NewKinds() =>
        Enum.GetValues<IndicatorKind>().Where(k => k >= IndicatorKind.Hma).Select(k => new object[] { k });

    /// <summary>Fiyatı hiç değişmeyen ve hacimsiz veride sonsuz değer üretmemeli.</summary>
    [Theory]
    [MemberData(nameof(NewKinds))]
    public void Flat_or_short_data_never_gives_infinity(IndicatorKind kind)
    {
        var flat = TestData.Flat(300).Select(x => x with { Volume = 0 }).ToList();
        for (int k = 0; k < IndicatorCatalog.Get(kind).Outputs.Length; k++)
        {
            Assert.DoesNotContain(Lib(kind, k, flat), double.IsInfinity);
            foreach (int n in new[] { 0, 1, 2, 10 }) Assert.Equal(n, Lib(kind, k, Data.Take(n).ToList()).Length);
        }
    }

    /// <summary>Strateji koşulunda, büyük zaman diliminde ve parametre taramasında kullanılabilmeli.</summary>
    [Theory]
    [MemberData(nameof(NewKinds))]
    public void Works_in_strategy_rules_timeframes_and_sweeps(IndicatorKind kind)
    {
        var info = IndicatorCatalog.Get(kind);
        Assert.InRange(info.Params.Length, 1, 4);
        foreach (var p in info.Params) Assert.InRange(p.Default, p.Min, p.Max);

        var line = Operand.WithDefaults(kind);
        bool overlay = kind <= IndicatorKind.PivotPoints;
        var values = IndicatorLibrary.Compute(line, Data).Where(double.IsFinite).OrderBy(v => v).ToList();
        var other = overlay ? Operand.Price() : Operand.Const(Math.Round(values[values.Count / 2], 6));
        var def = new StrategyDefinition
        {
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = other, Op = Comparator.CrossesAbove, Right = line } } },
            ShortEntry = new RuleGroup { Conditions = { new Condition { Left = other, Op = Comparator.CrossesBelow, Right = line } } },
        };
        var r = new BacktestEngine().Run(Data, new RuleBasedStrategy(def).GenerateTargets(Data), new BacktestSettings());
        Assert.True(r.Trades.Count > 5, $"{kind}: {r.Trades.Count} işlem");
        Assert.True(ParameterSweep.GetSlots(def).Count >= info.Params.Length);
        Assert.Contains(IndicatorLibrary.Compute(line.OnTimeframe("4h"), Data), double.IsFinite);
    }

    [Fact]
    public void Twenty_new_indicators_are_in_the_catalog() =>
        Assert.Equal(20, IndicatorCatalog.All.Count(x => x.Kind >= IndicatorKind.Hma));
}
