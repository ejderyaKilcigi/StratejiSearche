using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class BotSweepTests
{
    private static readonly DateTime T0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static List<Candle> Market()
    {
        var rnd = new Random(7);
        var list = new List<Candle>();
        double x = 100, prev = 100;
        for (int i = 0; i < 900; i++)
        {
            x += 0.2 * (100 + (i > 500 ? (i - 500) * 0.15 : 0) - x) + (rnd.NextDouble() - 0.5) * 3;
            list.Add(new Candle(T0.AddHours(i), (decimal)prev, (decimal)(Math.Max(prev, x) + 0.4), (decimal)(Math.Min(prev, x) - 0.4), (decimal)x, 1));
            prev = x;
        }
        return list;
    }

    [Fact]
    public void Values_and_combination_count()
    {
        Assert.Equal(new[] { 10.0, 15, 20 }, BotSweep.Values(new BotRange("Grids", 10, 20, 5)));
        Assert.Equal(new[] { 0.5, 1.0, 1.5 }, BotSweep.Values(new BotRange("x", 0.5, 1.5, 0.5)));
        Assert.Single(BotSweep.Values(new BotRange("x", 3, 3, 0)));
        Assert.Equal(6, BotSweep.CountCombinations(new[] { new BotRange("a", 1, 3, 1), new BotRange("b", 1, 2, 1) }));
    }

    [Fact]
    public void Every_parameter_can_be_read_and_written_for_every_bot()
    {
        var bases = new Dictionary<BotKind, object>
        {
            [BotKind.Grid] = new GridBotSettings { Lower = 90, Upper = 110 },
            [BotKind.Dca] = new DcaBotSettings(),
            [BotKind.Breakout] = new BreakoutSettings(),
            [BotKind.Regime] = new RegimeSettings()
        };
        foreach (var (kind, b) in bases)
            foreach (var p in BotSweep.Params(kind))
            {
                double v = p.Integer ? Math.Max(1, Math.Round(p.Min + 1)) : p.Min + 0.5;
                var s = BotSweep.With(kind, b, new[] { p.Key }, new[] { v });
                Assert.Equal(v, BotSweep.Get(kind, s, p.Key), 9);
                Assert.NotSame(b, s);
            }
        // temel ayar değişmez
        Assert.Equal(20, ((BreakoutSettings)bases[BotKind.Breakout]).EntryPeriod);
    }

    [Fact]
    public void Sweep_matches_individual_runs_and_splits_train_test()
    {
        var c = Market();
        var baseS = new BreakoutSettings { FeeRate = 0.001 };
        var ranges = new[] { new BotRange("EntryPeriod", 10, 30, 10), new BotRange("AtrMultiplier", 2, 3, 1) };
        var rows = BotSweep.Run(BotKind.Breakout, baseS, c, ranges, 0.7, null, null, CancellationToken.None);
        Assert.Equal(6, rows.Count);
        Assert.All(rows, r => { Assert.Null(r.Error); Assert.NotNull(r.Test); });

        int split = (int)(c.Count * 0.7);
        var row = rows.Single(r => r.Values[0] == 20 && r.Values[1] == 3);
        var direct = BreakoutBot.Run(c.Take(split).ToList(), new BreakoutSettings { EntryPeriod = 20, AtrMultiplier = 3, FeeRate = 0.001 });
        Assert.Equal(direct.ReturnPct, row.Train!.ReturnPct, 9);
        Assert.Equal(direct.Trades.Count, row.Train.Count);
        var directTest = BreakoutBot.Run(c.Skip(split).ToList(), new BreakoutSettings { EntryPeriod = 20, AtrMultiplier = 3, FeeRate = 0.001 });
        Assert.Equal(directTest.ReturnPct, row.Test!.ReturnPct, 9);
    }

    [Fact]
    public void Invalid_combinations_are_marked_not_thrown()
    {
        var c = Market();
        var ranges = new[] { new BotRange("TrendOn", 20, 30, 10), new BotRange("TrendOff", 20, 25, 5) };
        var rows = BotSweep.Run(BotKind.Regime, new RegimeSettings { GridLookback = 50 }, c, ranges, 1.0, null, null, CancellationToken.None);
        Assert.Equal(4, rows.Count);
        Assert.Equal(2, rows.Count(r => r.Error != null));   // 20/20, 20/25: yatay eşiği ≥ trend eşiği
        Assert.All(rows.Where(r => r.Error == null), r => Assert.Null(r.Test));   // %100 eğitim: test yok
    }

    [Fact]
    public void Grid_and_dca_sweeps_run()
    {
        var c = Market();
        var g = BotSweep.Run(BotKind.Grid, new GridBotSettings { Lower = 90, Upper = 140, Investment = 1000 }, c,
            new[] { new BotRange("Grids", 5, 25, 10), new BotRange("Geometric", 0, 1, 1) }, 0.7, null, null, CancellationToken.None);
        Assert.Equal(6, g.Count);
        Assert.All(g, r => Assert.True(r.Train!.Count > 0));

        var d = BotSweep.Run(BotKind.Dca, new DcaBotSettings(), c,
            new[] { new BotRange("TakeProfitPct", 1, 3, 1) }, 0.7, null, null, CancellationToken.None);
        Assert.Equal(3, d.Count);
        // hedef büyüdükçe işlem sayısı azalır
        Assert.True(d.Single(r => r.Values[0] == 1).Train!.Count >= d.Single(r => r.Values[0] == 3).Train!.Count);
    }

    [Fact]
    public void Too_many_combinations_is_refused()
    {
        var ranges = new[] { new BotRange("EntryPeriod", 2, 1000, 1), new BotRange("AtrPeriod", 1, 500, 1) };
        Assert.Throws<ArgumentException>(() => BotSweep.Run(BotKind.Breakout, new BreakoutSettings(), Market(), ranges, 0.7, null, null, CancellationToken.None));
    }
}
