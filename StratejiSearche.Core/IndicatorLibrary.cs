namespace StratejiSearche.Core;

/// <summary>Bir operandın tüm mumlar için değer dizisini hesaplar. Hesaplanamayan (ısınma) yerler NaN olur.</summary>
public static partial class IndicatorLibrary
{
    /// <summary>
    /// Operandın değerleri. Operandın zaman dilimi grafiğinkinden büyükse gösterge birleştirilmiş büyük mumlarda hesaplanır
    /// ve her muma yalnızca o mumun kapanışında kapanmış son büyük mumun değeri verilir.
    /// </summary>
    public static double[] Compute(Operand o, IReadOnlyList<Candle> c)
    {
        if (o.HasTimeframe && c.Count >= 2)
        {
            var baseSpan = BacktestEngine.DetectBarSpan(c);
            if (MultiTimeframe.IsHigher(o.Timeframe, baseSpan))
            {
                var span = MultiTimeframe.SpanFor(o.Timeframe!, baseSpan);
                var htf = MultiTimeframe.Resample(c, span);
                var values = ComputeBase(o.WithoutTimeframe(), htf);
                return MultiTimeframe.MapToBase(c, baseSpan, htf, span, values);
            }
        }
        return ComputeBase(o, c);
    }

    private static double[] ComputeBase(Operand o, IReadOnlyList<Candle> c)
    {
        int n = c.Count;
        int p1 = Math.Max(1, (int)Math.Round(o.P1));
        int p2 = Math.Max(1, (int)Math.Round(o.P2));
        int p3 = Math.Max(1, (int)Math.Round(o.P3));

        switch (o.Kind)
        {
            case IndicatorKind.Constant:
                return Enumerable.Repeat(o.P1, n).ToArray();

            case IndicatorKind.Volume:
                return c.Select(x => (double)x.Volume).ToArray();

            case IndicatorKind.Price:
                return o.Output switch
                {
                    1 => c.Select(x => (double)x.Open).ToArray(),
                    2 => c.Select(x => (double)x.High).ToArray(),
                    3 => c.Select(x => (double)x.Low).ToArray(),
                    _ => Closes(c),
                };

            case IndicatorKind.Sma:
                return SmaArr(Closes(c), p1);

            case IndicatorKind.Ema:
                return EmaArr(Closes(c), p1);

            case IndicatorKind.Rsi:
                {
                    var r = Indicators.Rsi(c, p1);
                    for (int i = 0; i < Math.Min(p1, n); i++) r[i] = double.NaN;
                    return r;
                }

            case IndicatorKind.Macd:
                {
                    var close = Closes(c);
                    var fast = EmaArr(close, p1);
                    var slow = EmaArr(close, p2);
                    var macd = new double[n];
                    for (int i = 0; i < n; i++) macd[i] = fast[i] - slow[i];   // NaN yayılır
                    var signal = EmaArr(macd, p3);
                    if (o.Output == 0) return macd;
                    if (o.Output == 1) return signal;
                    var hist = new double[n];
                    for (int i = 0; i < n; i++) hist[i] = macd[i] - signal[i];
                    return hist;
                }

            case IndicatorKind.Bollinger:
                {
                    var close = Closes(c);
                    var mid = SmaArr(close, p1);
                    if (o.Output == 1) return mid;
                    var std = RollingStd(close, p1);
                    var res = NanArray(n);
                    double sign = o.Output == 0 ? 1 : -1;
                    for (int i = p1 - 1; i < n; i++)
                        res[i] = mid[i] + sign * o.P2 * std[i];
                    return res;
                }

            case IndicatorKind.Atr:
                return AtrArr(c, p1);

            case IndicatorKind.Stochastic:
                {
                    var k = NanArray(n);
                    var hh = RollingExtreme(c, p1, max: true);
                    var ll = RollingExtreme(c, p1, max: false);
                    for (int i = p1 - 1; i < n; i++)
                        k[i] = hh[i] == ll[i] ? 50 : ((double)c[i].Close - ll[i]) / (hh[i] - ll[i]) * 100;
                    return o.Output == 0 ? k : SmaArr(k, p2);
                }

            case IndicatorKind.Wma:
                return WmaArr(Closes(c), p1);

            case IndicatorKind.Vwap:
                return Vwap(c);

            case IndicatorKind.Supertrend:
                return Supertrend(c, p1, o.P2, o.Output);

            case IndicatorKind.ParabolicSar:
                return ParabolicSar(c, o.P1 > 0 ? o.P1 : 0.02, o.P2 > 0 ? o.P2 : 0.2);

            case IndicatorKind.Ichimoku:
                if (o.Output <= 1)
                {
                    int per = o.Output == 0 ? p1 : p2;
                    return Mid(RollingExtreme(c, per, true), RollingExtreme(c, per, false));
                }
                // bulut, Kijun periyodu kadar ileri kaydırılır (sadece geçmiş veri)
                return Shift(IchimokuRawSpan(c, p1, p2, p3, o.Output == 2), p2);

            case IndicatorKind.Donchian:
                {
                    // Kırılım stratejileri için: kanal mevcut mumu içermez (önceki p mum)
                    var up = Shift(RollingExtreme(c, p1, true), 1);
                    var dn = Shift(RollingExtreme(c, p1, false), 1);
                    return o.Output == 0 ? up : o.Output == 2 ? dn : Mid(up, dn);
                }

            case IndicatorKind.Adx:
                return Adx(c, p1, o.Output);

            case IndicatorKind.Cci:
                {
                    var tp = Typical(c);
                    var sma = SmaArr(tp, p1);
                    var r = NanArray(n);
                    for (int i = p1 - 1; i < n; i++)
                    {
                        double md = 0;
                        for (int j = i - p1 + 1; j <= i; j++) md += Math.Abs(tp[j] - sma[i]);
                        md /= p1;
                        r[i] = md == 0 ? 0 : (tp[i] - sma[i]) / (0.015 * md);
                    }
                    return r;
                }

            case IndicatorKind.WilliamsR:
                {
                    var hh = RollingExtreme(c, p1, true);
                    var ll = RollingExtreme(c, p1, false);
                    var r = NanArray(n);
                    for (int i = p1 - 1; i < n; i++)
                        r[i] = hh[i] == ll[i] ? -50 : (hh[i] - (double)c[i].Close) / (hh[i] - ll[i]) * -100;
                    return r;
                }

            case IndicatorKind.Mfi:
                {
                    var tp = Typical(c);
                    var r = NanArray(n);
                    double pos = 0, neg = 0;
                    var flowPos = new double[n];
                    var flowNeg = new double[n];
                    for (int i = 1; i < n; i++)
                    {
                        double mf = tp[i] * (double)c[i].Volume;
                        if (tp[i] > tp[i - 1]) flowPos[i] = mf; else if (tp[i] < tp[i - 1]) flowNeg[i] = mf;
                        pos += flowPos[i]; neg += flowNeg[i];
                        if (i > p1) { pos -= flowPos[i - p1]; neg -= flowNeg[i - p1]; }
                        if (i >= p1) r[i] = neg <= 0 ? 100 : pos <= 0 ? 0 : 100 - 100 / (1 + pos / neg);
                    }
                    return r;
                }

            case IndicatorKind.Obv:
                {
                    var r = new double[n];
                    for (int i = 1; i < n; i++)
                    {
                        double v = (double)c[i].Volume;
                        r[i] = r[i - 1] + (c[i].Close > c[i - 1].Close ? v : c[i].Close < c[i - 1].Close ? -v : 0);
                    }
                    return r;
                }

            case IndicatorKind.Roc:
                {
                    var close = Closes(c);
                    var r = NanArray(n);
                    for (int i = p1; i < n; i++)
                        r[i] = close[i - p1] == 0 ? double.NaN : (close[i] / close[i - p1] - 1) * 100;
                    return r;
                }

            case IndicatorKind.Ott:
            case IndicatorKind.Tott:
            case IndicatorKind.Sott:
            case IndicatorKind.Most:
            case IndicatorKind.PMax:
            case IndicatorKind.AlphaTrend:
            case IndicatorKind.TrendMagic:
            case IndicatorKind.TillsonT3:
            case IndicatorKind.MavilimW:
                return ComputeKivanc(o, c);

            case IndicatorKind.Hma:
            case IndicatorKind.Dema:
            case IndicatorKind.Tema:
            case IndicatorKind.Vwma:
            case IndicatorKind.Kama:
            case IndicatorKind.Alma:
            case IndicatorKind.Keltner:
            case IndicatorKind.Chandelier:
            case IndicatorKind.Alligator:
            case IndicatorKind.PivotPoints:
            case IndicatorKind.StochRsi:
            case IndicatorKind.Awesome:
            case IndicatorKind.Aroon:
            case IndicatorKind.Cmf:
            case IndicatorKind.Trix:
            case IndicatorKind.Tsi:
            case IndicatorKind.UltimateOsc:
            case IndicatorKind.WaveTrend:
            case IndicatorKind.SqueezeMomentum:
            case IndicatorKind.Vortex:
                return ComputePopular(o, c);

            case IndicatorKind.Pine:
                return PineLibrary.Compute(o, c);
        }
        return NanArray(n);
    }

