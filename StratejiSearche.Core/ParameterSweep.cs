using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace StratejiSearche.Core;

/// <param name="Group">StrategyDefinition.RootGroups() sırasındaki kök grup.</param>
/// <param name="Cond">O kök grubun AllConditions() sırasındaki koşul (iç içe gruplar dahil).</param>
public record SlotTarget(int Group, int Cond, int Side, int Param);

/// <summary>Taranabilir bir parametre. Aynı değere sahip parametreler tek slotta birleştirilir (ör. long ve short girişteki EMA 20).</summary>
public class SweepSlot
{
    public string BaseLabel { get; set; } = "";
    public string Short { get; set; } = "";
    public List<SlotTarget> Targets { get; } = new();
    public double Current { get; set; }
    public double Min { get; set; }
    public double Max { get; set; }
    public bool Integer { get; set; }
    /// <summary>Seçim parametresi ise seçeneklerin adları (değer = sıra no), ör. MA tipi.</summary>
    public string[]? Choices { get; set; }
    public bool IsStopLoss { get; set; }
    /// <summary>Stratejinin iz süren stop mesafesi (% ya da ATR çarpanı).</summary>
    public bool IsTrailing { get; set; }

    public string Label => Targets.Count > 1
        ? $"{BaseLabel}   [aynı değer {Targets.Count} yerde birlikte değişir]"
        : BaseLabel;
}

public class SweepRange
{
    public SweepSlot Slot { get; set; } = null!;
    public double From { get; set; }
    public double To { get; set; }
    public double Step { get; set; }
}

public class SweepResult
{
    public int Id { get; set; }
    public string ParamsText { get; set; } = "";

    public int TrainTrades { get; set; }
    public double TrainReturn { get; set; }
    public double TrainDD { get; set; }
    public double TrainSharpe { get; set; }
    public double TrainPF { get; set; }

    public int TestTrades { get; set; }
    public double TestReturn { get; set; }
    public double TestDD { get; set; }
    public double TestSharpe { get; set; }
    public double TestPF { get; set; }

    public double[] Values { get; set; } = Array.Empty<double>();
}

public static class ParameterSweep
{
    public const int MaxCombinations = 10_000;

    /// <summary>RootGroups() sırasındaki g. kök grup (0-3 ana kurallar, sonrası dallar).</summary>
    public static RuleGroup GroupOf(StrategyDefinition d, int g) => d.RootGroups().ElementAt(g).Group;

    /// <summary>Hedefin gösterdiği koşul (iç içe gruplar ve dallar dahil).</summary>
    public static Condition ConditionOf(StrategyDefinition d, SlotTarget t) =>
        GroupOf(d, t.Group).AllConditions().ElementAt(t.Cond);

    public static StrategyDefinition Clone(StrategyDefinition def) =>
        JsonSerializer.Deserialize<StrategyDefinition>(JsonSerializer.Serialize(def))!;

    public static List<SweepSlot> GetSlots(StrategyDefinition def)
    {
        var slots = new List<SweepSlot>();
        var byKey = new Dictionary<string, SweepSlot>();

        var roots = def.RootGroups().ToList();
        for (int g = 0; g < roots.Count; g++)
        {
            var (groupName, groupAbbr, group) = roots[g];
            if (group == null) continue;
            var conds = group.AllConditions().ToList();
            for (int ci = 0; ci < conds.Count; ci++)
            {
                var cond = conds[ci];
                for (int side = 0; side < 2; side++)
                {
                    var o = side == 0 ? cond.Left : cond.Right;
                    var info = IndicatorCatalog.For(o);

                    for (int p = 0; p < info.Params.Length; p++)
                    {
                        var pi = info.Params[p];
                        string key = string.Create(CultureInfo.InvariantCulture,
                            $"{o.Kind}|{o.Script}|{p}|{o.P1}|{o.P2}|{o.P3}|{o.P4}");
                        var target = new SlotTarget(g, ci, side, p);

                        if (byKey.TryGetValue(key, out var existing))
                        {
                            existing.Targets.Add(target);
                            continue;
                        }

                        string sideName = side == 0 ? "Sol" : "Sağ";
                        var slot = new SweepSlot
                        {
                            BaseLabel = $"{groupName} #{ci + 1} {sideName}: {o.Describe()} → {pi.Name}"
                                        + (pi.Choices != null ? " (" + string.Join(", ", pi.Choices.Select((ch, k) => $"{k}={ch}")) + ")" : ""),
                            Short = $"{groupAbbr}#{ci + 1} {sideName} {info.Name}.{pi.Name}",
                            Current = o.GetParam(p),
                            Min = pi.Min,
                            Max = pi.Max,
                            Integer = pi.Integer,
                            Choices = pi.Choices
                        };
                        slot.Targets.Add(target);
                        byKey[key] = slot;
                        slots.Add(slot);
                    }
                }
            }
        }
        if (def.Trailing?.Active == true)
        {
            bool pct = def.Trailing.Mode == TrailingMode.Percent;
            slots.Add(new SweepSlot
            {
                BaseLabel = pct ? "İz süren stop: mesafe %" : $"İz süren stop: ATR({def.Trailing.AtrPeriod}) çarpanı",
                Short = pct ? "İz.stop %" : "İz.stop ATR×",
                Current = def.Trailing.Value,
                Min = 0.1,
                Max = pct ? 50 : 20,
                Integer = false,
                IsTrailing = true
            });
        }
        return slots;
    }

