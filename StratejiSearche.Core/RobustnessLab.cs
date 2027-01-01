using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace StratejiSearche.Core;

// ===================================================================== İstatistik

/// <summary>
/// Aşırı uyum istatistikleri: PBO (Bailey, Borwein, López de Prado, Zhu: "The Probability of Backtest Overfitting") ve
/// deneme sayısına göre düzeltilmiş Sharpe (Bailey, López de Prado: "The Deflated Sharpe Ratio").
/// Tüm Sharpe değerleri dönem başınadır (yıllık değildir); yıllığa çevirme gösterimde yapılır.
/// </summary>
public static class OverfitStats
{
    public static double Sharpe(ReadOnlySpan<double> r)
    {
        if (r.Length < 2) return 0;
        double m = 0, s = 0;
        foreach (var x in r) m += x;
        m /= r.Length;
        foreach (var x in r) s += (x - m) * (x - m);
        double sd = Math.Sqrt(s / (r.Length - 1));
        return sd < 1e-15 ? 0 : m / sd;
    }

    /// <summary>Çarpıklık ve basıklık (normal dağılımda 0 ve 3).</summary>
    public static (double Skew, double Kurt) Moments(ReadOnlySpan<double> r)
    {
        if (r.Length < 3) return (0, 3);
        double m = 0, m2 = 0, m3 = 0, m4 = 0;
        foreach (var x in r) m += x;
        m /= r.Length;
        foreach (var x in r) { double d = x - m, q = d * d; m2 += q; m3 += q * d; m4 += q * q; }
        m2 /= r.Length; m3 /= r.Length; m4 /= r.Length;
        return m2 < 1e-30 ? (0, 3) : (m3 / Math.Pow(m2, 1.5), m4 / (m2 * m2));
    }

    /// <summary>Gerçek Sharpe'ın verilen eşikten büyük olma olasılığı (0-1).</summary>
    public static double ProbabilisticSharpe(ReadOnlySpan<double> r, double threshold)
    {
        if (r.Length < 3) return 0;
        double sr = Sharpe(r);
        var (sk, ku) = Moments(r);
        double v = 1 - sk * sr + (ku - 1) / 4 * sr * sr;
        return v <= 0 ? 0 : NormalCdf((sr - threshold) * Math.Sqrt(r.Length - 1) / Math.Sqrt(v));
    }

    /// <summary>Hiçbir stratejide gerçek kazanç olmasa bile, bu kadar denemede tesadüfen beklenen en yüksek Sharpe.</summary>
    public static double ExpectedMaxSharpe(double trials, double sharpeStd)
    {
        if (trials <= 1) return 0;
        const double gamma = 0.5772156649015329;
        return sharpeStd * ((1 - gamma) * NormalInv(1 - 1 / trials) + gamma * NormalInv(1 - 1 / (trials * Math.E)));
    }

    /// <summary>
    /// PBO: veriyi bloklara böler, blokların yarısını eğitim yarısını test sayan tüm eşleşmelerde eğitimin birincisinin
    /// testte ortancanın altına düşme oranını ölçer. %50 = seçim yazı tura kadar iyi. series[k] = k. varyantın dönem getirileri.
    /// </summary>
    public static double ProbabilityOfOverfitting(IReadOnlyList<double[]> series, int blocks = 12)
    {
        int n = series.Count;
        if (n < 2) return double.NaN;
        int t = series.Min(x => x.Length);
        blocks = Math.Clamp(blocks / 2 * 2, 4, 16);
        if (t < blocks * 5) return double.NaN;

        var sum = new double[n, blocks];
        var sq = new double[n, blocks];
        var len = new int[blocks];
        for (int b = 0; b < blocks; b++)
        {
            int a = (int)((long)t * b / blocks), z = (int)((long)t * (b + 1) / blocks);
            len[b] = z - a;
            for (int k = 0; k < n; k++)
                for (int i = a; i < z; i++) { double x = series[k][i]; sum[k, b] += x; sq[k, b] += x * x; }
        }

        static double Sr(double s, double q, int c)
        {
            double m = s / c, v = q / c - m * m;
            return v <= 1e-30 ? 0 : m / Math.Sqrt(v);
        }

        int half = blocks / 2, total = 0;
        double bad = 0;
        var oos = new double[n];
        for (int mask = 0; mask < 1 << blocks; mask++)
        {
            if (System.Numerics.BitOperations.PopCount((uint)mask) != half) continue;
            int best = 0;
            double bestIs = double.MinValue;
            for (int k = 0; k < n; k++)
            {
                double s1 = 0, q1 = 0, s2 = 0, q2 = 0;
                int c1 = 0, c2 = 0;
                for (int b = 0; b < blocks; b++)
                    if ((mask >> b & 1) == 1) { s1 += sum[k, b]; q1 += sq[k, b]; c1 += len[b]; }
                    else { s2 += sum[k, b]; q2 += sq[k, b]; c2 += len[b]; }
                double isr = Sr(s1, q1, c1);
                oos[k] = Sr(s2, q2, c2);
                if (isr > bestIs) { bestIs = isr; best = k; }
            }
            double rank = 1;   // ortalama sıra: eşitler yarım sayılır
            for (int k = 0; k < n; k++)
                if (k != best) rank += oos[k] < oos[best] ? 1 : oos[k] == oos[best] ? 0.5 : 0;
            double w = rank / (n + 1);
            bad += w < 0.5 ? 1 : w == 0.5 ? 0.5 : 0;
            total++;
        }
        return bad / total;
    }