    private static double[] Closes(IReadOnlyList<Candle> c) => c.Select(x => (double)x.Close).ToArray();

    private static double[] NanArray(int n)
    {
        var r = new double[n];
        Array.Fill(r, double.NaN);
        return r;
    }

    /// <summary>Kayan ortalama, O(n). Pencerede NaN varsa sonuç NaN.</summary>
    private static double[] SmaArr(double[] v, int p)
    {
        var r = NanArray(v.Length);
        double sum = 0;
        int nanCount = 0;
        for (int i = 0; i < v.Length; i++)
        {
            if (double.IsNaN(v[i])) nanCount++; else sum += v[i];
            if (i >= p)
            {
                double old = v[i - p];
                if (double.IsNaN(old)) nanCount--; else sum -= old;
            }
            if (i >= p - 1 && nanCount == 0) r[i] = sum / p;
        }
        return r;
    }

    /// <summary>Kayan popülasyon standart sapması, O(n). Sayısal kararlılık için ilk değere göre kaydırılır.</summary>
    private static double[] RollingStd(double[] v, int p)
    {
        var r = NanArray(v.Length);
        if (v.Length == 0) return r;
        double shift = v[0], sum = 0, sumSq = 0;
        for (int i = 0; i < v.Length; i++)
        {
            double x = v[i] - shift;
            sum += x; sumSq += x * x;
            if (i >= p)
            {
                double y = v[i - p] - shift;
                sum -= y; sumSq -= y * y;
            }
            if (i >= p - 1)
            {
                double mean = sum / p;
                r[i] = Math.Sqrt(Math.Max(0, sumSq / p - mean * mean));
            }
        }
        return r;
    }

