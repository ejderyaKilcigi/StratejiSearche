using System.Text.Json;
using System.Text.Json.Serialization;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

/// <summary>
/// Kıvanç Özbilgiç göstergeleri. Referans hesaplar Pine Script kaynağının satır satır çevirisidir (nz() ve 0 başlangıç dahil);
/// kütüphane ısınmayı farklı başlattığı için (VAR, WWMA) karşılaştırma yeterli geçmişten sonraki mumlarda yapılır.
/// </summary>
public class KivancIndicatorTests
{
    private static readonly List<Candle> Data = TestData.RandomWalk(1500, seed: 7);
    private static readonly JsonSerializerOptions StoreOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private static double[] Closes(IReadOnlyList<Candle> c) => c.Select(x => (double)x.Close).ToArray();

    private static void AssertClose(double[] expected, double[] actual, int from, string what, double relTol = 1e-7)
    {
        for (int i = from; i < expected.Length; i++)
        {
            Assert.False(double.IsNaN(actual[i]), $"{what} i={i} NaN");
            double tol = relTol * Math.Max(1, Math.Abs(expected[i]));
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tol, $"{what} i={i}: beklenen {expected[i]}, bulunan {actual[i]}");
        }
    }

    // ------------------------------------------------------------------ Pine referansları

    /// <summary>Pine Var_Func: VAR := nz(valpha*abs(vCMO)*src) + (1-valpha*abs(vCMO))*nz(VAR[1]), 0'dan başlar.</summary>
    private static double[] PineVar(double[] src, int length)
    {
        int n = src.Length;
        var r = new double[n];
        double valpha = 2.0 / (length + 1);
        var vud = new double[n];
        var vdd = new double[n];
        for (int i = 0; i < n; i++)
        {
            vud[i] = i > 0 && src[i] > src[i - 1] ? src[i] - src[i - 1] : 0;
            vdd[i] = i > 0 && src[i] < src[i - 1] ? src[i - 1] - src[i] : 0;
            double cmo = 0;
            if (i >= 8)
            {
                double up = 0, dn = 0;
                for (int j = i - 8; j <= i; j++) { up += vud[j]; dn += vdd[j]; }
                cmo = up + dn == 0 ? 0 : (up - dn) / (up + dn);
            }
            double prev = i > 0 ? r[i - 1] : 0;
            r[i] = valpha * Math.Abs(cmo) * src[i] + (1 - valpha * Math.Abs(cmo)) * prev;
        }
        return r;
    }

    /// <summary>Pine OTT gövdesi; döner: MT (stop), dir ve kaydırılmamış OTT.</summary>
    private static (double[] Mt, double[] Dir, double[] Ott) PineOtt(double[] mavg, double[] fark, double percent)
    {
        int n = mavg.Length;
        var mt = new double[n]; var dirA = new double[n]; var ott = new double[n];
        double lsPrevBar = double.NaN, ssPrevBar = double.NaN;
        int dir = 1;
        for (int i = 0; i < n; i++)
        {
            double longStop = mavg[i] - fark[i];
            double longStopPrev = double.IsNaN(lsPrevBar) ? longStop : lsPrevBar;
            longStop = mavg[i] > longStopPrev ? Math.Max(longStop, longStopPrev) : longStop;
            double shortStop = mavg[i] + fark[i];
            double shortStopPrev = double.IsNaN(ssPrevBar) ? shortStop : ssPrevBar;
            shortStop = mavg[i] < shortStopPrev ? Math.Min(shortStop, shortStopPrev) : shortStop;
            dir = dir == -1 && mavg[i] > shortStopPrev ? 1 : dir == 1 && mavg[i] < longStopPrev ? -1 : dir;
            mt[i] = dir == 1 ? longStop : shortStop;
            dirA[i] = dir;
            ott[i] = mavg[i] > mt[i] ? mt[i] * (200 + percent) / 200 : mt[i] * (200 - percent) / 200;
            lsPrevBar = longStop; ssPrevBar = shortStop;
        }
        return (mt, dirA, ott);
    }

    private static double[] Shift2(double[] v)
    {
        var r = Enumerable.Repeat(double.NaN, v.Length).ToArray();
        for (int i = 2; i < v.Length; i++) r[i] = v[i - 2];
        return r;
    }

    // ------------------------------------------------------------------ OTT

    [Theory]
    [InlineData(2, 1.4)]
    [InlineData(5, 2.0)]
    [InlineData(1, 0.8)]
    public void Ott_with_VAR_matches_pine_after_warmup(int length, double percent)
    {
        var mavg = PineVar(Closes(Data), length);
        var fark = mavg.Select(m => m * percent * 0.01).ToArray();
        var (_, dir, ott) = PineOtt(mavg, fark, percent);

        var o = Operand.Of(IndicatorKind.Ott, length, percent, (int)MaType.Var);
        AssertClose(Shift2(ott), IndicatorLibrary.Compute(o, Data), 1000, "OTT");
        AssertClose(mavg, IndicatorLibrary.Compute(o.WithOutput(1), Data), 1000, "OTT destek");
        AssertClose(dir, IndicatorLibrary.Compute(o.WithOutput(2), Data), 1000, "OTT yön");
    }

    [Fact]
    public void Ott_first_two_bars_after_warmup_are_shifted_by_two()
    {
        var o = Operand.WithDefaults(IndicatorKind.Ott);
        var ott = IndicatorLibrary.Compute(o, Data);
        var most = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Most, o.P1, o.P2, o.P3), Data);   // aynı MA → MT
        var mavg = IndicatorLibrary.Compute(o.WithOutput(1), Data);
        for (int i = 50; i < Data.Count; i++)
        {
            double mt = most[i - 2];
            double expected = mavg[i - 2] > mt ? mt * (200 + o.P2) / 200 : mt * (200 - o.P2) / 200;
            Assert.Equal(expected, ott[i], 9);
        }
    }

    [Theory]
    [InlineData(MaType.Sma, IndicatorKind.Sma)]
    [InlineData(MaType.Ema, IndicatorKind.Ema)]
    [InlineData(MaType.Wma, IndicatorKind.Wma)]
    public void Kivanc_ma_types_equal_the_standard_averages(MaType type, IndicatorKind std)
    {
        var expected = IndicatorLibrary.Compute(Operand.Of(std, 14), Data);
        var actual = IndicatorLibrary.KivancMa(Closes(Data), 14, type);
        for (int i = 0; i < Data.Count; i++)
        {
            if (double.IsNaN(expected[i])) { Assert.True(double.IsNaN(actual[i])); continue; }
            Assert.Equal(expected[i], actual[i], 9);
        }
    }

    [Fact]
    public void Tsf_extrapolates_a_straight_line_one_bar_ahead_and_tma_zlema_keep_constants()
    {
        var line = Enumerable.Range(0, 60).Select(i => 100.0 + 2 * i).ToArray();
        var tsf = IndicatorLibrary.KivancMa(line, 10, MaType.Tsf);
        for (int i = 9; i < line.Length; i++) Assert.Equal(line[i] + 2, tsf[i], 9);

        var flat = Enumerable.Repeat(50.0, 80).ToArray();
        foreach (var t in Enum.GetValues<MaType>())
        {
            var ma = IndicatorLibrary.KivancMa(flat, 7, t);
            Assert.Equal(50.0, ma[^1], 9);
        }
    }

    [Fact]
    public void All_ma_types_produce_values_for_ott_most_and_pmax()
    {
        foreach (var t in Enum.GetValues<MaType>())
            foreach (var kind in new[] { IndicatorKind.Ott, IndicatorKind.Most, IndicatorKind.PMax })
            {
                var o = Operand.WithDefaults(kind);
                o.SetParam(kind == IndicatorKind.PMax ? 3 : 2, (int)t);
                var v = IndicatorLibrary.Compute(o, Data);
                Assert.True(v.Skip(300).All(double.IsFinite), $"{kind} {t}");
            }
    }

    // ------------------------------------------------------------------ TOTT / SOTT / MOST / PMax

    [Fact]
    public void Tott_bands_are_ott_times_one_plus_minus_coefficient()
    {
        var tott = Operand.Of(IndicatorKind.Tott, 40, 1, 0.001, p4: (int)MaType.Var);
        var ott = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Ott, 40, 1, (int)MaType.Var), Data);
        var up = IndicatorLibrary.Compute(tott, Data);
        var dn = IndicatorLibrary.Compute(tott.WithOutput(1), Data);
        for (int i = 100; i < Data.Count; i++)
        {
            Assert.Equal(ott[i] * 1.001, up[i], 9);
            Assert.Equal(ott[i] * 0.999, dn[i], 9);
            Assert.True(up[i] > dn[i]);
        }
    }

    [Fact]
    public void Sott_matches_pine_after_warmup()
    {
        var data = TestData.RandomWalk(3000, seed: 3);
        int periodK = 100, smoothK = 30, length = 2;
        double percent = 0.5;

        var stoch = new double[data.Count];
        for (int i = 0; i < data.Count; i++)
        {
            if (i < periodK - 1) { stoch[i] = 50; continue; }   // ısınma: referans da 0 başlangıçla yakınsar
            double hh = double.MinValue, ll = double.MaxValue;
            for (int j = i - periodK + 1; j <= i; j++) { hh = Math.Max(hh, (double)data[j].High); ll = Math.Min(ll, (double)data[j].Low); }
            stoch[i] = 100 * ((double)data[i].Close - ll) / (hh - ll);
        }
        var src = PineVar(stoch, smoothK).Select(k => k + 1000).ToArray();
        var mavg = PineVar(src, length);
        var (_, _, ott) = PineOtt(mavg, mavg.Select(m => m * percent * 0.01).ToArray(), percent);

        var o = Operand.Of(IndicatorKind.Sott, periodK, smoothK, length, p4: percent);
        AssertClose(src, IndicatorLibrary.Compute(o, data), 2000, "SOTT %K", 1e-6);
        AssertClose(Shift2(ott), IndicatorLibrary.Compute(o.WithOutput(1), data), 2000, "SOTT OTT", 1e-6);
    }

    [Fact]
    public void Most_with_ema_matches_pine()
    {
        var o = Operand.WithDefaults(IndicatorKind.Most);   // 3, %2, EMA
        var exMov = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Ema, 3), Data);
        var fark = exMov.Select(m => m * 2 * 0.01).ToArray();
        var (mt, dir, _) = PineOtt(exMov.Select(x => double.IsNaN(x) ? 0 : x).ToArray(), fark.Select(x => double.IsNaN(x) ? 0 : x).ToArray(), 2);
        AssertClose(mt, IndicatorLibrary.Compute(o, Data), 100, "MOST");
        AssertClose(dir, IndicatorLibrary.Compute(o.WithOutput(2), Data), 100, "MOST yön");
        AssertClose(exMov.Skip(100).ToArray(), IndicatorLibrary.Compute(o.WithOutput(1), Data).Skip(100).ToArray(), 0, "MOST ExMov");
    }

    [Fact]
    public void PMax_matches_pine_with_hl2_ema_and_wilder_atr()
    {
        var o = Operand.WithDefaults(IndicatorKind.PMax);   // ATR 10, ×3, EMA 10
        Assert.Equal((double)MaType.Ema, o.P4);
        var hl2 = Data.Select(x => ((double)x.High + (double)x.Low) / 2).ToArray();
        var mavg = new double[hl2.Length];
        double k = 2.0 / 11;
        mavg[9] = hl2.Take(10).Average();
        for (int i = 10; i < hl2.Length; i++) mavg[i] = hl2[i] * k + mavg[i - 1] * (1 - k);
        var atr = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Atr, 10), Data);
        var fark = atr.Select(a => double.IsNaN(a) ? 0 : 3 * a).ToArray();
        var (pmax, dir, _) = PineOtt(mavg, fark, 0);

        AssertClose(pmax, IndicatorLibrary.Compute(o, Data), 100, "PMax");
        AssertClose(dir, IndicatorLibrary.Compute(o.WithOutput(2), Data), 100, "PMax yön");
        AssertClose(mavg, IndicatorLibrary.Compute(o.WithOutput(1), Data), 100, "PMax MAvg");
    }

    [Fact]
    public void PMax_and_most_stops_only_move_in_trend_direction()
    {
        foreach (var o in new[] { Operand.WithDefaults(IndicatorKind.PMax), Operand.WithDefaults(IndicatorKind.Most) })
        {
            var line = IndicatorLibrary.Compute(o, Data);
            var dir = IndicatorLibrary.Compute(o.WithOutput(2), Data);
            for (int i = 30; i < Data.Count; i++)
            {
                if (dir[i] != dir[i - 1]) continue;
                if (dir[i] == 1) Assert.True(line[i] >= line[i - 1] - 1e-9, $"{o.Kind} long stop geriledi i={i}");
                else Assert.True(line[i] <= line[i - 1] + 1e-9, $"{o.Kind} short stop geriledi i={i}");
            }
        }
    }

    // ------------------------------------------------------------------ AlphaTrend / Trend Magic

    private static double[] PineRatchet(IReadOnlyList<Candle> c, double[] atr, double coeff, double[] osc, double level)
    {
        var r = new double[c.Count];
        double prev = 0;
        for (int i = 0; i < c.Count; i++)
        {
            if (double.IsNaN(atr[i])) { r[i] = double.NaN; prev = 0; continue; }
            double upT = (double)c[i].Low - atr[i] * coeff, downT = (double)c[i].High + atr[i] * coeff;
            bool bull = !double.IsNaN(osc[i]) && osc[i] >= level;
            r[i] = bull ? (upT < prev ? prev : upT) : (downT > prev ? prev : downT);
            prev = r[i];
        }
        return r;
    }

    private static double[] SmaTr(IReadOnlyList<Candle> c, int p)
    {
        var tr = new double[c.Count];
        for (int i = 1; i < c.Count; i++)
        {
            double h = (double)c[i].High, l = (double)c[i].Low, pc = (double)c[i - 1].Close;
            tr[i] = Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
        }
        var r = Enumerable.Repeat(double.NaN, c.Count).ToArray();
        for (int i = p; i < c.Count; i++) r[i] = tr.Skip(i - p + 1).Take(p).Average();
        return r;
    }

    [Theory]
    [InlineData(1.0, 14, 1)]
    [InlineData(1.0, 14, 0)]
    [InlineData(2.5, 7, 1)]
    public void AlphaTrend_matches_pine(double coeff, int period, int useMfi)
    {
        var osc = IndicatorLibrary.Compute(Operand.Of(useMfi == 1 ? IndicatorKind.Mfi : IndicatorKind.Rsi, period), Data);
        var expected = PineRatchet(Data, SmaTr(Data, period), coeff, osc, 50);
        var o = Operand.Of(IndicatorKind.AlphaTrend, coeff, period, useMfi);
        var at = IndicatorLibrary.Compute(o, Data);
        var at2 = IndicatorLibrary.Compute(o.WithOutput(1), Data);

        int firstNonZero = Array.FindIndex(expected, v => !double.IsNaN(v) && v != 0);
        Assert.True(firstNonZero > 0 && firstNonZero < 100);
        AssertClose(expected, at, firstNonZero, "AlphaTrend", 1e-9);
        AssertClose(Shift2(at), at2, firstNonZero + 2, "AlphaTrend[2]", 1e-9);
        for (int i = 0; i < firstNonZero; i++) Assert.True(double.IsNaN(at[i]), "Pine'ın 0 çizdiği ısınma NaN olmalı");
    }

    [Fact]
    public void TrendMagic_matches_pine_with_cci_on_close()
    {
        var close = Closes(Data);
        int p = 20;
        var cci = Enumerable.Repeat(double.NaN, close.Length).ToArray();
        for (int i = p - 1; i < close.Length; i++)
        {
            double mean = close.Skip(i - p + 1).Take(p).Average();
            double dev = close.Skip(i - p + 1).Take(p).Select(x => Math.Abs(x - mean)).Average();
            cci[i] = dev == 0 ? 0 : (close[i] - mean) / (0.015 * dev);
        }
        var expected = PineRatchet(Data, SmaTr(Data, 5), 1, cci, 0);
        var o = Operand.WithDefaults(IndicatorKind.TrendMagic);   // CCI 20, ×1, ATR 5
        var tm = IndicatorLibrary.Compute(o, Data);
        var dir = IndicatorLibrary.Compute(o.WithOutput(1), Data);
        int start = Array.FindIndex(expected, v => !double.IsNaN(v) && v != 0);
        AssertClose(expected, tm, start, "Trend Magic", 1e-9);
        for (int i = start; i < Data.Count; i++) Assert.Equal(cci[i] >= 0 ? 1 : -1, dir[i]);
    }

    // ------------------------------------------------------------------ T3 / MavilimW

    [Fact]
    public void TillsonT3_with_zero_volume_factor_is_triple_ema_of_weighted_close()
    {
        var src = Data.Select(x => ((double)x.High + (double)x.Low + 2 * (double)x.Close) / 4).ToArray();
        double[] Ema(double[] v, int p)
        {
            var r = Enumerable.Repeat(double.NaN, v.Length).ToArray();
            int s = Array.FindIndex(v, x => !double.IsNaN(x));
            double prev = v.Skip(s).Take(p).Average();
            r[s + p - 1] = prev;
            for (int i = s + p; i < v.Length; i++) r[i] = prev = v[i] * 2.0 / (p + 1) + prev * (1 - 2.0 / (p + 1));
            return r;
        }
        var e3 = Ema(Ema(Ema(src, 8), 8), 8);
        var t3 = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.TillsonT3, 8, 0), Data);
        AssertClose(e3, t3, 50, "T3(a=0)", 1e-9);

        var def = IndicatorLibrary.Compute(Operand.WithDefaults(IndicatorKind.TillsonT3), Data);
        Assert.True(def.Skip(60).All(double.IsFinite));
        Assert.True(double.IsNaN(def[30]));   // 6 EMA zinciri ısınması: 6 × (8 − 1) = 42 mum
    }

    [Fact]
    public void MavilimW_is_the_nested_wma_chain()
    {
        // fmal=3, smal=5 → 3, 5, 8, 13, 21, 34
        Operand W(int p) => Operand.Of(IndicatorKind.Wma, p);
        var close = Closes(Data);
        double[] Wma(double[] v, int p)
        {
            var r = Enumerable.Repeat(double.NaN, v.Length).ToArray();
            for (int i = p - 1; i < v.Length; i++)
            {
                double s = 0;
                for (int k = 0; k < p; k++) s += v[i - k] * (p - k);
                r[i] = s / (p * (p + 1) / 2.0);
            }
            return r;
        }
        var expected = Wma(Wma(Wma(Wma(Wma(Wma(close, 3), 5), 8), 13), 21), 34);
        var actual = IndicatorLibrary.Compute(Operand.WithDefaults(IndicatorKind.MavilimW), Data);
        int first = Array.FindIndex(expected, v => !double.IsNaN(v));
        Assert.Equal(3 + 5 + 8 + 13 + 21 + 34 - 6, first);
        AssertClose(expected, actual, first, "MavilimW", 1e-9);
        Assert.Equal(IndicatorLibrary.Compute(W(3), Data)[100], Wma(close, 3)[100], 9);
    }

    // ------------------------------------------------------------------ model, strateji, tarama

    [Fact]
    public void Catalog_lists_every_kivanc_indicator_with_valid_defaults()
    {
        var kinds = new[] { IndicatorKind.Ott, IndicatorKind.Tott, IndicatorKind.Sott, IndicatorKind.Most, IndicatorKind.PMax,
                            IndicatorKind.AlphaTrend, IndicatorKind.TrendMagic, IndicatorKind.TillsonT3, IndicatorKind.MavilimW };
        foreach (var k in kinds)
        {
            var info = IndicatorCatalog.Get(k);
            Assert.InRange(info.Params.Length, 1, 4);
            foreach (var p in info.Params) Assert.InRange(p.Default, p.Min, p.Max);
        }
        Assert.Equal("PMax (Profit Maximizer)(10,3,10,EMA) PMax", Operand.WithDefaults(IndicatorKind.PMax).Describe());
        Assert.Equal("OTT (Optimized Trend Tracker)(2,1.4,VAR) OTT", Operand.WithDefaults(IndicatorKind.Ott).Describe());
    }

    [Fact]
    public void Fourth_parameter_round_trips_and_old_json_loads_with_zero()
    {
        var o = Operand.Of(IndicatorKind.PMax, 10, 3, 10, output: 1, p4: (int)MaType.Var);
        var back = JsonSerializer.Deserialize<Operand>(JsonSerializer.Serialize(o, StoreOptions), StoreOptions)!;
        Assert.Equal(o.Key(), back.Key());
        Assert.Equal((double)MaType.Var, back.P4);
        Assert.NotEqual(o.Key(), Operand.Of(IndicatorKind.PMax, 10, 3, 10, output: 1, p4: (int)MaType.Ema).Key());

        // P4'ten önceki kayıtlar: anahtar biçimi değişmez (önbellek/karşılaştırmalar aynı kalır)
        var old = JsonSerializer.Deserialize<Operand>("""{ "Kind": "Ema", "P1": 20, "P2": 0, "P3": 0, "Output": 0 }""", StoreOptions)!;
        Assert.Equal(0, old.P4);
        Assert.Equal("Ema|20|0|0|0", old.Key());

        // büyük zaman dilimi kopyası 4. parametreyi korur
        Assert.Equal((double)MaType.Var, o.OnTimeframe("4h").WithoutTimeframe().P4);
    }

    [Fact]
    public void Kivanc_sample_strategy_trades_and_survives_json()
    {
        var def = StrategyStore.KivancSample();
        var back = JsonSerializer.Deserialize<StrategyDefinition>(JsonSerializer.Serialize(def, StoreOptions), StoreOptions)!;
        var t1 = new RuleBasedStrategy(def).GenerateTargets(Data);
        var t2 = new RuleBasedStrategy(back).GenerateTargets(Data);
        Assert.Equal(t1, t2);
        Assert.Contains(1, t1);
        Assert.Contains(-1, t1);
    }

    [Fact]
    public void Kivanc_indicators_work_inside_if_else_branches()
    {
        // EĞER AlphaTrend > AlphaTrend[2] (yükseliş) İSE long, DEĞİLSE short
        var at = Operand.WithDefaults(IndicatorKind.AlphaTrend);
        var def = new StrategyDefinition
        {
            ShortEntry = new RuleGroup { Conditions = { new Condition { Left = Operand.Price(), Op = Comparator.Above, Right = Operand.Const(0) } } },
            Branches =
            {
                new StrategyBranch
                {
                    Name = "AlphaTrend yükseliş",
                    When = new RuleGroup { Conditions = { new Condition { Left = at, Op = Comparator.Above, Right = at.WithOutput(1) } } },
                    LongEntry = new RuleGroup { Conditions = { new Condition { Left = Operand.Price(), Op = Comparator.Above, Right = Operand.Const(0) } } },
                }
            }
        };
        var targets = new RuleBasedStrategy(def).GenerateTargets(Data);
        var a = IndicatorLibrary.Compute(at, Data);
        var a2 = IndicatorLibrary.Compute(at.WithOutput(1), Data);
        int checkedBars = 0;
        for (int i = 200; i < Data.Count; i++)
        {
            if (a[i] > a2[i] && targets[i - 1] != 1) { Assert.Equal(1, targets[i]); checkedBars++; }
        }
        Assert.True(checkedBars > 0);
        Assert.Contains(-1, targets);
    }

    [Fact]
    public void Sweep_exposes_all_four_pmax_params_and_ma_type_as_choice()
    {
        var pmax = Operand.WithDefaults(IndicatorKind.PMax);
        var def = new StrategyDefinition
        {
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = pmax.WithOutput(1), Op = Comparator.CrossesAbove, Right = pmax } } }
        };
        var slots = ParameterSweep.GetSlots(def).Where(s => !s.IsStopLoss && !s.IsTrailing).ToList();
        // Sol (MAvg) ve sağ (PMax) aynı parametreleri paylaşmıyor: anahtarda çıktı yok, aynı değerler tek slotta birleşir
        Assert.Equal(4, slots.Count);
        var maSlot = slots.Single(s => s.Choices != null);
        Assert.Contains("1=EMA", maSlot.Label);
        Assert.Equal(0, maSlot.Min);
        Assert.Equal(7, maSlot.Max);

        var ranges = slots.Select(s => new SweepRange { Slot = s, From = s.Current, To = s.Current, Step = 1 }).ToList();
        var values = slots.Select(s => s == maSlot ? (double)MaType.Var : s.Current).ToArray();
        var built = ParameterSweep.BuildStrategy(def, ranges, values, out _);
        var cond = built.LongEntry.Conditions[0];
        Assert.Equal((double)MaType.Var, cond.Left.P4);
        Assert.Equal((double)MaType.Var, cond.Right.P4);
        Assert.Equal((double)MaType.Ema, def.LongEntry.Conditions[0].Left.P4);   // orijinal değişmez
    }

    [Fact]
    public void Higher_timeframe_kivanc_indicator_uses_only_closed_candles()
    {
        var o = Operand.WithDefaults(IndicatorKind.Ott).OnTimeframe("4h");
        var full = IndicatorLibrary.Compute(o, Data);
        var prefix = IndicatorLibrary.Compute(o, Data.Take(1001).ToList());
        for (int i = 0; i <= 1000; i++)
        {
            if (double.IsNaN(prefix[i])) { Assert.True(double.IsNaN(full[i])); continue; }
            Assert.Equal(prefix[i], full[i], 9);
        }
        Assert.Contains(full, double.IsFinite);
    }
}
