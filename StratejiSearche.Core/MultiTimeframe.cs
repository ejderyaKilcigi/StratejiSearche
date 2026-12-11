namespace StratejiSearche.Core;

/// <summary>
/// Çoklu zaman dilimi: bir gösterge, grafiğin mumlarından üretilen daha büyük zaman dilimi mumlarında hesaplanır
/// ve her küçük muma, o mumun kapanışında TAMAMEN kapanmış son büyük mumun değeri verilir (ileriye bakma yok).
/// Ör. 1 saatlik grafikte 4s EMA 50: 13:00–14:00 mumunda yalnızca 12:00'de kapanan 4s mumuna kadar olan veri kullanılır.
/// </summary>
public static class MultiTimeframe
{
    /// <summary>Editörde sunulan zaman dilimleri ("" = grafikle aynı).</summary>
    public static readonly string[] Names = { "", "x2", "x3", "x4", "15m", "30m", "1h", "2h", "4h", "6h", "12h", "1d", "3d", "1w" };

    /// <summary>Editörde gösterilen ad: "x2" → "2× grafik".</summary>
    public static string DisplayName(string tf) =>
        tf.Length == 0 ? "Grafikle aynı" : IsRelative(tf, out int k) ? $"{k}× grafik" : tf;

    /// <summary>"x2", "x3" gibi grafiğin katı olan zaman dilimi mi?</summary>
    public static bool IsRelative(string? tf, out int factor)
    {
        factor = 1;
        return tf is { Length: >= 2 } && (tf[0] == 'x' || tf[0] == 'X') && int.TryParse(tf[1..], out factor) && factor >= 2;
    }

    /// <summary>Operandın zaman dilimi süresi; göreli ise grafiğin süresinin katı.</summary>
    public static TimeSpan SpanFor(string tf, TimeSpan baseSpan) =>
        IsRelative(tf, out int k) ? TimeSpan.FromTicks(baseSpan.Ticks * k) : Span(tf);

    // Binance haftalık mumları pazartesi 00:00 UTC'de açılır
    private static readonly long WeekAnchor = new DateTime(1970, 1, 5, 0, 0, 0, DateTimeKind.Utc).Ticks;

    public static TimeSpan Span(string tf) => AlertEvaluator.IntervalSpan(tf);

    public static DateTime BucketOpen(DateTime t, TimeSpan span)
    {
        long ticks = t.Ticks, s = span.Ticks;
        if (span == TimeSpan.FromDays(7))
        {
            long rel = ticks - WeekAnchor;
            long b = rel >= 0 ? rel - rel % s : rel - ((rel % s) + s) % s;
            return new DateTime(WeekAnchor + b, DateTimeKind.Utc);
        }
        return new DateTime(ticks - ticks % s, DateTimeKind.Utc);
    }

    /// <summary>Küçük mumları büyük zaman dilimi mumlarına birleştirir (açılış, en yüksek, en düşük, kapanış, toplam hacim).</summary>
    public static List<Candle> Resample(IReadOnlyList<Candle> c, TimeSpan span)
    {
        var result = new List<Candle>();
        int i = 0;
        while (i < c.Count)
        {
            var open = BucketOpen(c[i].OpenTime, span);
            decimal o = c[i].Open, h = c[i].High, l = c[i].Low, cl = c[i].Close, v = 0;
            int j = i;
            while (j < c.Count && BucketOpen(c[j].OpenTime, span) == open)
            {
                if (c[j].High > h) h = c[j].High;
                if (c[j].Low < l) l = c[j].Low;
                cl = c[j].Close;
                v += c[j].Volume;
                j++;
            }
            result.Add(new Candle(open, o, h, l, cl, v));
            i = j;
        }
        return result;
    }

    /// <summary>
    /// Büyük zaman dilimi değerlerini küçük mumlara dağıtır: her küçük mumun kapanışında kapanmış son büyük mumun değeri.
    /// Henüz hiç büyük mum kapanmamışsa NaN.
    /// </summary>
    public static double[] MapToBase(IReadOnlyList<Candle> baseCandles, TimeSpan baseSpan, IReadOnlyList<Candle> htf, TimeSpan htfSpan, double[] htfValues)
    {
        var result = new double[baseCandles.Count];
        int k = -1;
        for (int j = 0; j < baseCandles.Count; j++)
        {
            var baseClose = baseCandles[j].OpenTime + baseSpan;
            while (k + 1 < htf.Count && htf[k + 1].OpenTime + htfSpan <= baseClose) k++;
            result[j] = k >= 0 ? htfValues[k] : double.NaN;
        }
        return result;
    }

    /// <summary>Operandın kendi zaman dilimi, grafiğinkinden büyükse true.</summary>
    public static bool IsHigher(string? tf, TimeSpan baseSpan) =>
        !string.IsNullOrWhiteSpace(tf) && SpanFor(tf, baseSpan) > baseSpan;
}
