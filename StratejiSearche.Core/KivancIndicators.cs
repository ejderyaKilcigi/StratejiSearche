namespace StratejiSearche.Core;

/// <summary>
/// Kıvanç Özbilgiç'in TradingView'de açık kaynak yayımladığı göstergeler (OTT, TOTT, SOTT ve MOST'un fikir sahibi Anıl Özekşi'dir).
/// Formüller Pine Script kaynaklarıyla aynıdır. Tek fark ısınma döneminde: Pine'da VAR ve WWMA ortalamaları 0'dan başlar ve ilk
/// mumlarda anlamsız değerler üretir; burada ilk geçerli fiyattan başlatılır ve ısınma mumları NaN bırakılır. Yeterli geçmişten
/// sonra değerler TradingView ile aynı olur. AlphaTrend ve Trend Magic Pine ile birebir aynıdır (Pine'ın çizdiği 0'lar NaN olur).
/// </summary>
public static partial class IndicatorLibrary
{
    private static double[] ComputeKivanc(Operand o, IReadOnlyList<Candle> c)
    {
        static int Len(double v) => Math.Max(1, (int)Math.Round(v));
        static MaType Ma(double v) => (MaType)Math.Clamp((int)Math.Round(v), 0, IndicatorCatalog.MaTypes.Length - 1);

        switch (o.Kind)
        {
            case IndicatorKind.Ott:
                {
                    var mavg = KivancMa(Closes(c), Len(o.P1), Ma(o.P3));
                    if (o.Output == 1) return mavg;
                    var (mt, dir) = TrailCore(mavg, PercentOffset(mavg, o.P2));
                    if (o.Output == 2) return dir;
                    return Shift(OttLine(mavg, mt, o.P2), 2);   // Pine: plot(OTT[2])
                }

            case IndicatorKind.Tott:
                {
                    var mavg = KivancMa(Closes(c), Len(o.P1), Ma(o.P4));
                    if (o.Output == 2) return mavg;
                    var (mt, _) = TrailCore(mavg, PercentOffset(mavg, o.P2));
                    var ott = OttLine(mavg, mt, o.P2);
                    double k = o.Output == 0 ? 1 + o.P3 : 1 - o.P3;
                    var band = new double[ott.Length];
                    for (int i = 0; i < band.Length; i++) band[i] = ott[i] * k;
                    return Shift(band, 2);                      // Pine: OTTup[2] / OTTdn[2]
                }

            case IndicatorKind.Sott:
                {
                    var src = StochK(c, Len(o.P1));
                    src = VarMa(src, Len(o.P2));
                    for (int i = 0; i < src.Length; i++) src[i] += 1000;   // Pine: src = k + 1000
                    if (o.Output == 0) return src;
                    var mavg = VarMa(src, Len(o.P3));
                    var (mt, _) = TrailCore(mavg, PercentOffset(mavg, o.P4));
                    return Shift(OttLine(mavg, mt, o.P4), 2);
                }

            case IndicatorKind.Most:
                {
                    var exMov = KivancMa(Closes(c), Len(o.P1), Ma(o.P3));
                    if (o.Output == 1) return exMov;
                    var (most, dir) = TrailCore(exMov, PercentOffset(exMov, o.P2));
                    return o.Output == 2 ? dir : most;
                }

            case IndicatorKind.PMax:
                {
                    var hl2 = c.Select(x => ((double)x.High + (double)x.Low) / 2).ToArray();
                    var mavg = KivancMa(hl2, Len(o.P3), Ma(o.P4));
                    if (o.Output == 1) return mavg;
                    var atr = AtrArr(c, Len(o.P1));
                    var off = new double[atr.Length];
                    for (int i = 0; i < off.Length; i++) off[i] = o.P2 * atr[i];
                    var (pmax, dir) = TrailCore(mavg, off);
                    return o.Output == 2 ? dir : pmax;
                }

            case IndicatorKind.AlphaTrend:
                {
                    int ap = Len(o.P2);
                    var atr = SmaArr(TrueRangeNaN(c), ap);
                    var osc = o.P3 >= 0.5
                        ? ComputeBase(Operand.Of(IndicatorKind.Mfi, ap), c)
                        : ComputeBase(Operand.Of(IndicatorKind.Rsi, ap), c);
                    var bull = new bool[c.Count];
                    var valid = new bool[c.Count];
                    for (int i = 0; i < c.Count; i++) { valid[i] = !double.IsNaN(osc[i]); bull[i] = osc[i] >= 50; }
                    var at = RatchetTrend(c, atr, o.P1, bull, valid);
                    return o.Output == 1 ? Shift(at, 2) : at;  // Pine: AlphaTrend ve AlphaTrend[2]
                }

            case IndicatorKind.TrendMagic:
                {
                    var cci = CciOf(Closes(c), Len(o.P1));
                    var atr = SmaArr(TrueRangeNaN(c), Len(o.P3));
                    var bull = new bool[c.Count];
                    var valid = new bool[c.Count];
                    for (int i = 0; i < c.Count; i++) { valid[i] = !double.IsNaN(cci[i]); bull[i] = cci[i] >= 0; }
                    var tm = RatchetTrend(c, atr, o.P2, bull, valid);
                    if (o.Output != 1) return tm;
                    var dir = NanArray(c.Count);
                    for (int i = 0; i < c.Count; i++) if (!double.IsNaN(tm[i])) dir[i] = bull[i] ? 1 : -1;
                    return dir;
                }

            case IndicatorKind.TillsonT3:
                {
                    int len = Len(o.P1);
                    double a = o.P2;
                    var src = c.Select(x => ((double)x.High + (double)x.Low + 2 * (double)x.Close) / 4).ToArray();
                    var e1 = EmaArr(src, len);
                    var e2 = EmaArr(e1, len);
                    var e3 = EmaArr(e2, len);
                    var e4 = EmaArr(e3, len);
                    var e5 = EmaArr(e4, len);
                    var e6 = EmaArr(e5, len);
                    double c1 = -a * a * a;
                    double c2 = 3 * a * a + 3 * a * a * a;
                    double c3 = -6 * a * a - 3 * a - 3 * a * a * a;
                    double c4 = 1 + 3 * a + a * a * a + 3 * a * a;
                    var t3 = new double[src.Length];
                    for (int i = 0; i < t3.Length; i++) t3[i] = c1 * e6[i] + c2 * e5[i] + c3 * e4[i] + c4 * e3[i];
                    return t3;
                }

            case IndicatorKind.MavilimW:
                {
                    int fmal = Len(o.P1), smal = Len(o.P2);
                    int tmal = fmal + smal, fmal2 = smal + tmal, ftmal = tmal + fmal2, smal2 = fmal2 + ftmal;
                    var m = WmaArr(Closes(c), fmal);
                    m = WmaArr(m, smal);
                    m = WmaArr(m, tmal);
                    m = WmaArr(m, fmal2);
                    m = WmaArr(m, ftmal);
                    return WmaArr(m, smal2);
                }
        }
        return NanArray(c.Count);
    }

