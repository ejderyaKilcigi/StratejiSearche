using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace StratejiSearche.Core;

/// <summary>Eğitim penceresinde en iyi parametreyi seçmek için kullanılan ölçüt.</summary>
public enum WalkForwardMetric { Return, Sharpe, ReturnOverDrawdown, ProfitFactor }

public class WalkForwardOptions
{
    /// <summary>Test (out-of-sample) pencere sayısı.</summary>
    public int Windows { get; set; } = 6;
    /// <summary>Bir eğitim penceresinin, eğitim + test uzunluğuna oranı (0.75 = eğitim, testin 3 katı).</summary>
    public double InSampleRatio { get; set; } = 0.75;
    /// <summary>true: eğitim her zaman verinin başından başlar (genişleyen pencere). false: kayan pencere.</summary>
    public bool Anchored { get; set; }
    public WalkForwardMetric Metric { get; set; } = WalkForwardMetric.Sharpe;
    /// <summary>Eğitimde bundan az işlem yapan kombinasyonlar seçilmez (tesadüfi tek işlemli sonuçlar elenir).</summary>
    public int MinTrades { get; set; } = 5;
}

/// <summary>Bir pencerenin mum aralıkları: [IsStart, IsEnd) eğitim, [OosStart, OosEnd) test.</summary>
public record WalkForwardSegment(int IsStart, int IsEnd, int OosStart, int OosEnd);

public class WalkForwardWindow
{
    public int No { get; set; }
    public DateTime IsFrom { get; set; }
    public DateTime IsTo { get; set; }
    public DateTime OosFrom { get; set; }
    public DateTime OosTo { get; set; }
    public string ParamsText { get; set; } = "";
    public double[] Values { get; set; } = Array.Empty<double>();
    /// <summary>Eğitimde yeterli işlem yapan kombinasyon bulunamadıysa true (en iyi skor yine de seçilir).</summary>
    public bool LowTrades { get; set; }

    public int IsTrades { get; set; }
    public double IsReturn { get; set; }
    public double IsSharpe { get; set; }
    public int OosTrades { get; set; }
    public double OosReturn { get; set; }
    public double OosDD { get; set; }
    public double OosPF { get; set; }
    public double OosSharpe { get; set; }
    /// <summary>Bu pencerenin walk-forward verimliliği (%): test getiri hızı / eğitim getiri hızı. Hesaplanamıyorsa NaN.</summary>
    public double Efficiency { get; set; }
}

public class ParamStability
{
    public string Name { get; set; } = "";
    public double Min { get; set; }
    public double Max { get; set; }
    public double Mean { get; set; }
    /// <summary>Değişim katsayısı (%): std / |ortalama|. Küçükse parametre pencereden pencereye az değişiyor.</summary>
    public double CvPct { get; set; }
    /// <summary>Seçilen değerin taranan aralıktaki yayılımı (%): (max-min) / (bitiş-başlangıç).</summary>
    public double RangeUsePct { get; set; }
}

public class WalkForwardResult
{
    public List<WalkForwardWindow> Windows { get; } = new();
    /// <summary>Test pencerelerinin uç uca eklenmiş sermaye eğrisi (ilk değer başlangıç sermayesi).</summary>
    public List<decimal> Equity { get; } = new();
    /// <summary>Eğrinin her noktasının zamanı.</summary>
    public List<DateTime> EquityTimes { get; } = new();
    public List<ParamStability> Stability { get; } = new();

    public double OosReturn { get; set; }
    public double OosMaxDD { get; set; }
    public int OosTrades { get; set; }
    public double BuyHoldReturn { get; set; }
    /// <summary>Toplam walk-forward verimliliği (%). 50-60 üstü genelde sağlam kabul edilir.</summary>
    public double Efficiency { get; set; }
    public double ProfitableWindowsPct { get; set; }
    public int Combinations { get; set; }
}

/// <summary>
/// Walk-forward analizi: veriyi ardışık eğitim / test pencerelerine böler; her eğitim penceresinde parametre taraması
/// yapıp en iyi kombinasyonu seçer ve onu hemen ardından gelen, hiç görmediği test penceresinde dener.
/// Test pencerelerinin sonuçları birleştirilerek stratejinin "ileriye dönük" performansı ölçülür.
/// </summary>
public static class WalkForward
{
    /// <summary>
    /// Pencereleri hesaplar. Test pencereleri veriyi sondan eşit parçalara böler; ilk eğitim penceresi
    /// InSampleRatio'ya göre baştaki kısmı kullanır. Kayan modda her eğitim penceresi aynı uzunluktadır.
    /// </summary>
    public static List<WalkForwardSegment> Segments(int count, WalkForwardOptions o)
    {
        int k = Math.Max(1, o.Windows);
        double r = Math.Clamp(o.InSampleRatio, 0.1, 0.95);
        double isPerOos = r / (1 - r);
        int oos = (int)Math.Floor(count / (k + isPerOos));
        int isLen = count - k * oos;
        if (oos < 2 || isLen < 2) throw new InvalidOperationException("Veri bu pencere sayısı için çok kısa. Pencere sayısını azalt ya da gün sayısını artır.");

        var list = new List<WalkForwardSegment>();
        for (int w = 0; w < k; w++)
        {
            int oosStart = isLen + w * oos;
            int oosEnd = w == k - 1 ? count : oosStart + oos;
            int isStart = o.Anchored ? 0 : oosStart - isLen;
            list.Add(new WalkForwardSegment(isStart, oosStart, oosStart, oosEnd));
        }
        return list;
    }