    /// <summary>Son p mumun en yüksek High (max) ya da en düşük Low değeri; monoton kuyruk ile O(n).</summary>
    /// <summary>Kaydırılmamış Senkou A (spanA=true) ya da B değerleri: i. eleman i. mumda hesaplanan değerdir.</summary>
    private static double[] IchimokuRawSpan(IReadOnlyList<Candle> c, int p1, int p2, int p3, bool spanA)
    {
        if (!spanA) return Mid(RollingExtreme(c, p3, true), RollingExtreme(c, p3, false));
        var tenkan = Mid(RollingExtreme(c, p1, true), RollingExtreme(c, p1, false));
        var kijun = Mid(RollingExtreme(c, p2, true), RollingExtreme(c, p2, false));
        var span = new double[c.Count];
        for (int i = 0; i < span.Length; i++) span[i] = (tenkan[i] + kijun[i]) / 2;
        return span;
    }

    /// <summary>
    /// Ichimoku bulutunun son mumdan sonraki (gelecekteki) kısmı: Senkou A/B için Kijun periyodu kadar değer.
    /// k. eleman, son mumdan k+1 mum sonrasına çizilir. Yalnızca grafikte kullanılır; strateji hesaplarına girmez.
    /// </summary>
    public static (double[] SpanA, double[] SpanB) IchimokuFuture(Operand o, IReadOnlyList<Candle> c)
    {
        int p1 = Math.Max(1, (int)Math.Round(o.P1));
        int p2 = Math.Max(1, (int)Math.Round(o.P2));
        int p3 = Math.Max(1, (int)Math.Round(o.P3));
        var a = IchimokuRawSpan(c, p1, p2, p3, true);
        var b = IchimokuRawSpan(c, p1, p2, p3, false);
        var fa = new double[p2];
        var fb = new double[p2];
        for (int k = 0; k < p2; k++)
        {
            int src = c.Count - p2 + k;
            fa[k] = src >= 0 ? a[src] : double.NaN;
            fb[k] = src >= 0 ? b[src] : double.NaN;
        }
        return (fa, fb);
    }