    /// <summary>OTT/MOST/PMax'te kullanılan hareketli ortalama (Kıvanç Özbilgiç'in getMA fonksiyonu).</summary>
    public static double[] KivancMa(double[] src, int len, MaType type)
    {
        len = Math.Max(1, len);
        switch (type)
        {
            case MaType.Sma: return SmaArr(src, len);
            case MaType.Ema: return EmaArr(src, len);
            case MaType.Wma: return WmaArr(src, len);
            case MaType.Tma: return SmaArr(SmaArr(src, (len + 1) / 2), len / 2 + 1);
            case MaType.Var: return VarMa(src, len);
            case MaType.Wwma:
                {
                    var r = NanArray(src.Length);
                    int first = Array.FindIndex(src, x => !double.IsNaN(x));
                    if (first < 0) return r;
                    double alpha = 1.0 / len, w = src[first];
                    for (int i = first; i < src.Length; i++)
                    {
                        if (double.IsNaN(src[i])) continue;
                        if (i > first) w = alpha * src[i] + (1 - alpha) * w;
                        if (i >= first + len - 1) r[i] = w;
                    }
                    return r;
                }
            case MaType.Zlema:
                {
                    int lag = len / 2;
                    var data = NanArray(src.Length);
                    for (int i = lag; i < src.Length; i++) data[i] = src[i] + (src[i] - src[i - lag]);
                    return EmaArr(data, len);
                }
            case MaType.Tsf:
                {
                    // TSF = linreg(src, len, 0) + (linreg(src, len, 0) - linreg(src, len, 1)) = son noktadaki regresyon + eğim
                    var r = NanArray(src.Length);
                    double sx = 0, sxx = 0;
                    for (int x = 0; x < len; x++) { sx += x; sxx += (double)x * x; }
                    double den = len * sxx - sx * sx;
                    for (int i = len - 1; i < src.Length; i++)
                    {
                        double sy = 0, sxy = 0;
                        for (int x = 0; x < len; x++)
                        {
                            double y = src[i - len + 1 + x];
                            sy += y; sxy += x * y;
                        }
                        double slope = den == 0 ? 0 : (len * sxy - sx * sy) / den;
                        double intercept = (sy - slope * sx) / len;
                        r[i] = intercept + slope * (len - 1) + slope;
                    }
                    return r;
                }
        }
        return NanArray(src.Length);
    }