    public static double Score(BacktestResult r, WalkForwardMetric m) => m switch
    {
        WalkForwardMetric.Return => (double)r.TotalReturnPct,
        WalkForwardMetric.Sharpe => r.Sharpe,
        WalkForwardMetric.ReturnOverDrawdown => (double)r.TotalReturnPct / Math.Max(1.0, (double)r.MaxDrawdownPct),
        _ => (double)r.ProfitFactor
    };

    /// <summary>Mum başına logaritmik büyüme: pencereler farklı uzunlukta olsa da karşılaştırılabilir.</summary>
    public static double GrowthRate(double returnPct, int bars) =>
        bars <= 0 || returnPct <= -100 ? double.NaN : Math.Log(1 + returnPct / 100) / bars;

    /// <summary>Verimlilik (%): test büyüme hızı / eğitim büyüme hızı. Eğitim kârlı değilse anlamsız (NaN).</summary>
    public static double Efficiency(double isReturnPct, int isBars, double oosReturnPct, int oosBars)
    {
        double a = GrowthRate(isReturnPct, isBars), b = GrowthRate(oosReturnPct, oosBars);
        if (double.IsNaN(a) || a <= 0) return double.NaN;
        if (double.IsNaN(b)) return -100;
        return b / a * 100;
    }

    public static WalkForwardResult Run(StrategyDefinition def, IReadOnlyList<Candle> candles,
        List<SweepRange> ranges, BacktestSettings baseSettings, WalkForwardOptions opt,
        IProgress<int>? progress, CancellationToken ct)
    {
        long total = ParameterSweep.CountCombinations(ranges);
        if (total > ParameterSweep.MaxCombinations)
            throw new InvalidOperationException($"En fazla {ParameterSweep.MaxCombinations} kombinasyon denenebilir.");
        var segs = Segments(candles.Count, opt);
        int count = (int)Math.Max(1, total);
        var valueLists = ranges.Select(ParameterSweep.Values).ToList();
        string json = JsonSerializer.Serialize(def);
        var cache = new ConcurrentDictionary<string, double[]>();
        var slices = segs.Select(s => candles.Skip(s.IsStart).Take(s.IsEnd - s.IsStart).ToList()).ToList();

        double[] ValuesOf(int k)
        {
            var values = new double[ranges.Count];
            long rem = k;
            for (int i = 0; i < ranges.Count; i++)
            {
                var vl = valueLists[i];
                values[i] = vl[(int)(rem % vl.Count)];
                rem /= vl.Count;
            }
            return values;
        }

        (StrategyDefinition D, BacktestSettings S) Build(double[] values)
        {
            var d = JsonSerializer.Deserialize<StrategyDefinition>(json)!;
            var s = baseSettings.Clone();
            ParameterSweep.Apply(d, s, ranges, values);
            return (d, s);
        }

        // ---- 1) her kombinasyon için her eğitim penceresinin skoru (sinyaller bir kez, tüm veride hesaplanır)
        var scores = new double[count, segs.Count];
        var isTrades = new int[count, segs.Count];
        int done = 0, reportEvery = Math.Max(1, count / 200);
        Parallel.For(0, count, new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1)
        }, k =>
        {
            var (d, s) = Build(ValuesOf(k));
            var targets = new RuleBasedStrategy(d, cache).GenerateTargets(candles);
            var engine = new BacktestEngine();
            for (int w = 0; w < segs.Count; w++)
            {
                var seg = segs[w];
                var r = engine.Run(slices[w], targets[seg.IsStart..seg.IsEnd], s);
                double sc = Score(r, opt.Metric);
                scores[k, w] = double.IsFinite(sc) ? sc : double.MinValue;
                isTrades[k, w] = r.Trades.Count;
            }
            int c = Interlocked.Increment(ref done);
            if (c % reportEvery == 0 || c == count) progress?.Report(c);
        });

        // ---- 2) her pencerede en iyi kombinasyonu seç, test penceresinde dene, eğriyi birleştir
        var result = new WalkForwardResult { Combinations = count };
        decimal capital = baseSettings.InitialCapital;
        result.Equity.Add(capital);
        result.EquityTimes.Add(candles[segs[0].OosStart].OpenTime);
        decimal peak = capital;
        double maxDD = 0;
        double isRateSum = 0; int isRateN = 0;
        var engineOos = new BacktestEngine();

        for (int w = 0; w < segs.Count; w++)
        {
            ct.ThrowIfCancellationRequested();
            var seg = segs[w];
            int best = -1; bool low = false;
            for (int k = 0; k < count; k++)
                if (isTrades[k, w] >= opt.MinTrades && (best < 0 || scores[k, w] > scores[best, w])) best = k;
            if (best < 0)
            {
                low = true;
                for (int k = 0; k < count; k++)
                    if (best < 0 || scores[k, w] > scores[best, w]) best = k;
            }

            var values = ValuesOf(best);
            var (d, s) = Build(values);
            var targets = new RuleBasedStrategy(d).GenerateTargets(candles);
            var rIs = engineOos.Run(slices[w], targets[seg.IsStart..seg.IsEnd], s);
            var oosCandles = candles.Skip(seg.OosStart).Take(seg.OosEnd - seg.OosStart).ToList();
            var so = s.Clone();
            so.InitialCapital = capital > 0 ? capital : 0.01m;
            var rOos = engineOos.Run(oosCandles, targets[seg.OosStart..seg.OosEnd], so);

            // ilk pencerenin ilk noktası başlangıç sermayesi olarak zaten eklendi; sonrakilerde her mumun bir noktası olur
            for (int i = w == 0 ? 1 : 0; i < rOos.EquityCurve.Count; i++)
            {
                decimal eq = rOos.EquityCurve[i];
                result.Equity.Add(eq);
                result.EquityTimes.Add(oosCandles[Math.Min(i, oosCandles.Count - 1)].OpenTime);
                if (eq > peak) peak = eq;
                if (peak > 0) maxDD = Math.Max(maxDD, (double)((peak - eq) / peak * 100));
            }
            capital = result.Equity[^1];

            int isBars = seg.IsEnd - seg.IsStart, oosBars = seg.OosEnd - seg.OosStart;
            double isRet = (double)rIs.TotalReturnPct, oosRet = (double)rOos.TotalReturnPct;
            double isRate = GrowthRate(isRet, isBars);
            if (double.IsFinite(isRate)) { isRateSum += isRate; isRateN++; }

            result.Windows.Add(new WalkForwardWindow
            {
                No = w + 1,
                IsFrom = candles[seg.IsStart].OpenTime,
                IsTo = candles[seg.IsEnd - 1].OpenTime,
                OosFrom = candles[seg.OosStart].OpenTime,
                OosTo = candles[seg.OosEnd - 1].OpenTime,
                ParamsText = string.Join(" | ", ranges.Select((r, i) =>
                    $"{r.Slot.Short}={values[i].ToString("0.####", CultureInfo.CurrentCulture)}")),
                Values = values,
                LowTrades = low,
                IsTrades = rIs.Trades.Count,
                IsReturn = Math.Round(isRet, 2),
                IsSharpe = Math.Round(rIs.Sharpe, 2),
                OosTrades = rOos.Trades.Count,
                OosReturn = Math.Round(oosRet, 2),
                OosDD = Math.Round((double)rOos.MaxDrawdownPct, 2),
                OosPF = Math.Round((double)rOos.ProfitFactor, 2),
                OosSharpe = Math.Round(rOos.Sharpe, 2),
                Efficiency = Math.Round(Efficiency(isRet, isBars, oosRet, oosBars), 1)
            });
            result.OosTrades += rOos.Trades.Count;
        }

        // ---- 3) özet
        decimal start = baseSettings.InitialCapital;
        result.OosReturn = Math.Round((double)((result.Equity[^1] / start - 1) * 100), 2);
        result.OosMaxDD = Math.Round(maxDD, 2);
        var first = candles[segs[0].OosStart]; var last = candles[^1];
        result.BuyHoldReturn = Math.Round((double)((last.Close / first.Open - 1) * 100), 2);
        int oosTotalBars = candles.Count - segs[0].OosStart;
        double oosRate = GrowthRate(result.OosReturn, oosTotalBars);
        double avgIs = isRateN > 0 ? isRateSum / isRateN : double.NaN;
        result.Efficiency = double.IsFinite(avgIs) && avgIs > 0 && double.IsFinite(oosRate)
            ? Math.Round(oosRate / avgIs * 100, 1) : double.NaN;
        result.ProfitableWindowsPct = Math.Round(100.0 * result.Windows.Count(x => x.OosReturn > 0) / result.Windows.Count, 1);

        for (int i = 0; i < ranges.Count; i++)
        {
            var vals = result.Windows.Select(x => x.Values[i]).ToList();
            double mean = vals.Average();
            double std = Math.Sqrt(vals.Sum(v => (v - mean) * (v - mean)) / vals.Count);
            double span = ranges[i].To - ranges[i].From;
            result.Stability.Add(new ParamStability
            {
                Name = ranges[i].Slot.Short,
                Min = vals.Min(),
                Max = vals.Max(),
                Mean = Math.Round(mean, 4),
                CvPct = Math.Abs(mean) > 1e-12 ? Math.Round(std / Math.Abs(mean) * 100, 1) : 0,
                RangeUsePct = span > 0 ? Math.Round((vals.Max() - vals.Min()) / span * 100, 1) : 0
            });
        }
        return result;
    }
}