    private static double[] RollingExtreme(IReadOnlyList<Candle> c, int p, bool max)
    {
        int n = c.Count;
        var r = NanArray(n);
        var vals = new double[n];
        for (int i = 0; i < n; i++) vals[i] = max ? (double)c[i].High : (double)c[i].Low;

        var dq = new int[n];
        int head = 0, tail = 0;
        for (int i = 0; i < n; i++)
        {
            while (tail > head && (max ? vals[dq[tail - 1]] <= vals[i] : vals[dq[tail - 1]] >= vals[i])) tail--;
            dq[tail++] = i;
            if (dq[head] <= i - p) head++;
            if (i >= p - 1) r[i] = vals[dq[head]];
        }
        return r;
    }

    private static double[] Typical(IReadOnlyList<Candle> c) =>
        c.Select(x => ((double)x.High + (double)x.Low + (double)x.Close) / 3).ToArray();

    private static double[] Mid(double[] a, double[] b)
    {
        var r = new double[a.Length];
        for (int i = 0; i < a.Length; i++) r[i] = (a[i] + b[i]) / 2;   // NaN yayılır
        return r;
    }

    /// <summary>Diziyi 'by' mum ileri kaydırır: r[i] = v[i - by]. Yalnızca geçmiş veri kullanılır.</summary>
    private static double[] Shift(double[] v, int by)
    {
        var r = NanArray(v.Length);
        for (int i = by; i < v.Length; i++) r[i] = v[i - by];
        return r;
    }

    /// <summary>Ağırlıklı hareketli ortalama (son mum en ağır), O(n).</summary>
    private static double[] WmaArr(double[] v, int p)
    {
        var r = NanArray(v.Length);
        double denom = p * (p + 1) / 2.0;
        for (int i = p - 1; i < v.Length; i++)
        {
            double s = 0;
            for (int k = 0; k < p; k++) s += v[i - k] * (p - k);
            r[i] = s / denom;
        }
        return r;
    }

    /// <summary>Wilder ATR. İlk p mum NaN.</summary>
    private static double[] AtrArr(IReadOnlyList<Candle> c, int p)
    {
        int n = c.Count;
        var r = NanArray(n);
        if (n <= p) return r;
        var tr = TrueRange(c);
        double atr = 0;
        for (int i = 1; i <= p; i++) atr += tr[i];
        atr /= p;
        r[p] = atr;
        for (int i = p + 1; i < n; i++)
        {
            atr = (atr * (p - 1) + tr[i]) / p;
            r[i] = atr;
        }
        return r;
    }

    private static double[] TrueRange(IReadOnlyList<Candle> c)
    {
        var tr = new double[c.Count];
        for (int i = 1; i < c.Count; i++)
        {
            double h = (double)c[i].High, l = (double)c[i].Low, pc = (double)c[i - 1].Close;
            tr[i] = Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
        }
        return tr;
    }

    /// <summary>Her UTC gününün başında sıfırlanan VWAP (tipik fiyat × hacim).</summary>
    private static double[] Vwap(IReadOnlyList<Candle> c)
    {
        var r = new double[c.Count];
        double pv = 0, vol = 0;
        DateTime day = DateTime.MinValue;
        for (int i = 0; i < c.Count; i++)
        {
            if (c[i].OpenTime.Date != day) { day = c[i].OpenTime.Date; pv = 0; vol = 0; }
            double tp = ((double)c[i].High + (double)c[i].Low + (double)c[i].Close) / 3;
            double v = (double)c[i].Volume;
            pv += tp * v; vol += v;
            r[i] = vol > 0 ? pv / vol : tp;
        }
        return r;
    }

    /// <summary>Supertrend. output 0: çizgi, 1: yön (1 yükseliş / -1 düşüş).</summary>
    private static double[] Supertrend(IReadOnlyList<Candle> c, int p, double mult, int output)
    {
        int n = c.Count;
        var line = NanArray(n);
        var dir = NanArray(n);
        var atr = AtrArr(c, p);
        double fu = 0, fl = 0;
        int d = 1;
        bool started = false;
        for (int i = 0; i < n; i++)
        {
            if (double.IsNaN(atr[i])) continue;
            double hl2 = ((double)c[i].High + (double)c[i].Low) / 2;
            double bu = hl2 + mult * atr[i], bl = hl2 - mult * atr[i];
            double close = (double)c[i].Close;
            if (!started)
            {
                fu = bu; fl = bl;
                d = close >= hl2 ? 1 : -1;
                started = true;
            }
            else
            {
                double pc = (double)c[i - 1].Close;
                fu = bu < fu || pc > fu ? bu : fu;
                fl = bl > fl || pc < fl ? bl : fl;
                if (d == 1 && close < fl) d = -1;
                else if (d == -1 && close > fu) d = 1;
            }
            line[i] = d == 1 ? fl : fu;
            dir[i] = d;
        }
        return output == 1 ? dir : line;
    }