    /// <summary>
    /// VAR (Variable Index Dynamic Average, Tushar Chande): EMA katsayısı 9 mumluk CMO'nun mutlak değeriyle ölçeklenir.
    /// İlk geçerli değerden başlar; ilk 9 mum (CMO hesaplanamaz) NaN.
    /// </summary>
    public static double[] VarMa(double[] src, int len)
    {
        var r = NanArray(src.Length);
        int first = Array.FindIndex(src, x => !double.IsNaN(x));
        if (first < 0) return r;
        double alpha = 2.0 / (Math.Max(1, len) + 1);
        var up = new double[src.Length];
        var dn = new double[src.Length];
        double sumUp = 0, sumDn = 0, v = src[first];
        for (int i = first + 1; i < src.Length; i++)
        {
            if (double.IsNaN(src[i]) || double.IsNaN(src[i - 1])) continue;
            double d = src[i] - src[i - 1];
            up[i] = d > 0 ? d : 0;
            dn[i] = d < 0 ? -d : 0;
            sumUp += up[i]; sumDn += dn[i];
            if (i - 9 > first) { sumUp -= up[i - 9]; sumDn -= dn[i - 9]; }
            bool ready = i - first >= 9;
            double cmo = ready && sumUp + sumDn > 0 ? Math.Abs((sumUp - sumDn) / (sumUp + sumDn)) : 0;
            v = alpha * cmo * src[i] + (1 - alpha * cmo) * v;
            if (ready) r[i] = v;
        }
        return r;
    }

    private static double[] PercentOffset(double[] mavg, double percent)
    {
        var r = new double[mavg.Length];
        for (int i = 0; i < r.Length; i++) r[i] = mavg[i] * percent * 0.01;
        return r;
    }

    /// <summary>
    /// OTT / MOST / PMax ortak çekirdeği: ortalamanın altında (long) ve üstünde (short) yalnızca trend yönünde ilerleyen stoplar.
    /// Dönüş: MT (yöne göre aktif stop) ve yön (1 / -1).
    /// </summary>
    private static (double[] Stop, double[] Dir) TrailCore(double[] mavg, double[] offset)
    {
        int n = mavg.Length;
        var mt = NanArray(n);
        var dir = NanArray(n);
        double ls = 0, ss = 0;
        int d = 1;
        bool has = false;
        for (int i = 0; i < n; i++)
        {
            double m = mavg[i], f = offset[i];
            if (double.IsNaN(m) || double.IsNaN(f)) continue;
            double lsNew = m - f, ssNew = m + f;
            double lsPrev = has ? ls : lsNew;
            double ssPrev = has ? ss : ssNew;
            if (m > lsPrev) lsNew = Math.Max(lsNew, lsPrev);
            if (m < ssPrev) ssNew = Math.Min(ssNew, ssPrev);
            d = d == -1 && m > ssPrev ? 1 : d == 1 && m < lsPrev ? -1 : d;
            ls = lsNew; ss = ssNew; has = true;
            mt[i] = d == 1 ? ls : ss;
            dir[i] = d;
        }
        return (mt, dir);
    }