    public static List<double> Values(SweepRange r)
    {
        var list = new List<double>();
        int n = (int)Math.Floor((r.To - r.From) / r.Step + 1e-9);
        if (n > 2000) n = 2000;
        for (int i = 0; i <= n; i++)
        {
            double v = r.From + i * r.Step;
            v = r.Slot.Integer ? Math.Round(v) : Math.Round(v, 6);
            if (list.Count == 0 || list[^1] != v) list.Add(v);
        }
        return list;
    }

    public static long CountCombinations(IEnumerable<SweepRange> ranges)
    {
        long total = 1;
        foreach (var r in ranges)
        {
            total *= Values(r).Count;
            if (total > 1_000_000_000) return total;
        }
        return total;
    }

    public static int SplitIndex(int count, double trainRatio) => (int)(count * trainRatio);

    public static void Apply(StrategyDefinition d, BacktestSettings s, IList<SweepRange> ranges, double[] values)
    {
        for (int i = 0; i < ranges.Count; i++)
        {
            var slot = ranges[i].Slot;
            double v = values[i];
            if (slot.IsStopLoss)
            {
                s.StopLossPct = (decimal)(v / 100.0);
                continue;
            }
            if (slot.IsTrailing)
            {
                d.Trailing.Value = v;
                continue;
            }
            foreach (var t in slot.Targets)
            {
                var cond = ConditionOf(d, t);
                var operand = t.Side == 0 ? cond.Left : cond.Right;
                operand.SetParam(t.Param, v);
            }
        }
        // stratejinin iz süren stopu backtest ayarlarına taşınır
        s.Trailing = d.Trailing?.Active == true ? d.Trailing.Clone() : null;
    }

    /// <summary>Seçilen değerlerle yeni bir strateji kopyası üretir.</summary>
    public static StrategyDefinition BuildStrategy(StrategyDefinition def, IList<SweepRange> ranges,
        double[] values, out double? stopLossPct)
    {
        var d = Clone(def);
        var dummy = new BacktestSettings();
        Apply(d, dummy, ranges, values);
        stopLossPct = ranges.Any(r => r.Slot.IsStopLoss) ? (double?)((double)dummy.StopLossPct * 100) : null;
        return d;
    }

    /// <summary>
    /// Tüm kombinasyonları dener. Sinyaller tüm veri üzerinde hesaplanır (ısınma kaybı olmasın diye),
    /// sonra eğitim ve test dilimleri ayrı ayrı backtest edilir.
    /// </summary>
    public static List<SweepResult> Run(StrategyDefinition def, IReadOnlyList<Candle> candles,
        List<SweepRange> ranges, BacktestSettings baseSettings, double trainRatio,
        IProgress<int>? progress, CancellationToken ct)
    {
        long total = CountCombinations(ranges);
        if (total > MaxCombinations)
            throw new InvalidOperationException($"En fazla {MaxCombinations} kombinasyon denenebilir.");

        int split = SplitIndex(candles.Count, trainRatio);
        var train = candles.Take(split).ToList();
        var test = candles.Skip(split).ToList();
        var valueLists = ranges.Select(Values).ToList();
        string json = JsonSerializer.Serialize(def);
        // Tüm kombinasyonlar aynı mumları kullandığı için göstergeler bir kez hesaplanıp paylaşılır
        var indicatorCache = new ConcurrentDictionary<string, double[]>();

        int count = (int)total;
        var results = new SweepResult[count];
        int done = 0;
        int reportEvery = Math.Max(1, count / 200);

        Parallel.For(0, count, new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1)
        }, k =>
        {
            var values = new double[ranges.Count];
            long rem = k;
            for (int i = 0; i < ranges.Count; i++)
            {
                var vl = valueLists[i];
                values[i] = vl[(int)(rem % vl.Count)];
                rem /= vl.Count;
            }

            var d = JsonSerializer.Deserialize<StrategyDefinition>(json)!;
            var s = baseSettings.Clone();
            Apply(d, s, ranges, values);

            var targets = new RuleBasedStrategy(d, indicatorCache).GenerateTargets(candles);
            var engine = new BacktestEngine();
            var rTrain = engine.Run(train, targets[..split], s);
            var rTest = engine.Run(test, targets[split..], s);

            var parts = new List<string>();
            for (int i = 0; i < ranges.Count; i++)
                parts.Add($"{ranges[i].Slot.Short}={values[i].ToString("0.####", CultureInfo.CurrentCulture)}");

            results[k] = new SweepResult
            {
                Id = k + 1,
                ParamsText = string.Join(" | ", parts),
                Values = values,
                TrainTrades = rTrain.Trades.Count,
                TrainReturn = Math.Round((double)rTrain.TotalReturnPct, 2),
                TrainDD = Math.Round((double)rTrain.MaxDrawdownPct, 2),
                TrainSharpe = Math.Round(rTrain.Sharpe, 2),
                TrainPF = Math.Round((double)rTrain.ProfitFactor, 2),
                TestTrades = rTest.Trades.Count,
                TestReturn = Math.Round((double)rTest.TotalReturnPct, 2),
                TestDD = Math.Round((double)rTest.MaxDrawdownPct, 2),
                TestSharpe = Math.Round(rTest.Sharpe, 2),
                TestPF = Math.Round((double)rTest.ProfitFactor, 2)
            };

            int c = Interlocked.Increment(ref done);
            if (c % reportEvery == 0 || c == count) progress?.Report(c);
        });

        return results.ToList();
    }
}
