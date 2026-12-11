namespace StratejiSearche.Core;

/// <summary>Bir operandın tüm mumlar için değer dizisini hesaplar. Hesaplanamayan (ısınma) yerler NaN olur.</summary>
public static class IndicatorLibrary
{
    public static double[] Compute(Operand o, IReadOnlyList<Candle> c)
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
                {
                    var r = NanArray(n);
                    if (n <= p1) return r;
                    var tr = new double[n];
                    for (int i = 1; i < n; i++)
                    {
                        double h = (double)c[i].High, l = (double)c[i].Low, pc = (double)c[i - 1].Close;
                        tr[i] = Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
                    }
                    double atr = 0;
                    for (int i = 1; i <= p1; i++) atr += tr[i];
                    atr /= p1;
                    r[p1] = atr;
                    for (int i = p1 + 1; i < n; i++)
                    {
                        atr = (atr * (p1 - 1) + tr[i]) / p1;
                        r[i] = atr;
                    }
                    return r;
                }

            case IndicatorKind.Stochastic:
                {
                    var k = NanArray(n);
                    var hh = RollingExtreme(c, p1, max: true);
                    var ll = RollingExtreme(c, p1, max: false);
                    for (int i = p1 - 1; i < n; i++)
                        k[i] = hh[i] == ll[i] ? 50 : ((double)c[i].Close - ll[i]) / (hh[i] - ll[i]) * 100;
                    return o.Output == 0 ? k : SmaArr(k, p2);
                }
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