    /// <summary>OTT = MAvg > MT ? MT × (200 + yüzde) / 200 : MT × (200 − yüzde) / 200 (kaydırılmamış).</summary>
    private static double[] OttLine(double[] mavg, double[] mt, double percent)
    {
        var r = new double[mavg.Length];
        for (int i = 0; i < r.Length; i++)
            r[i] = mavg[i] > mt[i] ? mt[i] * (200 + percent) / 200 : mt[i] * (200 - percent) / 200;   // NaN yayılır
        return r;
    }

    /// <summary>
    /// AlphaTrend / Trend Magic çekirdeği (Pine ile birebir): yükselişte (Low − ATR × k) yalnızca yukarı, düşüşte (High + ATR × k)
    /// yalnızca aşağı ilerler. Pine'daki gibi önceki değer yokken 0 kabul edilir; Pine'ın ısınmada çizdiği 0 değerleri burada NaN olur.
    /// </summary>
    private static double[] RatchetTrend(IReadOnlyList<Candle> c, double[] atr, double coeff, bool[] bull, bool[] valid)
    {
        var r = NanArray(c.Count);
        double prev = 0;   // Pine: nz(AlphaTrend[1])
        for (int i = 0; i < c.Count; i++)
        {
            if (double.IsNaN(atr[i])) { prev = 0; continue; }   // Pine: değer na, sonraki mumda nz() → 0
            double upT = (double)c[i].Low - atr[i] * coeff;
            double downT = (double)c[i].High + atr[i] * coeff;
            bool up = valid[i] && bull[i];                        // Pine: na >= 50 → false
            double v = up ? (upT < prev ? prev : upT) : (downT > prev ? prev : downT);
            prev = v;
            if (v != 0) r[i] = v;
        }
        return r;
    }

    /// <summary>True range; ilk mum (önceki kapanış yok) NaN.</summary>
    private static double[] TrueRangeNaN(IReadOnlyList<Candle> c)
    {
        var tr = TrueRange(c);
        if (tr.Length > 0) tr[0] = double.NaN;
        return tr;
    }

    /// <summary>Stochastic %K (yumuşatmasız), 0-100. Aralık sıfırsa 50.</summary>
    private static double[] StochK(IReadOnlyList<Candle> c, int p)
    {
        var k = NanArray(c.Count);
        var hh = RollingExtreme(c, p, max: true);
        var ll = RollingExtreme(c, p, max: false);
        for (int i = p - 1; i < c.Count; i++)
            k[i] = hh[i] == ll[i] ? 50 : ((double)c[i].Close - ll[i]) / (hh[i] - ll[i]) * 100;
        return k;
    }

    /// <summary>Verilen kaynak üzerinde CCI (Pine ta.cci): (src − SMA) / (0,015 × ortalama mutlak sapma).</summary>
    private static double[] CciOf(double[] src, int p)
    {
        var sma = SmaArr(src, p);
        var r = NanArray(src.Length);
        for (int i = p - 1; i < src.Length; i++)
        {
            if (double.IsNaN(sma[i])) continue;
            double md = 0;
            for (int j = i - p + 1; j <= i; j++) md += Math.Abs(src[j] - sma[i]);
            md /= p;
            r[i] = md == 0 ? 0 : (src[i] - sma[i]) / (0.015 * md);
        }
        return r;
    }
}
