namespace StratejiSearche.Core;

/// <summary>
/// Piyasa grafiğinde fiyat ve osilatör panellerinin yükseklik payları. Paylar panel anahtarına göre ("price", "rsi"...) saklanır;
/// fiyat paneli 100 kabul edilir, diğerleri ona oranlanır.
/// </summary>
public static class PaneSizes
{
    public const string PriceKey = "price";

    /// <summary>Gösterilen panellerin payları (keys[0] fiyat paneli). Kaydı olmayan osilatör, kayıtlıların ortalaması kadar yer alır.</summary>
    public static double[] Weights(IReadOnlyList<string> keys, IReadOnlyDictionary<string, double>? saved)
    {
        double Saved(string k) => saved != null && saved.TryGetValue(k, out var v) && double.IsFinite(v) && v > 0 ? v : 0;
        double standard = keys.Count == 2 ? 40 : 30;
        var known = keys.Skip(1).Select(Saved).Where(v => v > 0).ToList();
        double other = known.Count > 0 ? Math.Max(standard, known.Average()) : standard;
        return keys.Select((k, i) => Saved(k) is > 0 and var v ? v : i == 0 ? 100 : other).ToArray();
    }

    /// <summary>
    /// Ayırıcı sürüklenince yeni yükseklikler. 0. ayırıcı fiyat grafiği ile osilatörlerin tamamı arasındadır: osilatörler kendi
    /// aralarındaki oranı koruyarak birlikte büyür / küçülür. Sonrakiler yalnızca üstündeki ve altındaki paneli değiştirir.
    /// Hiçbir panel <paramref name="min"/> değerinden küçülmez (baştan küçükse daha da küçülmez); toplam değişmez.
    /// </summary>
    public static double[] Drag(IReadOnlyList<double> heights, int divider, double dy, double min)
    {
        var h = heights.ToArray();
        if (divider < 0 || divider >= h.Length - 1) return h;
        double Floor(int i) => Math.Min(min, heights[i]);
        double up = Floor(divider) - h[divider];   // en fazla bu kadar yukarı

        if (divider > 0)
        {
            dy = Math.Clamp(dy, up, h[divider + 1] - Floor(divider + 1));
            h[divider] += dy;
            h[divider + 1] -= dy;
            return h;
        }

        double below = h.Skip(1).Sum(), floors = Enumerable.Range(1, h.Length - 1).Sum(Floor);
        dy = Math.Clamp(dy, up, below - floors);
        h[0] += dy;
        // alt panelleri orantılı dağıt; tabana takılan sabitlenir, kalanı diğerleri paylaşır
        double left = below - dy;
        var free = Enumerable.Range(1, h.Length - 1).ToList();
        while (free.Count > 0)
        {
            double sum = free.Sum(i => heights[i]);
            if (sum <= 0) break;
            double k = left / sum;
            var stuck = free.Where(i => heights[i] * k < Floor(i)).ToList();
            if (stuck.Count == 0) { foreach (int i in free) h[i] = heights[i] * k; break; }
            foreach (int i in stuck) { h[i] = Floor(i); left -= h[i]; free.Remove(i); }
        }
        return h;
    }

    /// <summary>Yükseklikleri kaydedilecek paylara çevirir (fiyat = 100).</summary>
    public static Dictionary<string, double> ToWeights(IReadOnlyList<string> keys, IReadOnlyList<double> heights) =>
        Enumerable.Range(0, keys.Count).ToDictionary(i => keys[i], i => Math.Round(heights[i] * 100 / Math.Max(1, heights[0]), 2));
}
