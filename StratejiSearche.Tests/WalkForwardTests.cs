using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class WalkForwardTests
{
    [Fact]
    public void Rolling_segments_cover_data_without_overlap_and_keep_is_length()
    {
        var segs = WalkForward.Segments(1000, new WalkForwardOptions { Windows = 4, InSampleRatio = 0.75 });
        Assert.Equal(4, segs.Count);
        Assert.Equal(1000, segs[^1].OosEnd);
        for (int i = 0; i < segs.Count; i++)
        {
            Assert.Equal(segs[i].IsEnd, segs[i].OosStart);                 // test, eğitimin hemen ardından
            Assert.Equal(segs[0].IsEnd - segs[0].IsStart, segs[i].IsEnd - segs[i].IsStart);   // kayan: sabit uzunluk
            if (i > 0) Assert.Equal(segs[i - 1].OosEnd, segs[i].OosStart); // testler uç uca
        }
        // eğitim ≈ 3 × test
        Assert.InRange((segs[0].IsEnd - segs[0].IsStart) / (double)(segs[0].OosEnd - segs[0].OosStart), 2.8, 3.3);
    }

    [Fact]
    public void Anchored_segments_always_start_at_zero()
    {
        var segs = WalkForward.Segments(1000, new WalkForwardOptions { Windows = 5, Anchored = true });
        Assert.All(segs, s => Assert.Equal(0, s.IsStart));
        Assert.True(segs[^1].IsEnd > segs[0].IsEnd);
    }

    [Fact]
    public void Too_short_data_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() => WalkForward.Segments(10, new WalkForwardOptions { Windows = 8 }));
    }

    [Fact]
    public void Efficiency_compares_growth_rates()
    {
        // eğitim 100 mumda %10, test 50 mumda %5: hız hemen hemen aynı (~%100)
        Assert.InRange(WalkForward.Efficiency(10, 100, 5, 50), 95, 105);
        Assert.True(double.IsNaN(WalkForward.Efficiency(-5, 100, 5, 50)));   // eğitim zararlıysa anlamsız
        Assert.True(WalkForward.Efficiency(10, 100, -5, 50) < 0);
    }

    [Fact]
    public void Run_picks_best_in_sample_and_stitches_out_of_sample_equity()
    {
        var c = TestData.RandomWalk(3000, seed: 11);
        var def = SampleStrategies.EmaCross(10, 30);
        var slots = ParameterSweep.GetSlots(def);
        var fast = slots.First(s => s.Current == 10);
        var ranges = new List<SweepRange> { new() { Slot = fast, From = 5, To = 20, Step = 5 } };
        var settings = new BacktestSettings();
        var opt = new WalkForwardOptions { Windows = 4, InSampleRatio = 0.7, Metric = WalkForwardMetric.Return, MinTrades = 0 };

        var r = WalkForward.Run(def, c, ranges, settings, opt, null, CancellationToken.None);

        Assert.Equal(4, r.Windows.Count);
        Assert.Equal(4, r.Combinations);
        var segs = WalkForward.Segments(c.Count, opt);
        Assert.Equal(c.Count - segs[0].OosStart, r.Equity.Count);   // her test mumu için bir nokta
        Assert.Equal(r.Equity.Count, r.EquityTimes.Count);
        Assert.Equal((double)((r.Equity[^1] / settings.InitialCapital - 1) * 100), r.OosReturn, 1);

        // seçilen kombinasyon gerçekten eğitimdeki en yüksek getiriyi veren olmalı
        var w0 = r.Windows[0];
        var s0 = segs[0];
        var isCandles = c.Skip(s0.IsStart).Take(s0.IsEnd - s0.IsStart).ToList();
        double bestIs = double.MinValue;
        foreach (var v in ParameterSweep.Values(ranges[0]))
        {
            var d = ParameterSweep.BuildStrategy(def, ranges, new[] { v }, out _);
            var t = new RuleBasedStrategy(d).GenerateTargets(c);
            bestIs = Math.Max(bestIs, (double)new BacktestEngine().Run(isCandles, t[s0.IsStart..s0.IsEnd], settings).TotalReturnPct);
        }
        Assert.Equal(Math.Round(bestIs, 2), w0.IsReturn, 2);

        var stab = Assert.Single(r.Stability);
        Assert.InRange(stab.Min, 5, 20);
        Assert.InRange(stab.RangeUsePct, 0, 100);
    }
}