    public static double NormalCdf(double x)
    {
        // Abramowitz-Stegun 26.2.17 (hata < 1e-7)
        double z = Math.Abs(x), t = 1 / (1 + 0.2316419 * z);
        double p = Math.Exp(-z * z / 2) / Math.Sqrt(2 * Math.PI) *
                   t * (0.319381530 + t * (-0.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return x >= 0 ? 1 - p : p;
    }

    public static double NormalInv(double p)
    {
        if (p <= 0) return double.NegativeInfinity;
        if (p >= 1) return double.PositiveInfinity;
        double lo = -10, hi = 10;
        for (int i = 0; i < 80; i++)
        {
            double mid = (lo + hi) / 2;
            if (NormalCdf(mid) < p) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }
}

// ===================================================================== Girdi ve çıktı

/// <summary>Bir stratejinin denenecek parametre varyantları. Dims, komşu varyantları bulmak için ızgara boyutlarıdır.</summary>
public class VariantFamily
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Rationale { get; init; } = "";
    public int[] Dims { get; init; } = Array.Empty<int>();
    /// <summary>Varyantın stratejisi; ayarlar (ör. taranan stop-loss) verilen kopya üzerinde değiştirilebilir.</summary>
    public Func<int, BacktestSettings, StrategyDefinition> Build { get; init; } = (_, _) => new StrategyDefinition();
    public Func<int, string> Describe { get; init; } = _ => "";
    /// <summary>null: geliştirme döneminin en iyisi seçilir. Dolu: bu varyant denetlenir (kullanıcının hazır stratejisi).</summary>
    public int? FixedIndex { get; init; }

    public int Count => Dims.Aggregate(1, (a, b) => a * b);

    public int[] Coordinates(int k)
    {
        var r = new int[Dims.Length];
        for (int i = 0; i < Dims.Length; i++) { r[i] = k % Dims[i]; k /= Dims[i]; }
        return r;
    }

    /// <summary>Izgarada yalnızca bir parametresi bir adım farklı olan varyantlar.</summary>
    public IEnumerable<int> Neighbours(int k)
    {
        var c = Coordinates(k);
        int stride = 1;
        for (int i = 0; i < Dims.Length; i++)
        {
            if (c[i] > 0) yield return k - stride;
            if (c[i] < Dims[i] - 1) yield return k + stride;
            stride *= Dims[i];
        }
    }

    public static VariantFamily FromTemplate(StrategyTemplate t)
    {
        double[] V(int k) { var r = new double[t.Grid.Length]; for (int i = 0; i < r.Length; i++) { r[i] = t.Grid[i][k % t.Grid[i].Length]; k /= t.Grid[i].Length; } return r; }
        string D(int k) => string.Join(" · ", V(k).Select((v, i) => $"{t.ParamNames[i]} {v.ToString("0.##", CultureInfo.CurrentCulture)}"));
        return new VariantFamily
        {
            Id = t.Id, Name = t.Name, Rationale = t.Rationale, Dims = t.Grid.Select(g => g.Length).ToArray(), Describe = D,
            Build = (k, _) => { var d = t.Build(V(k)); d.Name = $"{t.Name} ({D(k)})"; return d; }
        };
    }

    /// <summary>
    /// Kullanıcının stratejisi: her sayısal parametre (en fazla 4) %20 aşağı ve yukarı oynatılır, ortadaki varyant stratejinin kendisidir.
    /// Sağlam bir strateji küçük parametre değişikliklerinde çökmez.
    /// </summary>
    public static VariantFamily AroundStrategy(StrategyDefinition def, int maxParams = 4)
    {
        var slots = ParameterSweep.GetSlots(def)
            .Where(s => s.Choices == null && Math.Abs(s.Current) > 1e-9).Take(maxParams).ToList();
        var grid = new List<(SweepSlot Slot, double[] Values)>();
        foreach (var s in slots)
        {
            double d = Math.Abs(s.Current) * 0.2;
            if (s.Integer) d = Math.Max(1, Math.Round(d));
            double lo = s.Current - d, hi = s.Current + d;
            if (lo < s.Min || hi > s.Max) continue;   // sınırda: oynatılamaz
            grid.Add((s, new[] { lo, s.Current, hi }));
        }
        double[] V(int k) { var r = new double[grid.Count]; for (int i = 0; i < r.Length; i++) { r[i] = grid[i].Values[k % 3]; k /= 3; } return r; }
        var ranges = grid.Select(g => new SweepRange { Slot = g.Slot, From = g.Values[0], To = g.Values[2], Step = 1 }).ToList();
        int centre = 0;
        for (int i = 0, m = 1; i < grid.Count; i++, m *= 3) centre += m;
        return new VariantFamily
        {
            Id = "user", Name = def.Name, Rationale = "Kendi stratejin: parametreleri ±%20 oynatılarak denetlendi.",
            Dims = grid.Select(_ => 3).ToArray(), FixedIndex = centre,
            Describe = k => k == centre ? "mevcut parametreler"
                : string.Join(" · ", V(k).Select((v, i) => $"{grid[i].Slot.Short} {v.ToString("0.##", CultureInfo.CurrentCulture)}")),
            Build = (k, s) =>
            {
                var d = ParameterSweep.Clone(def);
                ParameterSweep.Apply(d, s, ranges, V(k));
                return d;
            }
        };
    }
}

public record RobustnessData(string Symbol, IReadOnlyList<Candle> Candles);

public class RobustnessOptions
{
    /// <summary>Verinin sonundan ayrılan, seçimde hiç kullanılmayan pay.</summary>
    public double HoldoutRatio { get; set; } = 0.2;
    /// <summary>Doluysa HoldoutRatio yerine bu tarihten sonrası kilitli dönemdir.</summary>
    public DateTime? HoldoutFrom { get; set; }
    /// <summary>Daha önce elle ya da taramayla denenmiş kombinasyon sayısı (düzeltilmiş Sharpe için).</summary>
    public int ExtraTrials { get; set; }
    public int WalkForwardWindows { get; set; } = 6;
}

public enum RobustnessVerdict { Robust, Doubtful, Rejected }

/// <param name="Critical">Kalırsa strateji doğrudan elenir.</param>
public record RobustnessCheck(string Name, string Value, bool? Passed, bool Critical, string Meaning);

public class PeriodStats
{
    public double ReturnPct { get; set; }
    public double Sharpe { get; set; }
    public double MaxDrawdownPct { get; set; }
    public int Trades { get; set; }
}

public class RobustnessReport
{
    public string FamilyId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Interval { get; set; } = "";
    public string ParamsText { get; set; } = "";
    public string Rationale { get; set; } = "";
    public StrategyDefinition Strategy { get; set; } = new();
    public BacktestSettings Settings { get; set; } = new();
    public int Variants { get; set; }
    public int Trials { get; set; }

    public PeriodStats Dev { get; set; } = new();
    public PeriodStats Holdout { get; set; } = new();
    public PeriodStats? Unseen { get; set; }
    public double Pbo { get; set; } = double.NaN;
    /// <summary>Sharpe'ın tesadüfle açıklanamama olasılığı (0-1).</summary>
    public double DeflatedSharpe { get; set; }
    public double WalkForwardSharpe { get; set; }
    public double WalkForwardReturnPct { get; set; }
    public double NeighbourProfitablePct { get; set; } = double.NaN;
    public double DoubleCostSharpe { get; set; }
    public double DelaySharpe { get; set; }
    public double ProfitableYearsPct { get; set; } = double.NaN;
    /// <summary>İşlem başına yön başına dayanabildiği toplam maliyet (%); bunun üstünde kâr biter.</summary>
    public double BreakEvenCostPct { get; set; }

    public List<DateTime> Days { get; set; } = new();
    public double[] DailyReturns { get; set; } = Array.Empty<double>();
    public DateTime HoldoutStart { get; set; }
    public List<RobustnessCheck> Checks { get; } = new();
    public RobustnessVerdict Verdict { get; set; }

    public int Passed => Checks.Count(c => c.Passed == true);
    public int Evaluated => Checks.Count(c => c.Passed != null);
    public string VerdictText => Verdict switch
    {
        RobustnessVerdict.Robust => "Sağlam", RobustnessVerdict.Doubtful => "Şüpheli", _ => "Elendi"
    };
}

// ===================================================================== Denetim

/// <summary>
/// Strateji ailelerini aynı kurallarla dener ve aşırı uyuma karşı denetler. Seçim yalnızca geliştirme döneminde yapılır;
/// kilitli dönem ve doğrulama coinleri, seçim bittikten sonra yalnızca seçilen varyant için hesaba katılır.
/// Birden çok coin verilirse varyantlar coinlerin eşit ağırlıklı ortalama günlük getirisiyle karşılaştırılır.
/// </summary>
public static class RobustnessLab
{
    private const double DaysPerYear = 365;
    public static readonly double Annual = Math.Sqrt(DaysPerYear);

    private sealed class RunData
    {
        public Dictionary<DateTime, double> Daily = new();
        public List<Trade> Trades = new();
        public double EdgeSum;   // işlem başına, maliyet öncesi yüzde kazançların toplamı
    }

    /// <summary>Strateji adındaki "tarama #1220" gibi izlerden, en az kaç kombinasyon denendiğini tahmin eder.</summary>
    public static int TrialsFromName(string name)
    {
        int best = 0;
        foreach (Match m in Regex.Matches(name, @"tarama\s*#(\d+)"))
            if (int.TryParse(m.Groups[1].Value, out int n)) best = Math.Max(best, n);
        return best;
    }

    /// <param name="selection">Seçimde kullanılan coinler.</param>
    /// <param name="unseen">Seçimde hiç kullanılmayan doğrulama coinleri (boş olabilir).</param>
    public static List<RobustnessReport> Run(IReadOnlyList<VariantFamily> families, string interval,
        IReadOnlyList<RobustnessData> selection, IReadOnlyList<RobustnessData> unseen,
        BacktestSettings settings, RobustnessOptions opt, IProgress<int>? progress, CancellationToken ct)
    {
        if (families.Count == 0) throw new InvalidOperationException("En az bir strateji seç.");
        if (selection.Count == 0 || selection.Any(s => s.Candles.Count < 1000))
            throw new InvalidOperationException("Aşırı uyum denetimi için coin başına en az 1.000 mum gerekir. Gün sayısını artır.");

        DateTime first = selection.Min(s => s.Candles[0].OpenTime).Date, last = selection.Max(s => s.Candles[^1].OpenTime).Date;
        int allDays = (int)(last - first).TotalDays + 1;
        DateTime holdout = (opt.HoldoutFrom ?? first.AddDays(Math.Floor(allDays * (1 - Math.Clamp(opt.HoldoutRatio, 0.05, 0.5))))).Date;
        if ((holdout - first).TotalDays < 60 || holdout > last)
            throw new InvalidOperationException("Geliştirme dönemi çok kısa (en az 60 gün gerekir). Gün sayısını artır.");

        var days = Enumerable.Range(0, allDays).Select(i => first.AddDays(i)).ToList();
        int devDays = (int)(holdout - first).TotalDays;
        var caches = selection.Select(_ => new ConcurrentDictionary<string, double[]>()).ToArray();

        // ---- 1) her varyant × seçim coini
        var jobs = (from f in Enumerable.Range(0, families.Count)
                    from k in Enumerable.Range(0, families[f].Count)
                    select (F: f, K: k)).ToList();
        var portfolio = new double[jobs.Count][];
        int done = 0;
        var po = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
        Parallel.For(0, jobs.Count, po, j =>
        {
            var fam = families[jobs[j].F];
            var runs = selection.Select((s, i) => RunOne(fam, jobs[j].K, s.Candles, settings, caches[i], 1, 0)).ToList();
            portfolio[j] = Combine(runs, days);
            progress?.Report(Interlocked.Increment(ref done));
        });

        // ---- 2) deneme sayısı ve Sharpe dağılımı: yalnızca geliştirme dönemi
        var devSharpe = portfolio.Select(p => OverfitStats.Sharpe(p.AsSpan(0, devDays))).ToArray();
        // Kazancı olmayan bir stratejinin Sharpe'ı, yalnızca örneklem hatası yüzünden yaklaşık 1/√gün kadar oynar.
        // Denemelerin gözlenen yayılımı yerine bu kullanılır: çok zarar eden aileler eşiği yapay olarak yükseltmesin,
        // birbirine çok benzeyen varyantlar da düşürmesin.
        double std = 1 / Math.Sqrt(devDays);
        int trials = jobs.Count + Math.Max(0, opt.ExtraTrials);

        var reports = new List<RobustnessReport>();
        int offset = 0;
        foreach (var fam in families)
        {
            ct.ThrowIfCancellationRequested();
            var series = portfolio.Skip(offset).Take(fam.Count).ToList();
            var sharpes = devSharpe.Skip(offset).Take(fam.Count).ToArray();
            offset += fam.Count;
            int best = fam.FixedIndex ?? Array.IndexOf(sharpes, sharpes.Max());
            reports.Add(BuildReport(fam, best, series, sharpes, interval, selection, unseen, settings, opt, caches, days, devDays, holdout, trials, std));
        }
        return reports.OrderBy(r => r.Verdict).ThenByDescending(r => r.Passed).ThenByDescending(r => r.WalkForwardSharpe).ToList();
    }

    private static RobustnessReport BuildReport(VariantFamily fam, int best, List<double[]> series, double[] sharpes, string interval,
        IReadOnlyList<RobustnessData> selection, IReadOnlyList<RobustnessData> unseen, BacktestSettings settings, RobustnessOptions opt,
        ConcurrentDictionary<string, double[]>[] caches, List<DateTime> days, int devDays, DateTime holdout, int trials, double sharpeStd)
    {
        var s = settings.Clone();
        var def = fam.Build(best, s);
        var r = new RobustnessReport
        {
            FamilyId = fam.Id, Name = fam.Name, Rationale = fam.Rationale, Interval = interval, ParamsText = fam.Describe(best),
            Strategy = def, Settings = s.ForStrategy(def), Variants = fam.Count, Trials = trials,
            Days = days, DailyReturns = series[best], HoldoutStart = holdout
        };
        var runs = selection.Select((d, i) => RunOne(fam, best, d.Candles, settings, caches[i], 1, 0)).ToList();
        r.Dev = Stats(series[best].AsSpan(0, devDays), runs.Sum(x => x.Trades.Count(t => t.EntryTime < holdout)));
        r.Holdout = Stats(series[best].AsSpan(devDays), runs.Sum(x => x.Trades.Count(t => t.EntryTime >= holdout)));

        r.Pbo = OverfitStats.ProbabilityOfOverfitting(series.Select(x => x[..devDays]).ToList());
        r.DeflatedSharpe = OverfitStats.ProbabilisticSharpe(series[best].AsSpan(0, devDays), OverfitStats.ExpectedMaxSharpe(trials, sharpeStd));
        var wf = WalkForwardReturns(series, devDays, opt.WalkForwardWindows, fam.FixedIndex);
        var wfStats = Stats(wf, 0);
        r.WalkForwardSharpe = wfStats.Sharpe;
        r.WalkForwardReturnPct = wfStats.ReturnPct;

        var nb = fam.Neighbours(best).ToList();
        if (nb.Count > 0) r.NeighbourProfitablePct = 100.0 * nb.Count(k => sharpes[k] > 0) / nb.Count;

        double Variant(double cost, int delay) => OverfitStats.Sharpe(
            Combine(selection.Select((d, i) => RunOne(fam, best, d.Candles, settings, caches[i], cost, delay)).ToList(), days).AsSpan(0, devDays)) * Annual;
        r.DoubleCostSharpe = Variant(2, 0);
        r.DelaySharpe = Variant(1, 1);

        var years = new List<double>();
        foreach (var g in Enumerable.Range(0, devDays).GroupBy(i => days[i].Year))
        {
            if (g.Count() < 90) continue;   // yılın küçük parçası sayılmaz
            years.Add(g.Aggregate(1.0, (a, i) => a * (1 + series[best][i])) - 1);
        }
        if (years.Count >= 2) r.ProfitableYearsPct = 100.0 * years.Count(y => y > 0) / years.Count;

        int tradeCount = runs.Sum(x => x.Trades.Count);
        r.BreakEvenCostPct = tradeCount == 0 ? 0 : runs.Sum(x => x.EdgeSum) / tradeCount / 2 * 100;

        if (unseen.Count > 0)
        {
            var ur = unseen.Select(d => RunOne(fam, best, d.Candles, settings, new ConcurrentDictionary<string, double[]>(), 1, 0)).ToList();
            var a = unseen.Min(d => d.Candles[0].OpenTime).Date;
            var b = unseen.Max(d => d.Candles[^1].OpenTime).Date;
            var ud = Enumerable.Range(0, (int)(b - a).TotalDays + 1).Select(i => a.AddDays(i)).ToList();
            r.Unseen = Stats(Combine(ur, ud), ur.Sum(x => x.Trades.Count));
        }
        Judge(r, (double)(settings.FeeRate + settings.SlippageRate) * 100);
        return r;
    }

    private static void Judge(RobustnessReport r, double costPct)
    {
        var inv = CultureInfo.CurrentCulture;
        string N(double v) => double.IsFinite(v) ? v.ToString("0.00", inv) : "—";
        string P(double v) => double.IsFinite(v) ? "%" + v.ToString("0", inv) : "—";
        void Add(string n, string v, bool? ok, bool critical, string m) => r.Checks.Add(new RobustnessCheck(n, v, ok, critical, m));

        Add("Yeterli işlem", r.Dev.Trades.ToString("N0", inv), r.Dev.Trades >= 100, false,
            "Geliştirme döneminde en az 100 işlem. Azsa sonuç birkaç şanslı işleme dayanıyor olabilir.");
        Add("İleri yürüyen test", $"Sharpe {N(r.WalkForwardSharpe)}", r.WalkForwardSharpe > 0 && r.WalkForwardSharpe >= 0.5 * r.Dev.Sharpe, true,
            "Parametre geçmişte seçilip sonraki dönemde denendiğinde, başarının en az yarısı korunmalı.");
        Add("Aşırı uyum olasılığı (PBO)", double.IsFinite(r.Pbo) ? P(r.Pbo * 100) : "—", double.IsFinite(r.Pbo) ? r.Pbo <= 0.3 : null, false,
            "Geçmişin en iyisinin sonradan ortalamanın altına düşme olasılığı. %30 ve altı iyi, %50 yazı tura demektir.");
        Add("Düzeltilmiş Sharpe", P(r.DeflatedSharpe * 100), r.DeflatedSharpe >= 0.95, false,
            $"{r.Trials:N0} deneme hesaba katıldığında sonucun şansa bağlı olmama olasılığı. Hedef %95.");
        Add("Komşu parametreler", P(r.NeighbourProfitablePct), double.IsFinite(r.NeighbourProfitablePct) ? r.NeighbourProfitablePct >= 75 : null, false,
            "Parametre bir adım değişince kâr sürmeli. Yalnızca tek bir ayarda çalışan strateji ezberlemiştir.");
        Add("İki kat maliyet", $"Sharpe {N(r.DoubleCostSharpe)}", r.DoubleCostSharpe > 0, true,
            $"Komisyon ve kayma ikiye katlanınca kâr sürmeli. Dayanabildiği maliyet: yön başına %{r.BreakEvenCostPct.ToString("0.000", inv)} (şu an %{costPct.ToString("0.000", inv)}).");
        Add("Bir mum gecikme", $"Sharpe {N(r.DelaySharpe)}", r.DelaySharpe > 0 && r.DelaySharpe >= 0.5 * r.Dev.Sharpe, false,
            "Emir bir mum geç girerse sonuç çökmemeli.");
        Add("Yıllara dağılım", P(r.ProfitableYearsPct), double.IsFinite(r.ProfitableYearsPct) ? r.ProfitableYearsPct >= 60 : null, false,
            "Kâr tek bir boğa ya da ayı yılından gelmemeli; yılların en az %60'ı kârlı olmalı.");
        Add("Kilitli dönem", $"%{r.Holdout.ReturnPct.ToString("0.0", inv)} · Sharpe {N(r.Holdout.Sharpe)}", r.Holdout.Sharpe > 0, true,
            $"{r.HoldoutStart:yyyy-MM-dd} sonrası seçimde hiç kullanılmadı.");
        if (r.Unseen != null)
            Add("Görülmemiş coin", $"%{r.Unseen.ReturnPct.ToString("0.0", inv)} · Sharpe {N(r.Unseen.Sharpe)}", r.Unseen.Sharpe > 0, false,
                "Seçimde kullanılmayan coinlerde aynı ayarla sonuç.");

        int failed = r.Checks.Count(c => c.Passed == false);
        bool critical = r.Dev.Sharpe <= 0 || r.Checks.Any(c => c is { Passed: false, Critical: true });
        r.Verdict = critical || failed > 3 ? RobustnessVerdict.Rejected : failed <= 1 ? RobustnessVerdict.Robust : RobustnessVerdict.Doubtful;
    }

    // ------------------------------------------------------------ yardımcılar

    /// <summary>
    /// Geliştirme döneminin ilk parçası eğitimdir; sonraki her pencerede, o güne kadarki en iyi varyant kullanılır.
    /// fixedIndex doluysa seçim yapılmaz, aynı varyant izlenir.
    /// </summary>
    public static double[] WalkForwardReturns(IReadOnlyList<double[]> series, int devDays, int windows, int? fixedIndex = null)
    {
        windows = Math.Max(1, windows);
        int start = devDays / 3;
        var result = new double[devDays - start];
        for (int w = 0; w < windows; w++)
        {
            int a = start + (int)((long)(devDays - start) * w / windows), b = start + (int)((long)(devDays - start) * (w + 1) / windows);
            int best = fixedIndex ?? 0;
            if (fixedIndex == null)
            {
                double top = double.MinValue;
                for (int k = 0; k < series.Count; k++)
                {
                    double sr = OverfitStats.Sharpe(series[k].AsSpan(0, a));
                    if (sr > top) { top = sr; best = k; }
                }
            }
            Array.Copy(series[best], a, result, a - start, b - a);
        }
        return result;
    }

    public static PeriodStats Stats(ReadOnlySpan<double> daily, int trades)
    {
        double eq = 1, peak = 1, dd = 0;
        foreach (var x in daily)
        {
            eq *= 1 + x;
            if (eq > peak) peak = eq;
            dd = Math.Max(dd, peak > 0 ? 1 - eq / peak : 0);
        }
        return new PeriodStats { ReturnPct = (eq - 1) * 100, MaxDrawdownPct = dd * 100, Sharpe = OverfitStats.Sharpe(daily) * Annual, Trades = trades };
    }

    private static RunData RunOne(VariantFamily fam, int k, IReadOnlyList<Candle> c, BacktestSettings settings,
        IDictionary<string, double[]> cache, double costFactor, int delay)
    {
        var s = settings.Clone();
        var def = fam.Build(k, s);
        s = s.ForStrategy(def);
        double cost = (double)(s.FeeRate + s.SlippageRate) * costFactor;
        s.FeeRate *= (decimal)costFactor;
        s.SlippageRate *= (decimal)costFactor;
        var targets = new RuleBasedStrategy(def, cache).GenerateTargets(c);
        if (delay > 0)
        {
            var late = new int[targets.Length];
            Array.Copy(targets, 0, late, delay, targets.Length - delay);
            targets = late;
        }
        var res = new BacktestEngine().Run(c, targets, s);
        var r = new RunData { Trades = res.Trades };

        double prev = (double)s.InitialCapital;
        for (int i = 0; i < c.Count; i++)
        {
            var day = c[i].OpenTime.Date;
            if (i + 1 < c.Count && c[i + 1].OpenTime.Date == day) continue;
            double eq = (double)res.EquityCurve[i];
            r.Daily[day] = prev > 0 ? eq / prev - 1 : 0;
            prev = eq;
        }
        foreach (var t in res.Trades)
            r.EdgeSum += t.Direction * ((double)t.ExitPrice / (double)t.EntryPrice - 1) + 2 * (double)s.SlippageRate;
        return r;
    }

    /// <summary>Coinlerin eşit ağırlıklı günlük getirisi (o gün verisi olan coinlerin ortalaması).</summary>
    private static double[] Combine(IReadOnlyList<RunData> runs, List<DateTime> days)
    {
        var r = new double[days.Count];
        for (int i = 0; i < r.Length; i++)
        {
            double sum = 0; int n = 0;
            foreach (var x in runs)
                if (x.Daily.TryGetValue(days[i], out double v)) { sum += v; n++; }
            r[i] = n > 0 ? sum / n : 0;
        }
        return r;
    }
}
