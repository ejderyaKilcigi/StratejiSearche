namespace StratejiSearche.Core;

/// <summary>
/// TradingView'de yaygın kullanılan ek göstergeler. Formüller ve varsayılanlar TradingView'deki karşılıklarıyla aynıdır;
/// ısınma mumları NaN bırakılır. EMA/RMA tabanlı olanlar yeterli geçmişten sonra TradingView değerine yakınsar.
/// </summary>
public static partial class IndicatorLibrary
{
    private static double[] ComputePopular(Operand o, IReadOnlyList<Candle> c)
    {
        static int Len(double v) => Math.Max(1, (int)Math.Round(v));
        int n = c.Count;
        int p1 = Len(o.P1), p2 = Len(o.P2), p3 = Len(o.P3), p4 = Len(o.P4);

        switch (o.Kind)
        {
            // ------------------------------------------------------------ fiyat üstü

            case IndicatorKind.Hma:
                {
                    var close = Closes(c);
                    var half = WmaArr(close, Math.Max(1, p1 / 2));
                    var full = WmaArr(close, p1);
                    return WmaArr(Zip(half, full, (a, b) => 2 * a - b), Math.Max(1, (int)Math.Floor(Math.Sqrt(p1))));
                }

            case IndicatorKind.Dema:
                {
                    var e1 = EmaArr(Closes(c), p1);
                    return Zip(e1, EmaArr(e1, p1), (a, b) => 2 * a - b);
                }

            case IndicatorKind.Tema:
                {
                    var e1 = EmaArr(Closes(c), p1);
                    var e2 = EmaArr(e1, p1);
                    var e3 = EmaArr(e2, p1);
                    return Zip(Zip(e1, e2, (a, b) => 3 * (a - b)), e3, (a, b) => a + b);
                }

            case IndicatorKind.Vwma:
                {
                    // Hacim verisi olmayan pencerede (ör. dominans) düz ortalama
                    var close = Closes(c);
                    var vol = Volumes(c);
                    var pv = SumArr(Zip(close, vol, (a, b) => a * b), p1);
                    var v = SumArr(vol, p1);
                    var sma = SmaArr(close, p1);
                    var r = NanArray(n);
                    for (int i = p1 - 1; i < n; i++) r[i] = v[i] > 0 ? pv[i] / v[i] : sma[i];
                    return r;
                }

            case IndicatorKind.Kama:
                return KamaArr(Closes(c), p1, p2, p3);

            case IndicatorKind.Alma:
                return AlmaArr(Closes(c), p1, o.P2, o.P3 > 0 ? o.P3 : 6);

            case IndicatorKind.Keltner:
                {
                    var mid = EmaArr(Closes(c), p1);
                    if (o.Output == 1) return mid;
                    double k = o.Output == 0 ? o.P2 : -o.P2;
                    return Zip(mid, AtrArr(c, p3), (m, a) => m + k * a);
                }

            case IndicatorKind.Chandelier:
                return Chandelier(c, p1, o.P2, useClose: o.P3 < 0.5, o.Output);

            case IndicatorKind.Alligator:
                {
                    // Bill Williams: medyan fiyatın SMMA'sı 8 / 5 / 3 mum ileri kaydırılır (yalnızca geçmiş veri)
                    var (len, shift) = o.Output switch { 0 => (p1, 8), 1 => (p2, 5), _ => (p3, 3) };
                    return Shift(RmaArr(Medians(c), len), shift);
                }

            case IndicatorKind.PivotPoints:
                return PivotPoints(c, (int)Math.Round(o.P1), o.Output);

            // ------------------------------------------------------------ osilatörler

            case IndicatorKind.StochRsi:
                {
                    var rsi = ComputeBase(Operand.Of(IndicatorKind.Rsi, p1), c);
                    var hh = Window(rsi, p2, max: true).Value;
                    var ll = Window(rsi, p2, max: false).Value;
                    var raw = NanArray(n);
                    for (int i = 0; i < n; i++)
                        if (!double.IsNaN(hh[i])) raw[i] = hh[i] == ll[i] ? 50 : (rsi[i] - ll[i]) / (hh[i] - ll[i]) * 100;
                    var k = SmaArr(raw, p3);
                    return o.Output == 0 ? k : SmaArr(k, p4);
                }

            case IndicatorKind.Awesome:
                {
                    var hl2 = Medians(c);
                    return Zip(SmaArr(hl2, p1), SmaArr(hl2, p2), (a, b) => a - b);
                }

            case IndicatorKind.Aroon:
                {
                    // Son p+1 mumdaki en yüksek / en düşüğün üzerinden kaç mum geçtiği (eşitlikte en yenisi)
                    bool up = o.Output == 0;
                    var at = Window(c.Select(x => (double)(up ? x.High : x.Low)).ToArray(), p1 + 1, up).Index;
                    var r = NanArray(n);
                    for (int i = p1; i < n; i++) r[i] = 100.0 * (p1 - (i - at[i])) / p1;
                    return r;
                }

            case IndicatorKind.Cmf:
                {
                    var flow = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        double h = (double)c[i].High, l = (double)c[i].Low, cl = (double)c[i].Close;
                        flow[i] = h == l ? 0 : (2 * cl - l - h) / (h - l) * (double)c[i].Volume;
                    }
                    return Zip(SumArr(flow, p1), SumArr(Volumes(c), p1), (f, v) => v > 0 ? f / v : double.NaN);
                }

            case IndicatorKind.Trix:
                {
                    var log = Closes(c).Select(x => x > 0 ? Math.Log(x) : double.NaN).ToArray();
                    var e = EmaArr(EmaArr(EmaArr(log, p1), p1), p1);
                    var trix = Zip(e, Shift(e, 1), (a, b) => 10000 * (a - b));
                    return o.Output == 0 ? trix : EmaArr(trix, p2);
                }

            case IndicatorKind.Tsi:
                {
                    var close = Closes(c);
                    var pc = Zip(close, Shift(close, 1), (a, b) => a - b);
                    var num = EmaArr(EmaArr(pc, p1), p2);
                    var den = EmaArr(EmaArr(pc.Select(Math.Abs).ToArray(), p1), p2);
                    var tsi = Zip(num, den, (a, b) => b == 0 ? 0 : 100 * a / b);
                    return o.Output == 0 ? tsi : EmaArr(tsi, p3);
                }

            case IndicatorKind.UltimateOsc:
                {
                    var bp = NanArray(n);
                    for (int i = 1; i < n; i++)
                        bp[i] = (double)c[i].Close - Math.Min((double)c[i].Low, (double)c[i - 1].Close);
                    var tr = TrueRangeNaN(c);
                    double[] Avg(int p) => Zip(SumArr(bp, p), SumArr(tr, p), (a, b) => b == 0 ? 0.5 : a / b);
                    var fast = Avg(p1);
                    var mid = Avg(p2);
                    var slow = Avg(p3);
                    var r = new double[n];
                    for (int i = 0; i < n; i++) r[i] = 100 * (4 * fast[i] + 2 * mid[i] + slow[i]) / 7;   // NaN yayılır
                    return r;
                }

            case IndicatorKind.WaveTrend:
                {
                    // LazyBear: "WaveTrend Oscillator [WT]"
                    var ap = Typical(c);
                    var esa = EmaArr(ap, p1);
                    var d = EmaArr(Zip(ap, esa, (a, b) => Math.Abs(a - b)), p1);
                    var ci = Zip(Zip(ap, esa, (a, b) => a - b), d, (a, b) => b == 0 ? 0 : a / (0.015 * b));
                    var wt1 = EmaArr(ci, p2);
                    return o.Output == 0 ? wt1 : SmaArr(wt1, p3);
                }

            case IndicatorKind.SqueezeMomentum:
                return SqueezeMomentum(c, p1, o.P2, p3, o.P4, o.Output);

            case IndicatorKind.Vortex:
                {
                    var move = NanArray(n);
                    for (int i = 1; i < n; i++)
                        move[i] = (double)Math.Abs(o.Output == 0 ? c[i].High - c[i - 1].Low : c[i].Low - c[i - 1].High);
                    return Zip(SumArr(move, p1), SumArr(TrueRangeNaN(c), p1), (a, b) => b == 0 ? 1 : a / b);
                }
        }
        return NanArray(n);
    }

    private static double[] Volumes(IReadOnlyList<Candle> c) => c.Select(x => (double)x.Volume).ToArray();

    private static double[] Medians(IReadOnlyList<Candle> c) => c.Select(x => ((double)x.High + (double)x.Low) / 2).ToArray();

    /// <summary>İki diziyi eleman eleman birleştirir; biri NaN ise sonuç NaN.</summary>
    private static double[] Zip(double[] a, double[] b, Func<double, double, double> f)
    {
        var r = NanArray(a.Length);
        for (int i = 0; i < r.Length; i++)
            if (!double.IsNaN(a[i]) && !double.IsNaN(b[i])) r[i] = f(a[i], b[i]);
        return r;
    }

    /// <summary>
    /// Son p değerin toplamı; pencerede NaN varsa NaN. Her pencere baştan toplanır: kayan toplamda biriken yuvarlama artığı,
    /// hacmin ya da hareketin sıfır olduğu pencerelerde bölmeyi anlamsızlaştırırdı.
    /// </summary>
    private static double[] SumArr(double[] v, int p)
    {
        var r = NanArray(v.Length);
        for (int i = p - 1; i < v.Length; i++)
        {
            double s = 0;
            for (int j = i - p + 1; j <= i; j++) s += v[j];
            r[i] = s;
        }
        return r;
    }

    /// <summary>Wilder ortalaması (RMA / SMMA): ilk değer SMA, sonra (önceki × (p − 1) + yeni) / p.</summary>
    private static double[] RmaArr(double[] v, int p)
    {
        var r = NanArray(v.Length);
        int start = Array.FindIndex(v, x => !double.IsNaN(x));
        if (start < 0 || start + p > v.Length) return r;
        double prev = 0;
        for (int i = start; i < start + p; i++) prev += v[i];
        r[start + p - 1] = prev /= p;
        for (int i = start + p; i < v.Length; i++) r[i] = prev = (prev * (p - 1) + v[i]) / p;
        return r;
    }

    /// <summary>
    /// Son p değerin en büyüğü / en küçüğü ve sırası (eşitlikte en yenisi), O(n). Baştaki NaN'lar atlanır;
    /// pencere dolmadan değer NaN, sıra -1.
    /// </summary>
    private static (double[] Value, int[] Index) Window(double[] v, int p, bool max)
    {
        int n = v.Length;
        var value = NanArray(n);
        var index = new int[n];
        Array.Fill(index, -1);
        int first = Array.FindIndex(v, x => !double.IsNaN(x));
        if (first < 0) return (value, index);
        var dq = new int[n];
        int head = 0, tail = 0;
        for (int i = first; i < n; i++)
        {
            while (tail > head && (max ? v[dq[tail - 1]] <= v[i] : v[dq[tail - 1]] >= v[i])) tail--;
            dq[tail++] = i;
            if (dq[head] <= i - p) head++;
            if (i < first + p - 1) continue;
            index[i] = dq[head];
            value[i] = v[dq[head]];
        }
        return (value, index);
    }

    /// <summary>Son p değere uydurulan doğrunun son noktası (Pine ta.linreg(v, p, 0)).</summary>
    private static double[] LinRegArr(double[] v, int p)
    {
        var r = NanArray(v.Length);
        double sx = 0, sxx = 0;
        for (int x = 0; x < p; x++) { sx += x; sxx += (double)x * x; }
        double den = p * sxx - sx * sx;
        for (int i = p - 1; i < v.Length; i++)
        {
            double sy = 0, sxy = 0;
            for (int x = 0; x < p; x++)
            {
                double y = v[i - p + 1 + x];
                sy += y; sxy += x * y;
            }
            double slope = den == 0 ? 0 : (p * sxy - sx * sy) / den;
            r[i] = (sy - slope * sx) / p + slope * (p - 1);
        }
        return r;
    }

    /// <summary>Kaufman uyarlanır ortalaması: yumuşatma, fiyatın ne kadar düz ilerlediğine (verimlilik oranı) göre değişir.</summary>
    private static double[] KamaArr(double[] v, int p, int fast, int slow)
    {
        var r = NanArray(v.Length);
        if (v.Length <= p) return r;
        double kf = 2.0 / (fast + 1), ks = 2.0 / (slow + 1);
        double k = v[p - 1];
        for (int i = p; i < v.Length; i++)
        {
            double noise = 0;
            for (int j = i - p + 1; j <= i; j++) noise += Math.Abs(v[j] - v[j - 1]);
            double er = noise == 0 ? 0 : Math.Abs(v[i] - v[i - p]) / noise;
            double a = er * (kf - ks) + ks;
            k += a * a * (v[i] - k);
            r[i] = k;
        }
        return r;
    }

    /// <summary>Arnaud Legoux ortalaması: ağırlıklar, merkezi "kayma" ile son mumlara yaklaştırılmış bir çan eğrisidir.</summary>
    private static double[] AlmaArr(double[] v, int p, double offset, double sigma)
    {
        var r = NanArray(v.Length);
        double m = offset * (p - 1), s = p / sigma, norm = 0;
        var w = new double[p];
        for (int i = 0; i < p; i++) norm += w[i] = Math.Exp(-(i - m) * (i - m) / (2 * s * s));
        for (int i = p - 1; i < v.Length; i++)
        {
            double sum = 0;
            for (int j = 0; j < p; j++) sum += v[i - p + 1 + j] * w[j];
            r[i] = sum / norm;
        }
        return r;
    }

    /// <summary>
    /// Chandelier Exit: son p mumun tepesinden (dibinden) ATR × çarpan geride duran, trend yönünde ilerleyen stop.
    /// output 0: aktif stop çizgisi, 1: yön (1 / -1).
    /// </summary>
    private static double[] Chandelier(IReadOnlyList<Candle> c, int p, double mult, bool useClose, int output)
    {
        int n = c.Count;
        var line = NanArray(n);
        var dir = NanArray(n);
        var atr = AtrArr(c, p);
        var hh = Window(c.Select(x => (double)(useClose ? x.Close : x.High)).ToArray(), p, true).Value;
        var ll = Window(c.Select(x => (double)(useClose ? x.Close : x.Low)).ToArray(), p, false).Value;
        double ls = 0, ss = 0;
        int d = 1;
        bool has = false;
        for (int i = 0; i < n; i++)
        {
            if (double.IsNaN(atr[i]) || double.IsNaN(hh[i])) continue;
            double lsNew = hh[i] - mult * atr[i], ssNew = ll[i] + mult * atr[i];
            double lsPrev = has ? ls : lsNew, ssPrev = has ? ss : ssNew;
            double close = (double)c[i].Close;
            if (i > 0)
            {
                double pc = (double)c[i - 1].Close;
                if (pc > lsPrev) lsNew = Math.Max(lsNew, lsPrev);
                if (pc < ssPrev) ssNew = Math.Min(ssNew, ssPrev);
            }
            d = close > ssPrev ? 1 : close < lsPrev ? -1 : d;
            ls = lsNew; ss = ssNew; has = true;
            line[i] = d == 1 ? ls : ss;
            dir[i] = d;
        }
        return output == 1 ? dir : line;
    }

    /// <summary>
    /// Klasik pivot noktaları: tamamlanmış önceki günün (haftanın, ayın) yüksek, düşük ve kapanışından. Günler UTC, hafta pazartesi başlar.
    /// Veri dönemin ortasından başlıyorsa o eksik dönemden pivot üretilmez. output: P, R1, S1, R2, S2.
    /// </summary>
    private static double[] PivotPoints(IReadOnlyList<Candle> c, int period, int output)
    {
        DateTime StartOf(DateTime t) => period switch
        {
            1 => t.Date.AddDays(-(((int)t.DayOfWeek + 6) % 7)),
            2 => new DateTime(t.Year, t.Month, 1, 0, 0, 0, t.Kind),
            _ => t.Date
        };

        var r = NanArray(c.Count);
        if (c.Count == 0) return r;
        var start = StartOf(c[0].OpenTime);
        bool complete = c[0].OpenTime == start;
        double h = double.MinValue, l = double.MaxValue, close = 0, level = double.NaN;
        for (int i = 0; i < c.Count; i++)
        {
            var s = StartOf(c[i].OpenTime);
            if (s != start)
            {
                if (complete)
                {
                    double p = (h + l + close) / 3;
                    level = output switch { 1 => 2 * p - l, 2 => 2 * p - h, 3 => p + (h - l), 4 => p - (h - l), _ => p };
                }
                start = s; complete = true;
                h = double.MinValue; l = double.MaxValue;
            }
            h = Math.Max(h, (double)c[i].High);
            l = Math.Min(l, (double)c[i].Low);
            close = (double)c[i].Close;
            r[i] = level;
        }
        return r;
    }

    /// <summary>
    /// Squeeze Momentum (LazyBear). output 0: momentum, 1: sıkışma (Bollinger bantları Keltner kanalının içindeyse 1, değilse 0).
    /// LazyBear'ın kodunda Bollinger için yanlışlıkla Keltner çarpanı kullanılır; burada Bollinger çarpanı uygulanır.
    /// </summary>
    private static double[] SqueezeMomentum(IReadOnlyList<Candle> c, int bbLen, double bbMult, int kcLen, double kcMult, int output)
    {
        int n = c.Count;
        var close = Closes(c);
        var kcMid = SmaArr(close, kcLen);
        if (output == 0)
        {
            var mid = Mid(Mid(RollingExtreme(c, kcLen, true), RollingExtreme(c, kcLen, false)), kcMid);
            return LinRegArr(Zip(close, mid, (a, b) => a - b), kcLen);
        }
        var bbMid = SmaArr(close, bbLen);
        var std = RollingStd(close, bbLen);
        var range = SmaArr(TrueRangeNaN(c), kcLen);
        var r = NanArray(n);
        for (int i = 0; i < n; i++)
        {
            double bb = bbMult * std[i], kc = kcMult * range[i];
            if (double.IsNaN(bb) || double.IsNaN(kc) || double.IsNaN(bbMid[i]) || double.IsNaN(kcMid[i])) continue;
            r[i] = bbMid[i] - bb > kcMid[i] - kc && bbMid[i] + bb < kcMid[i] + kc ? 1 : 0;
        }
        return r;
    }
}