    /// <summary>Wilder Parabolic SAR. Mum i'nin değeri i. mumun verisiyle (tersine dönüş dahil) kesinleşir.</summary>
    private static double[] ParabolicSar(IReadOnlyList<Candle> c, double step, double max)
    {
        int n = c.Count;
        var r = NanArray(n);
        if (n < 2) return r;

        bool up = c[1].Close >= c[0].Close;
        double sar = up ? (double)c[0].Low : (double)c[0].High;
        double ep = up ? (double)c[1].High : (double)c[1].Low;
        double af = step;
        r[1] = sar;

        for (int i = 2; i < n; i++)
        {
            double hi = (double)c[i].High, lo = (double)c[i].Low;
            sar += af * (ep - sar);
            if (up)
            {
                sar = Math.Min(sar, Math.Min((double)c[i - 1].Low, (double)c[i - 2].Low));
                if (lo < sar)
                {
                    // Tersine dönüş: SAR önceki uç noktaya gider, ama bu mumun aralığının dışında kalır (TA-Lib ile aynı)
                    up = false; sar = Math.Max(ep, hi); ep = lo; af = step;
                }
                else if (hi > ep) { ep = hi; af = Math.Min(af + step, max); }
            }
            else
            {
                sar = Math.Max(sar, Math.Max((double)c[i - 1].High, (double)c[i - 2].High));
                if (hi > sar)
                {
                    up = true; sar = Math.Min(ep, lo); ep = hi; af = step;
                }
                else if (lo < ep) { ep = lo; af = Math.Min(af + step, max); }
            }
            r[i] = sar;
        }
        return r;
    }

    /// <summary>Wilder ADX / DMI. output 0: ADX, 1: +DI, 2: -DI.</summary>
    private static double[] Adx(IReadOnlyList<Candle> c, int p, int output)
    {
        int n = c.Count;
        var adx = NanArray(n);
        var pdi = NanArray(n);
        var mdi = NanArray(n);
        if (n <= 2 * p) return output == 0 ? adx : output == 1 ? pdi : mdi;

        var tr = TrueRange(c);
        double sTr = 0, sP = 0, sM = 0, sumDx = 0, adxVal = 0;
        for (int i = 1; i < n; i++)
        {
            double upMove = (double)(c[i].High - c[i - 1].High);
            double downMove = (double)(c[i - 1].Low - c[i].Low);
            double pdm = upMove > downMove && upMove > 0 ? upMove : 0;
            double mdm = downMove > upMove && downMove > 0 ? downMove : 0;

            if (i <= p)
            {
                sTr += tr[i]; sP += pdm; sM += mdm;
                if (i < p) continue;
            }
            else
            {
                sTr = sTr - sTr / p + tr[i];
                sP = sP - sP / p + pdm;
                sM = sM - sM / p + mdm;
            }

            double pd = sTr == 0 ? 0 : 100 * sP / sTr;
            double md = sTr == 0 ? 0 : 100 * sM / sTr;
            pdi[i] = pd; mdi[i] = md;
            double dx = pd + md == 0 ? 0 : 100 * Math.Abs(pd - md) / (pd + md);

            if (i < 2 * p) sumDx += dx;
            else if (i == 2 * p) { sumDx += dx; adxVal = sumDx / (p + 1); adx[i] = adxVal; }
            else { adxVal = (adxVal * (p - 1) + dx) / p; adx[i] = adxVal; }
        }
        return output == 0 ? adx : output == 1 ? pdi : mdi;
    }

    private static double[] EmaArr(double[] v, int p)
    {
        var r = NanArray(v.Length);
        int start = Array.FindIndex(v, x => !double.IsNaN(x));
        if (start < 0 || start + p > v.Length) return r;

        double sum = 0;
        for (int i = start; i < start + p; i++) sum += v[i];
        double prev = sum / p;
        r[start + p - 1] = prev;

        double k = 2.0 / (p + 1);
        for (int i = start + p; i < v.Length; i++)
        {
            prev = v[i] * k + prev * (1 - k);
            r[i] = prev;
        }
        return r;
    }
}