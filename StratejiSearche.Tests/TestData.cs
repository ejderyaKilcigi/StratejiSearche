using StratejiSearche.Core;

namespace StratejiSearche.Tests;

internal static class TestData
{
    public static readonly DateTime Start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Saatlik mumlar; her mum (açılış, yüksek, düşük, kapanış) olarak verilir.</summary>
    public static List<Candle> Hourly(params (decimal O, decimal H, decimal L, decimal C)[] bars) =>
        bars.Select((b, i) => new Candle(Start.AddHours(i), b.O, b.H, b.L, b.C, 1000m)).ToList();

    public static List<Candle> Flat(int count, decimal price = 100m) =>
        Hourly(Enumerable.Repeat((price, price, price, price), count).ToArray());

    /// <summary>Tekrarlanabilir rastgele yürüyüş.</summary>
    public static List<Candle> RandomWalk(int count, int seed = 42)
    {
        var rng = new Random(seed);
        var list = new List<Candle>();
        double price = 30000;
        for (int i = 0; i < count; i++)
        {
            double open = price;
            double close = open * (1 + (rng.NextDouble() - 0.5) * 0.02);
            double high = Math.Max(open, close) * (1 + rng.NextDouble() * 0.005);
            double low = Math.Min(open, close) * (1 - rng.NextDouble() * 0.005);
            list.Add(new Candle(Start.AddHours(i), (decimal)open, (decimal)high, (decimal)low, (decimal)close,
                (decimal)(rng.NextDouble() * 1000)));
            price = close;
        }
        return list;
    }

    /// <summary>Maliyetsiz, funding'siz, 1x temel ayar.</summary>
    public static BacktestSettings NoCost() => new()
    {
        FeeRate = 0, SlippageRate = 0, FundingRatePer8h = 0, Leverage = 1,
        StopLossPct = 0, TakeProfitPct = 0
    };

    public static int[] Fill(int count, int value) => Enumerable.Repeat(value, count).ToArray();
}
