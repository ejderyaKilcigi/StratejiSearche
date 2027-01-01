using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class PresetStrategyTests
{
    private static TimeSpan Span(string interval) => interval == "30m" ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(1);

    /// <summary>Uzun trend dalgaları olan rastgele seri: her strateji iki yönde de sinyal üretebilir.</summary>
    private static List<Candle> Waves(int count, TimeSpan span, int seed = 11)
    {
        var rng = new Random(seed);
        var list = new List<Candle>();
        double p = 1000;
        for (int i = 0; i < count; i++)
        {
            double c = p * (1 + 0.0015 * Math.Sin(2 * Math.PI * i / 1200) + (rng.NextDouble() - 0.5) * 0.008);
            list.Add(new Candle(TestData.Start + span * i, (decimal)p, (decimal)(Math.Max(p, c) * 1.001), (decimal)(Math.Min(p, c) * 0.999), (decimal)c, 1000));
            p = c;
        }
        return list;
    }

    private static void InTempFolder(Action<string> test)
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try { test(dir); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    public static IEnumerable<object[]> Presets() => PresetStrategies.All.Select(p => new object[] { p.TemplateId, p.Interval });
    private static PresetStrategy Get(string id, string interval) => PresetStrategies.All.Single(p => p.TemplateId == id && p.Interval == interval);

    [Fact]
    public void Six_strategies_exist_for_both_intervals_with_parameters_from_the_grid()
    {
        Assert.Equal(12, PresetStrategies.All.Count);
        Assert.Equal(12, PresetStrategies.All.Select(p => p.Name).Distinct().Count());
        foreach (var g in PresetStrategies.All.GroupBy(p => p.Interval)) Assert.Equal(6, g.Count());
        foreach (var p in PresetStrategies.All)
        {
            var t = ShortTermStrategies.All.Single(x => x.Id == p.TemplateId);
            Assert.Contains(p.Param1, t.Grid[0]);
            Assert.Contains(p.Param2, t.Grid[1]);
        }
    }

    [Theory, MemberData(nameof(Presets))]
    public void Produces_long_and_short_signals_and_trades(string id, string interval)
    {
        var def = Get(id, interval).Build();
        var c = Waves(6000, Span(interval));
        var targets = new RuleBasedStrategy(def).GenerateTargets(c);
        Assert.Contains(1, targets);
        Assert.Contains(-1, targets);
        var r = new BacktestEngine().Run(c, targets, new BacktestSettings().ForStrategy(def));
        Assert.Contains(r.Trades, t => t.Direction == 1);
        Assert.Contains(r.Trades, t => t.Direction == -1);
    }

    [Theory, MemberData(nameof(Presets))]
    public void Future_candles_never_change_past_signals(string id, string interval)
    {
        var def = Get(id, interval).Build();
        var c = Waves(3000, Span(interval));
        var full = new RuleBasedStrategy(def).GenerateTargets(c);
        foreach (int cut in new[] { 1501, 2222, 2999 })   // 4s mumunun ortasında biten kesimler dahil
            Assert.Equal(new RuleBasedStrategy(def).GenerateTargets(c.Take(cut).ToList()), full.Take(cut));
    }

    [Theory, MemberData(nameof(Presets))]
    public void Paper_trading_makes_the_same_trades_as_backtest(string id, string interval)
    {
        var def = Get(id, interval).Build();
        var span = Span(interval);
        var c = Waves(1700, span);
        const int warmup = 700;
        var s = new BacktestSettings();
        var session = new PaperTradingSession(def, "TEST", interval, span, s, c.Take(warmup));
        for (int k = warmup; k < c.Count; k++)
        {
            var batch = new List<Candle> { c[k] };
            if (k + 1 < c.Count) batch.Add(c[k + 1] with { High = c[k + 1].Open, Low = c[k + 1].Open, Close = c[k + 1].Open, Volume = 0 });
            session.OnCandles(batch, c[k].OpenTime + span + TimeSpan.FromSeconds(5));
        }

        // Backtest karşılığı: aynı kararlar, ısınma mumlarında işlem yok. ATR bütün geçmişle hesaplanır.
        var targets = new RuleBasedStrategy(def).GenerateTargets(c);
        for (int i = 0; i < warmup; i++) targets[i] = 0;
        var expected = new BacktestEngine().Run(c, targets, s.ForStrategy(def)).Trades.Where(t => t.ExitReason != "Test sonu").ToList();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, session.Trades);
    }

    [Fact]
    public void Repeated_startup_adds_each_preset_once() => InTempFolder(dir =>
    {
        for (int i = 0; i < 3; i++) StrategyStore.EnsurePresets(dir);
        var all = StrategyStore.LoadAll(dir);
        Assert.Equal(PresetStrategies.All.Select(p => p.Name).Order(), all.Select(d => d.Name).Order());
    });

    [Fact]
    public void User_strategies_and_edits_are_kept_and_deleted_presets_stay_deleted() => InTempFolder(dir =>
    {
        // kullanıcının aynı adlı kendi stratejisi
        string name = PresetStrategies.All[0].Name;
        var mine = SampleStrategies.EmaCross(5, 13);
        mine.Name = name;
        StrategyStore.Save(mine, dir);
        string file = Directory.GetFiles(dir, "*.json").Single(), before = File.ReadAllText(file);
        StrategyStore.EnsurePresets(dir);
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal(12, StrategyStore.LoadAll(dir).Count);

        foreach (var f in Directory.GetFiles(dir, "*.json").Where(f => f != file)) File.Delete(f);
        StrategyStore.EnsurePresets(dir);
        Assert.Equal(name, Assert.Single(StrategyStore.LoadAll(dir)).Name);
    });

    [Fact]
    public void Saved_preset_shows_its_audit_only_on_its_own_interval() => InTempFolder(dir =>
    {
        string audits = Path.Combine(dir, "audits.json");
        StrategyStore.EnsurePresets(dir);
        var saved = StrategyStore.LoadAll(dir);
        foreach (var p in PresetStrategies.All)
        {
            var def = saved.Single(d => d.Name == p.Name);   // dosyadan okunan hali
            var a = AuditStore.Find(def, p.Interval, audits)!;
            Assert.Equal((p.Verdict, p.Passed, p.Evaluated, true), (a.Verdict, a.Passed, a.Evaluated, a.BuiltIn));
            if (p.Verdict == RobustnessVerdict.Rejected) Assert.Contains("ELENDİ", AuditStore.Describe(a));
            Assert.Null(AuditStore.Find(def, "4h", audits));
        }

        // kural değişince hazır denetim geçersizdir
        var changed = PresetStrategies.All[0].Build();
        changed.Trailing!.Value += 1;
        Assert.Null(AuditStore.Find(changed, PresetStrategies.All[0].Interval, audits));

        // kullanıcının kendi denetimi önceliklidir
        var first = PresetStrategies.All[0];
        AuditStore.Save(new[] { new RobustnessReport { Strategy = first.Build(), Interval = first.Interval, Verdict = RobustnessVerdict.Rejected } }, audits);
        Assert.False(AuditStore.Find(first.Build(), first.Interval, audits)!.BuiltIn);
    });
}
