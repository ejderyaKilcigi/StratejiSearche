using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class RobustnessTests
{
    private static double[] Noise(int n, int seed, double drift = 0)
    {
        var rng = new Random(seed);
        return Enumerable.Range(0, n).Select(_ => drift + 0.01 * Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble())).ToArray();
    }

    /// <summary>15 dakikalık rastgele yürüyüş: gerçek bir kazanç fırsatı içermez.</summary>
    private static List<Candle> Walk(int days, int seed)
    {
        var rng = new Random(seed);
        var list = new List<Candle>();
        double p = 1000;
        for (int i = 0; i < days * 96; i++)
        {
            double c = p * (1 + (rng.NextDouble() - 0.5) * 0.008);
            list.Add(new Candle(TestData.Start.AddMinutes(15 * i), (decimal)p, (decimal)(Math.Max(p, c) * 1.001), (decimal)(Math.Min(p, c) * 0.999), (decimal)c, 1000));
            p = c;
        }
        return list;
    }

    private static BacktestSettings Costs() => new() { FeeRate = 0.0005m, SlippageRate = 0.0002m, StopLossPct = 0 };

    [Fact]
    public void Normal_distribution_helpers_match_known_values()
    {
        Assert.Equal(0.975, OverfitStats.NormalCdf(1.959964), 5);
        Assert.Equal(0.5, OverfitStats.NormalCdf(0), 6);
        Assert.Equal(1.644854, OverfitStats.NormalInv(0.95), 4);
        Assert.Equal(-1.281552, OverfitStats.NormalInv(0.10), 4);
    }

    [Fact]
    public void Pbo_is_near_half_for_noise_and_zero_for_a_truly_better_variant()
    {
        // tek bir gürültü örneği oynaktır: birkaç örneğin ortalaması %50 civarında olmalı
        double avg = Enumerable.Range(0, 12).Average(s =>
            OverfitStats.ProbabilityOfOverfitting(Enumerable.Range(0, 20).Select(k => Noise(1200, 1000 * s + k)).ToList()));
        Assert.InRange(avg, 0.35, 0.65);

        var real = Enumerable.Range(0, 20).Select(k => Noise(1200, k, k == 7 ? 0.004 : 0)).ToList();
        Assert.True(OverfitStats.ProbabilityOfOverfitting(real) < 0.01);
        Assert.True(double.IsNaN(OverfitStats.ProbabilityOfOverfitting(real.Take(1).ToList())));
    }

    [Fact]
    public void More_trials_raise_the_bar()
    {
        Assert.Equal(0, OverfitStats.ExpectedMaxSharpe(1, 0.05));
        Assert.True(OverfitStats.ExpectedMaxSharpe(1000, 0.05) > OverfitStats.ExpectedMaxSharpe(10, 0.05));
        var r = Noise(1000, 3, 0.001);
        Assert.True(OverfitStats.ProbabilisticSharpe(r, 0) > OverfitStats.ProbabilisticSharpe(r, 0.1));
    }

    [Fact]
    public void Neighbours_differ_in_exactly_one_parameter_by_one_step()
    {
        var f = new VariantFamily { Dims = new[] { 3, 4 } };
        for (int k = 0; k < f.Count; k++)
            foreach (int n in f.Neighbours(k))
            {
                var a = f.Coordinates(k); var b = f.Coordinates(n);
                Assert.Equal(1, Math.Abs(a[0] - b[0]) + Math.Abs(a[1] - b[1]));
            }
        Assert.Equal(4, f.Neighbours(4).Count());   // ortadaki
        Assert.Equal(2, f.Neighbours(0).Count());   // köşe
    }

    [Fact]
    public void Every_template_builds_and_trades_without_look_ahead()
    {
        var c = Walk(60, 5);
        int cut = c.Count - 777;
        foreach (var t in ShortTermStrategies.All)
        {
            var fam = VariantFamily.FromTemplate(t);
            for (int k = 0; k < fam.Count; k += 4)
            {
                var def = fam.Build(k, Costs());
                var full = new RuleBasedStrategy(def).GenerateTargets(c);
                Assert.Equal(new RuleBasedStrategy(def).GenerateTargets(c.Take(cut).ToList()), full.Take(cut));   // gelecek geçmişi değiştirmez
            }
        }
    }

    [Fact]
    public void Random_walk_never_passes_as_robust()
    {
        var fams = ShortTermStrategies.All.Select(VariantFamily.FromTemplate).ToList();
        for (int seed = 1; seed <= 3; seed++)
        {
            var reports = RobustnessLab.Run(fams, "15m", new[] { new RobustnessData("A", Walk(240, seed)) },
                new[] { new RobustnessData("B", Walk(120, seed + 50)) }, Costs(), new RobustnessOptions(), null, default);
            Assert.Equal(fams.Count, reports.Count);
            Assert.DoesNotContain(reports, r => r.Verdict == RobustnessVerdict.Robust);
        }
    }

    [Fact]
    public void Locked_period_does_not_influence_selection()
    {
        var fam = new List<VariantFamily> { VariantFamily.FromTemplate(ShortTermStrategies.All[0]) };
        var a = Walk(200, 9);
        var opt = new RobustnessOptions { HoldoutFrom = a[0].OpenTime.AddDays(160) };
        // kilitli dönem bambaşka bir seriyle değiştirilir
        int cut = a.FindIndex(c => c.OpenTime >= opt.HoldoutFrom);
        decimal f = a[cut - 1].Close / 1000m;
        var b = a.Take(cut).Concat(Walk(200, 77).Skip(cut).Select(c => c with { Open = c.Open * f, High = c.High * f, Low = c.Low * f, Close = c.Close * f })).ToList();
        RobustnessReport R(List<Candle> c) => RobustnessLab.Run(fam, "15m", new[] { new RobustnessData("A", c) }, Array.Empty<RobustnessData>(), Costs(), opt, null, default)[0];
        var ra = R(a); var rb = R(b);
        Assert.Equal(ra.ParamsText, rb.ParamsText);
        Assert.Equal(ra.Dev.Sharpe, rb.Dev.Sharpe, 9);
        Assert.Equal(ra.Pbo, rb.Pbo, 9);
        Assert.NotEqual(ra.Holdout.ReturnPct, rb.Holdout.ReturnPct);
    }

    [Fact]
    public void Daily_returns_reproduce_the_engine_result()
    {
        var c = Walk(200, 21);
        var fam = VariantFamily.FromTemplate(ShortTermStrategies.All[1]);
        var r = RobustnessLab.Run(new[] { fam }, "15m", new[] { new RobustnessData("A", c) }, Array.Empty<RobustnessData>(), Costs(), new RobustnessOptions(), null, default)[0];
        var engine = new BacktestEngine().Run(c, new RuleBasedStrategy(r.Strategy).GenerateTargets(c), r.Settings);
        Assert.Equal((double)engine.TotalReturnPct, (r.DailyReturns.Aggregate(1.0, (a, x) => a * (1 + x)) - 1) * 100, 6);
        Assert.Equal(engine.Trades.Count, r.Dev.Trades + r.Holdout.Trades);
    }

    [Fact]
    public void User_strategy_is_audited_as_is_and_trials_are_read_from_name()
    {
        var def = SampleStrategies.EmaCross(20, 50);
        var fam = VariantFamily.AroundStrategy(def);
        Assert.Equal(9, fam.Count);
        var centre = fam.Build(fam.FixedIndex!.Value, Costs());
        Assert.Equal(AuditStore.KeyFor(def, "15m"), AuditStore.KeyFor(centre, "15m"));
        Assert.Equal(1220, RobustnessLab.TrialsFromName("PmaxX - tarama #1220 (2712 2244)"));
        Assert.Equal(0, RobustnessLab.TrialsFromName("PmaxX"));
    }

    [Fact]
    public void Audit_follows_rules_not_name()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "audits.json");
        try
        {
            var def = SampleStrategies.EmaCross(20, 50);
            var report = new RobustnessReport { Strategy = def, Interval = "30m", Verdict = RobustnessVerdict.Rejected };
            AuditStore.Save(new[] { report }, path);
            var renamed = ParameterSweep.Clone(def);
            renamed.Name = "başka ad";
            Assert.Equal(RobustnessVerdict.Rejected, AuditStore.Find(renamed, "30m", path)!.Verdict);
            Assert.Null(AuditStore.Find(renamed, "15m", path));
            Assert.Null(AuditStore.Find(SampleStrategies.EmaCross(21, 50), "30m", path));
            Assert.Contains("YAPILMADI", AuditStore.Describe(null));
        }
        finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}
