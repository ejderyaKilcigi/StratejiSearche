using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class StressAndSweepTests
{
    [Fact]
    public void Trade_returns_are_relative_to_equity_before_each_trade()
    {
        var t0 = TestData.Start;
        var trades = new List<Trade>
        {
            new(t0, t0, 1, 100, 110, 1_000m, "x"),     // 10 000 → 11 000: +%10
            new(t0, t0, 1, 100, 90, -1_100m, "x"),     // 11 000 → 9 900:  -%10
            new(t0, t0, 1, 100, 0, -9_900m, "Likidasyon"),
        };
        var r = StressTests.TradeReturns(trades, 10_000m);

        Assert.Equal(0.10, r[0], 10);
        Assert.Equal(-0.10, r[1], 10);
        Assert.Equal(-1.0, r[2], 10);
    }

    [Fact]
    public void Stress_test_runs_and_reports_all_groups()
    {
        var c = TestData.RandomWalk(3000);
        var rows = StressTests.Run(c, new RuleBasedStrategy(SampleStrategies.EmaCross(10, 30)),
            new BacktestSettings(), segments: 4, mcRuns: 500);

        Assert.Equal(4, rows.Count(r => r.Group == "Maliyet"));
        Assert.Equal(4, rows.Count(r => r.Group == "Dönem"));
        Assert.Contains(rows, r => r.Group == "Monte Carlo" && r.Name == "Medyan");
        // Maliyet arttıkça getiri artmamalı
        var costs = rows.Where(r => r.Group == "Maliyet").Select(r => r.ReturnPct).ToList();
        for (int i = 1; i < costs.Count; i++) Assert.True(costs[i] <= costs[i - 1] + 1e-9);
    }

    [Fact]
    public void Sweep_results_match_individual_backtests()
    {
        var c = TestData.RandomWalk(2000);
        var def = SampleStrategies.EmaCross(10, 30);
        var slots = ParameterSweep.GetSlots(def);
        var fast = slots.First(s => s.Current == 10);
        var ranges = new List<SweepRange> { new() { Slot = fast, From = 5, To = 15, Step = 5 } };
        var settings = new BacktestSettings();

        var results = ParameterSweep.Run(def, c, ranges, settings, 0.7, null, CancellationToken.None);

        Assert.Equal(3, results.Count);
        int split = ParameterSweep.SplitIndex(c.Count, 0.7);
        foreach (var res in results)
        {
            var d = ParameterSweep.BuildStrategy(def, ranges, res.Values, out _);
            var targets = new RuleBasedStrategy(d).GenerateTargets(c);
            var train = new BacktestEngine().Run(c.Take(split).ToList(), targets[..split], settings);
            Assert.Equal(Math.Round((double)train.TotalReturnPct, 2), res.TrainReturn);
            Assert.Equal(train.Trades.Count, res.TrainTrades);
        }
    }
}
