namespace StratejiSearche.Core;

public static class RuleEvaluator
{
    /// <summary>Kural grubunu her mum için true/false olarak değerlendirir. Sadece kapanmış mum bilgisini kullanır.</summary>
    public static bool[] Evaluate(RuleGroup group, IReadOnlyList<Candle> c, IDictionary<string, double[]> cache)
    {
        int n = c.Count;
        var result = new bool[n];
        if (group.Conditions.Count == 0) return result;

        var perCondition = group.Conditions.Select(cd => EvaluateCondition(cd, c, cache)).ToList();
        // İlk koşulla başla, diğerlerini VE/VEYA ile birleştir (mum başına LINQ yok)
        Array.Copy(perCondition[0], result, n);
        for (int k = 1; k < perCondition.Count; k++)
        {
            var x = perCondition[k];
            if (group.MatchAll) for (int i = 0; i < n; i++) result[i] &= x[i];
            else for (int i = 0; i < n; i++) result[i] |= x[i];
        }
        return result;
    }

    private static bool[] EvaluateCondition(Condition cd, IReadOnlyList<Candle> c, IDictionary<string, double[]> cache)
    {
        int n = c.Count;
        var a = Get(cd.Left, c, cache);
        var b = Get(cd.Right, c, cache);
        var raw = new bool[n];

        for (int i = 0; i < n; i++)
        {
            if (double.IsNaN(a[i]) || double.IsNaN(b[i])) continue;

            switch (cd.Op)
            {
                case Comparator.Above: raw[i] = a[i] > b[i]; break;
                case Comparator.Below: raw[i] = a[i] < b[i]; break;
                case Comparator.EqualTo:
                    {
                        double scale = Math.Max(Math.Max(Math.Abs(a[i]), Math.Abs(b[i])), 1e-12);
                        raw[i] = Math.Abs(a[i] - b[i]) <= cd.TolerancePct / 100.0 * scale;
                        break;
                    }
                case Comparator.CrossesAbove:
                    if (i > 0 && !double.IsNaN(a[i - 1]) && !double.IsNaN(b[i - 1]))
                        raw[i] = a[i - 1] <= b[i - 1] && a[i] > b[i];
                    break;
                case Comparator.CrossesBelow:
                    if (i > 0 && !double.IsNaN(a[i - 1]) && !double.IsNaN(b[i - 1]))
                        raw[i] = a[i - 1] >= b[i - 1] && a[i] < b[i];
                    break;
            }
        }

        int within = Math.Max(1, cd.WithinBars);
        if (within == 1) return raw;

        var result = new bool[n];
        int lastTrue = -1_000_000;
        for (int i = 0; i < n; i++)
        {
            if (raw[i]) lastTrue = i;
            result[i] = i - lastTrue < within;
        }
        return result;
    }

    private static double[] Get(Operand o, IReadOnlyList<Candle> c, IDictionary<string, double[]> cache)
    {
        string key = o.Key();
        if (!cache.TryGetValue(key, out var arr))
        {
            arr = IndicatorLibrary.Compute(o, c);
            cache[key] = arr;
        }
        return arr;
    }
}

public class RuleBasedStrategy : IStrategy
{
    private readonly StrategyDefinition _def;
    private readonly IDictionary<string, double[]>? _sharedCache;

    /// <param name="sharedCache">
    /// İsteğe bağlı gösterge önbelleği. Aynı mum verisi üzerinde birçok strateji çalıştırılırken
    /// (ör. parametre taraması) paylaşılırsa her gösterge yalnızca bir kez hesaplanır.
    /// Paralel kullanımda ConcurrentDictionary verilmelidir. Önbellekteki diziler değiştirilmemelidir.
    /// </param>
    public RuleBasedStrategy(StrategyDefinition def, IDictionary<string, double[]>? sharedCache = null)
    {
        _def = def;
        _sharedCache = sharedCache;
    }

    public string Name => _def.Name;

    public int[] GenerateTargets(IReadOnlyList<Candle> candles)
    {
        var cache = _sharedCache ?? new Dictionary<string, double[]>();
        var longEntry = RuleEvaluator.Evaluate(_def.LongEntry, candles, cache);
        var longExit = RuleEvaluator.Evaluate(_def.LongExit, candles, cache);
        var shortEntry = RuleEvaluator.Evaluate(_def.ShortEntry, candles, cache);
        var shortExit = RuleEvaluator.Evaluate(_def.ShortExit, candles, cache);

        var targets = new int[candles.Count];
        int pos = 0;

        for (int i = 0; i < candles.Count; i++)
        {
            // 1) çıkış kuralları
            if (pos == 1 && longExit[i]) pos = 0;
            else if (pos == -1 && shortExit[i]) pos = 0;

            // 2) giriş kuralları (pozisyondayken ters sinyal pozisyonu çevirir)
            if (pos == 0)
            {
                if (longEntry[i]) pos = 1;
                else if (shortEntry[i]) pos = -1;
            }
            else if (pos == 1 && shortEntry[i]) pos = -1;
            else if (pos == -1 && longEntry[i]) pos = 1;

            targets[i] = pos;
        }
        return targets;
    }
}