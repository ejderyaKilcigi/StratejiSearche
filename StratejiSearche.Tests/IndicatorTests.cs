using System.Collections.Concurrent;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

/// <summary>Hızlı (kayan) gösterge hesaplarını, basit O(n·p) referans hesaplarla karşılaştırır.</summary>
public class IndicatorTests
{
    private static readonly List<Candle> Data = TestData.RandomWalk(3000);

    private static void AssertSame(double[] expected, double[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            if (double.IsNaN(expected[i])) { Assert.True(double.IsNaN(actual[i]), $"i={i} NaN bekleniyordu"); continue; }
            double tol = 1e-7 * Math.Max(1, Math.Abs(expected[i]));
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tol, $"i={i}: {expected[i]} != {actual[i]}");
        }
    }

    private static double[] NaiveSma(double[] v, int p)
    {
        var r = Enumerable.Repeat(double.NaN, v.Length).ToArray();
        for (int i = p - 1; i < v.Length; i++)
        {
            double s = 0; bool ok = true;
            for (int j = i - p + 1; j <= i; j++) { if (double.IsNaN(v[j])) { ok = false; break; } s += v[j]; }
            if (ok) r[i] = s / p;
        }
        return r;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(200)]
    public void Sma_matches_reference(int p)
    {
        var close = Data.Select(x => (double)x.Close).ToArray();
        AssertSame(NaiveSma(close, p), IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Sma, p), Data));
    }

    [Theory]
    [InlineData(20, 2.0, 0)]
    [InlineData(20, 2.0, 2)]
    [InlineData(50, 1.5, 0)]
    public void Bollinger_matches_reference(int p, double k, int output)
    {
        var close = Data.Select(x => (double)x.Close).ToArray();
        var mid = NaiveSma(close, p);
        var expected = Enumerable.Repeat(double.NaN, close.Length).ToArray();
        for (int i = p - 1; i < close.Length; i++)
        {
            double sum = 0;
            for (int j = i - p + 1; j <= i; j++) sum += (close[j] - mid[i]) * (close[j] - mid[i]);
            double std = Math.Sqrt(sum / p);
            expected[i] = output == 0 ? mid[i] + k * std : mid[i] - k * std;
        }
        AssertSame(expected, IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Bollinger, p, k, 0, output), Data));
    }

    [Theory]
    [InlineData(14, 3, 0)]
    [InlineData(14, 3, 1)]
    [InlineData(5, 1, 0)]
    public void Stochastic_matches_reference(int p, int d, int output)
    {
        int n = Data.Count;
        var k = Enumerable.Repeat(double.NaN, n).ToArray();
        for (int i = p - 1; i < n; i++)
        {
            double hh = double.MinValue, ll = double.MaxValue;
            for (int j = i - p + 1; j <= i; j++) { hh = Math.Max(hh, (double)Data[j].High); ll = Math.Min(ll, (double)Data[j].Low); }
            k[i] = hh == ll ? 50 : ((double)Data[i].Close - ll) / (hh - ll) * 100;
        }
        var expected = output == 0 ? k : NaiveSma(k, d);
        AssertSame(expected, IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Stochastic, p, d, 0, output), Data));
    }

    [Fact]
    public void Shared_cache_gives_same_signals_as_private_cache()
    {
        var def = SampleStrategies.BollingerStoch();
        var plain = new RuleBasedStrategy(def).GenerateTargets(Data);

        var cache = new ConcurrentDictionary<string, double[]>();
        var first = new RuleBasedStrategy(def, cache).GenerateTargets(Data);
        var second = new RuleBasedStrategy(def, cache).GenerateTargets(Data);

        Assert.Equal(plain, first);
        Assert.Equal(plain, second);
        Assert.NotEmpty(cache);
    }
}
