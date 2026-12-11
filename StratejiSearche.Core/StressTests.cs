namespace StratejiSearche.Core;

public record StressRow(string Group, string Name, int Trades, double ReturnPct, double MaxDdPct, string Note);

/// <summary>Stres testleri: maliyet artışı, dönem bölme, Monte Carlo.</summary>
public static class StressTests
{
    public static List<StressRow> Run(IReadOnlyList<Candle> candles, IStrategy strategy,
        BacktestSettings settings, int segments, int mcRuns, IProgress<string>? progress = null)
    {
        var rows = new List<StressRow>();
        var targets = strategy.GenerateTargets(candles);

        // 1) Maliyet stresi
        progress?.Report("Maliyet stresi...");
        foreach (var m in new[] { 1.0m, 2.0m, 3.0m, 5.0m })
        {
            var s = settings.Clone();
            s.FeeRate = settings.FeeRate * m;
            s.SlippageRate = settings.SlippageRate * m;
            var r = new BacktestEngine().Run(candles, targets, s);
            rows.Add(new StressRow("Maliyet", $"Komisyon+kayma x{m:0.#}", r.Trades.Count,
                Convert.ToDouble(r.TotalReturnPct), Convert.ToDouble(r.MaxDrawdownPct), m == 1 ? "temel" : ""));
        }

        // 2) Dönem bölme (sinyaller tüm veride hesaplanır, dilimlenir)
        progress?.Report("Dönem testleri...");
        int n = candles.Count;
        segments = Math.Max(2, segments);
        for (int i = 0; i < segments; i++)
        {
            int a = n * i / segments, b = n * (i + 1) / segments;
            if (b - a < 30) continue;
            var c = candles.Skip(a).Take(b - a).ToList();
            var t = targets.Skip(a).Take(b - a).ToArray();
            var r = new BacktestEngine().Run(c, t, settings);
            rows.Add(new StressRow("Dönem", $"{i + 1}. dilim ({c[0].OpenTime:dd.MM.yy} - {c[^1].OpenTime:dd.MM.yy})",
                r.Trades.Count, Convert.ToDouble(r.TotalReturnPct), Convert.ToDouble(r.MaxDrawdownPct), ""));
        }

        // 3) Monte Carlo: işlem getirilerini (yüzde) yeniden örnekle.
        // Motor her işlemde tüm sermayeyi kullandığı için mutlak kâr/zarar yerine
        // işlem başına yüzde getiri karıştırılır (bileşik büyüme doğru yansısın diye).
        progress?.Report("Monte Carlo...");
        var baseRes = new BacktestEngine().Run(candles, targets, settings);
        var tradeRets = TradeReturns(baseRes.Trades, settings.InitialCapital);
        if (tradeRets.Length >= 5)
        {
            var rng = new Random(12345);
            var rets = new double[mcRuns];
            var dds = new double[mcRuns];
            for (int k = 0; k < mcRuns; k++)
            {
                double eq = 1, peak = 1, dd = 0;
                for (int j = 0; j < tradeRets.Length; j++)
                {
                    eq *= 1 + tradeRets[rng.Next(tradeRets.Length)];
                    if (eq <= 0) { eq = 0; dd = 100; break; }
                    if (eq > peak) peak = eq;
                    double d = (peak - eq) / peak * 100;
                    if (d > dd) dd = d;
                }
                rets[k] = (eq - 1) * 100;
                dds[k] = dd;
            }
            Array.Sort(rets);
            Array.Sort(dds);
            double P(double[] a, double q) => a[Math.Min(a.Length - 1, (int)(q * a.Length))];
            double lossProb = rets.Count(x => x < 0) * 100.0 / mcRuns;
            double bigDd = dds.Count(x => x > 50) * 100.0 / mcRuns;

            rows.Add(new StressRow("Monte Carlo", "Kötü senaryo (%5)", tradeRets.Length, P(rets, 0.05), P(dds, 0.95), "getiri %5 / DD %95"));
            rows.Add(new StressRow("Monte Carlo", "Medyan", tradeRets.Length, P(rets, 0.5), P(dds, 0.5), ""));
            rows.Add(new StressRow("Monte Carlo", "İyi senaryo (%95)", tradeRets.Length, P(rets, 0.95), P(dds, 0.05), "getiri %95 / DD %5"));
            rows.Add(new StressRow("Monte Carlo", "Zarar olasılığı", tradeRets.Length, lossProb, 0, $"{mcRuns} deneme; DD>%50 olasılığı: %{bigDd:0.#}"));
        }
        else
        {
            rows.Add(new StressRow("Monte Carlo", "Yetersiz işlem", tradeRets.Length, 0, 0, "en az 5 işlem gerekir"));
        }
        return rows;
    }

    /// <summary>Her işlemin, işlem öncesi sermayeye göre yüzde getirisi (-1 = sermayenin tamamı).</summary>
    public static double[] TradeReturns(IReadOnlyList<Trade> trades, decimal initialCapital)
    {
        var result = new double[trades.Count];
        decimal eq = initialCapital;
        for (int i = 0; i < trades.Count; i++)
        {
            result[i] = eq > 0 ? (double)(trades[i].Pnl / eq) : 0;
            eq += trades[i].Pnl;
        }
        return result;
    }
}
