using System.Globalization;

namespace StratejiSearche.Core;

public enum IndicatorKind
{
    Price, Constant, Volume, Sma, Ema, Rsi, Macd, Bollinger, Atr, Stochastic,
    // Sona eklenir: kayıtlı stratejiler (JSON) ad ile saklandığı için sıra önemli değil ama değerler sabit kalsın
    Wma, Vwap, Supertrend, ParabolicSar, Ichimoku, Donchian, Adx, Cci, WilliamsR, Mfi, Obv, Roc,
    // Kıvanç Özbilgiç'in TradingView'de yayımladığı göstergeler (bir kısmı Anıl Özekşi'nin)
    Ott, Tott, Sott, Most, PMax, AlphaTrend, TrendMagic, TillsonT3, MavilimW,
    // Kullanıcının Pine Script göstergesi (adı Operand.Script'te)
    Pine,
    // TradingView'de yaygın kullanılan ek göstergeler (PopularIndicators.cs)
    Hma, Dema, Tema, Vwma, Kama, Alma, Keltner, Chandelier, Alligator, PivotPoints,
    StochRsi, Awesome, Aroon, Cmf, Trix, Tsi, UltimateOsc, WaveTrend, SqueezeMomentum, Vortex
}

public enum Comparator { CrossesAbove, CrossesBelow, Above, Below, EqualTo }

/// <param name="Step">Editördeki artış miktarı (0 = tam sayıda 1, ondalıkta 0.1).</param>
/// <param name="Choices">Doluysa parametre bir seçimdir: değer seçeneğin sırasıdır (0, 1, 2...). Editörde açılır liste olarak gösterilir.</param>
public record ParamInfo(string Name, double Default, double Min, double Max, bool Integer = true, double Step = 0, string[]? Choices = null)
{
    /// <summary>Seçim parametresinde değerin adı (ör. 4 → "VAR"), değilse sayı.</summary>
    public string Format(double v, IFormatProvider inv)
    {
        int i = (int)Math.Round(v);
        return Choices != null && i >= 0 && i < Choices.Length ? Choices[i] : v.ToString("0.####", inv);
    }
}

public record IndicatorInfo(IndicatorKind Kind, string Name, ParamInfo[] Params, string[] Outputs);

public static class IndicatorCatalog
{
    private static readonly ParamInfo[] None = Array.Empty<ParamInfo>();

    /// <summary>Kıvanç Özbilgiç'in OTT/MOST/PMax göstergelerindeki hareketli ortalama tipleri (sıra <see cref="MaType"/> ile aynı).</summary>
    public static readonly string[] MaTypes = { "SMA", "EMA", "WMA", "TMA", "VAR", "WWMA", "ZLEMA", "TSF" };

    private static ParamInfo MaParam(MaType def) => new("MA tipi", (int)def, 0, MaTypes.Length - 1, true, 1, MaTypes);

    public static readonly IndicatorInfo[] All =
    {
        new(IndicatorKind.Price, "Fiyat", None, new[] { "Kapanış", "Açılış", "Yüksek", "Düşük" }),
        new(IndicatorKind.Constant, "Sabit değer", new[] { new ParamInfo("Değer", 0, -1_000_000_000, 1_000_000_000, false) }, new[] { "Değer" }),
        new(IndicatorKind.Volume, "Hacim", None, new[] { "Hacim" }),
        new(IndicatorKind.Sma, "SMA", new[] { new ParamInfo("Periyot", 20, 1, 1000) }, new[] { "SMA" }),
        new(IndicatorKind.Ema, "EMA", new[] { new ParamInfo("Periyot", 20, 1, 1000) }, new[] { "EMA" }),
        new(IndicatorKind.Rsi, "RSI", new[] { new ParamInfo("Periyot", 14, 2, 200) }, new[] { "RSI" }),
        new(IndicatorKind.Macd, "MACD",
            new[] { new ParamInfo("Hızlı", 12, 2, 200), new ParamInfo("Yavaş", 26, 3, 400), new ParamInfo("Sinyal", 9, 1, 200) },
            new[] { "MACD çizgisi", "Sinyal", "Histogram" }),
        new(IndicatorKind.Bollinger, "Bollinger",
            new[] { new ParamInfo("Periyot", 20, 2, 500), new ParamInfo("Sapma çarpanı", 2, 0.1, 10, false) },
            new[] { "Üst bant", "Orta bant", "Alt bant" }),
        new(IndicatorKind.Atr, "ATR", new[] { new ParamInfo("Periyot", 14, 1, 200) }, new[] { "ATR" }),
        new(IndicatorKind.Stochastic, "Stochastic",
            new[] { new ParamInfo("%K periyot", 14, 1, 200), new ParamInfo("%D periyot", 3, 1, 50) },
            new[] { "%K", "%D" }),

        // ---- fiyat üstü (overlay)
        new(IndicatorKind.Wma, "WMA", new[] { new ParamInfo("Periyot", 20, 1, 1000) }, new[] { "WMA" }),
        new(IndicatorKind.Vwap, "VWAP (günlük)", None, new[] { "VWAP" }),
        new(IndicatorKind.Supertrend, "Supertrend",
            new[] { new ParamInfo("ATR periyot", 10, 1, 200), new ParamInfo("Çarpan", 3, 0.1, 20, false) },
            new[] { "Supertrend çizgisi", "Yön (1 = yükseliş, -1 = düşüş)" }),
        new(IndicatorKind.ParabolicSar, "Parabolic SAR",
            new[] { new ParamInfo("Adım", 0.02, 0.001, 1, false, 0.01), new ParamInfo("Maksimum", 0.2, 0.01, 1, false, 0.01) },
            new[] { "SAR" }),
        new(IndicatorKind.Ichimoku, "Ichimoku",
            new[] { new ParamInfo("Tenkan", 9, 1, 200), new ParamInfo("Kijun (ve kaydırma)", 26, 1, 400), new ParamInfo("Senkou B", 52, 1, 600) },
            new[] { "Tenkan-sen", "Kijun-sen", "Senkou Span A", "Senkou Span B" }),
        new(IndicatorKind.Donchian, "Donchian (önceki N mum)", new[] { new ParamInfo("Periyot", 20, 1, 1000) },
            new[] { "Üst", "Orta", "Alt" }),
        new(IndicatorKind.Hma, "HMA (Hull)", new[] { new ParamInfo("Periyot", 9, 1, 1000) }, new[] { "HMA" }),
        new(IndicatorKind.Dema, "DEMA (çift EMA)", new[] { new ParamInfo("Periyot", 20, 1, 1000) }, new[] { "DEMA" }),
        new(IndicatorKind.Tema, "TEMA (üçlü EMA)", new[] { new ParamInfo("Periyot", 20, 1, 1000) }, new[] { "TEMA" }),
        new(IndicatorKind.Vwma, "VWMA (hacim ağırlıklı)", new[] { new ParamInfo("Periyot", 20, 1, 1000) }, new[] { "VWMA" }),
        new(IndicatorKind.Kama, "KAMA (Kaufman)",
            new[] { new ParamInfo("Periyot", 10, 1, 500), new ParamInfo("Hızlı", 2, 1, 200), new ParamInfo("Yavaş", 30, 1, 500) },
            new[] { "KAMA" }),
        new(IndicatorKind.Alma, "ALMA (Arnaud Legoux)",
            new[] { new ParamInfo("Periyot", 9, 1, 500), new ParamInfo("Kayma", 0.85, 0, 1, false, 0.05), new ParamInfo("Sigma", 6, 0.1, 50, false, 0.5) },
            new[] { "ALMA" }),
        new(IndicatorKind.Keltner, "Keltner Kanalı",
            new[] { new ParamInfo("EMA periyot", 20, 1, 500), new ParamInfo("ATR çarpanı", 2, 0.1, 20, false, 0.1), new ParamInfo("ATR periyot", 10, 1, 500) },
            new[] { "Üst kanal", "Orta (EMA)", "Alt kanal" }),
        new(IndicatorKind.Chandelier, "Chandelier Exit",
            new[] { new ParamInfo("Periyot", 22, 1, 500), new ParamInfo("ATR çarpanı", 3, 0.1, 20, false, 0.1),
                    new ParamInfo("Tepe / dip", 0, 0, 1, true, 1, new[] { "Kapanış", "Yüksek-düşük" }) },
            new[] { "Stop çizgisi", "Yön (1 = yükseliş, -1 = düşüş)" }),
        new(IndicatorKind.Alligator, "Alligator (Williams)",
            new[] { new ParamInfo("Çene periyot", 13, 1, 500), new ParamInfo("Dişler periyot", 8, 1, 500), new ParamInfo("Dudaklar periyot", 5, 1, 500) },
            new[] { "Çene", "Dişler", "Dudaklar" }),
        new(IndicatorKind.PivotPoints, "Pivot Noktaları",
            new[] { new ParamInfo("Dönem", 0, 0, 2, true, 1, new[] { "Günlük", "Haftalık", "Aylık" }) },
            new[] { "Pivot (P)", "Direnç 1 (R1)", "Destek 1 (S1)", "Direnç 2 (R2)", "Destek 2 (S2)" }),

        // ---- osilatörler (alt panel)
        new(IndicatorKind.Adx, "ADX / DMI", new[] { new ParamInfo("Periyot", 14, 2, 200) }, new[] { "ADX", "+DI", "-DI" }),
        new(IndicatorKind.Cci, "CCI", new[] { new ParamInfo("Periyot", 20, 2, 500) }, new[] { "CCI" }),
        new(IndicatorKind.WilliamsR, "Williams %R", new[] { new ParamInfo("Periyot", 14, 1, 500) }, new[] { "%R" }),
        new(IndicatorKind.Mfi, "MFI", new[] { new ParamInfo("Periyot", 14, 2, 500) }, new[] { "MFI" }),
        new(IndicatorKind.Obv, "OBV", None, new[] { "OBV" }),
        new(IndicatorKind.Roc, "ROC (% değişim)", new[] { new ParamInfo("Periyot", 12, 1, 1000) }, new[] { "ROC" }),
        new(IndicatorKind.StochRsi, "Stochastic RSI",
            new[] { new ParamInfo("RSI periyot", 14, 2, 200), new ParamInfo("Stochastic periyot", 14, 1, 200),
                    new ParamInfo("%K yumuşatma", 3, 1, 50), new ParamInfo("%D periyot", 3, 1, 50) },
            new[] { "%K", "%D" }),
        new(IndicatorKind.Awesome, "Awesome Oscillator (AO)",
            new[] { new ParamInfo("Hızlı", 5, 1, 200), new ParamInfo("Yavaş", 34, 2, 500) }, new[] { "AO" }),
        new(IndicatorKind.Aroon, "Aroon", new[] { new ParamInfo("Periyot", 14, 1, 500) }, new[] { "Aroon yukarı", "Aroon aşağı" }),
        new(IndicatorKind.Cmf, "CMF (Chaikin para akışı)", new[] { new ParamInfo("Periyot", 20, 1, 500) }, new[] { "CMF" }),
        new(IndicatorKind.Trix, "TRIX",
            new[] { new ParamInfo("Periyot", 18, 1, 200), new ParamInfo("Sinyal", 9, 1, 200) }, new[] { "TRIX", "Sinyal" }),
        new(IndicatorKind.Tsi, "TSI (True Strength)",
            new[] { new ParamInfo("Uzun", 25, 1, 200), new ParamInfo("Kısa", 13, 1, 200), new ParamInfo("Sinyal", 13, 1, 200) },
            new[] { "TSI", "Sinyal" }),
        new(IndicatorKind.UltimateOsc, "Ultimate Oscillator",
            new[] { new ParamInfo("Kısa", 7, 1, 200), new ParamInfo("Orta", 14, 1, 300), new ParamInfo("Uzun", 28, 1, 500) },
            new[] { "UO" }),
        new(IndicatorKind.WaveTrend, "WaveTrend (LazyBear)",
            new[] { new ParamInfo("Kanal periyot", 10, 1, 200), new ParamInfo("Ortalama periyot", 21, 1, 300), new ParamInfo("Sinyal", 4, 1, 100) },
            new[] { "WT1", "WT2 (sinyal)" }),
        new(IndicatorKind.SqueezeMomentum, "Squeeze Momentum",
            new[] { new ParamInfo("Bollinger periyot", 20, 2, 500), new ParamInfo("Bollinger çarpanı", 2, 0.1, 10, false, 0.1),
                    new ParamInfo("Keltner periyot", 20, 2, 500), new ParamInfo("Keltner çarpanı", 1.5, 0.1, 10, false, 0.1) },
            new[] { "Momentum", "Sıkışma (1 = var, 0 = yok)" }),
        new(IndicatorKind.Vortex, "Vortex (VI)", new[] { new ParamInfo("Periyot", 14, 1, 500) }, new[] { "VI+", "VI-" }),

        // ---- Kıvanç Özbilgiç (TradingView) göstergeleri
        new(IndicatorKind.Ott, "OTT (Optimized Trend Tracker)",
            new[] { new ParamInfo("OTT periyot", 2, 1, 500), new ParamInfo("OTT yüzde", 1.4, 0, 50, false, 0.1), MaParam(MaType.Var) },
            new[] { "OTT", "Destek çizgisi (MAvg)", "Yön (1 = yükseliş, -1 = düşüş)" }),
        new(IndicatorKind.Tott, "TOTT (Twin OTT)",
            new[] { new ParamInfo("OTT periyot", 40, 1, 500), new ParamInfo("OTT yüzde", 1, 0, 50, false, 0.1),
                    new ParamInfo("Bant katsayısı", 0.001, 0, 0.5, false, 0.001), MaParam(MaType.Var) },
            new[] { "OTT üst", "OTT alt", "Destek çizgisi (MAvg)" }),
        new(IndicatorKind.Sott, "SOTT (Stochastic OTT)",
            new[] { new ParamInfo("%K periyot", 500, 2, 2000), new ParamInfo("%K yumuşatma (VAR)", 200, 1, 1000),
                    new ParamInfo("OTT periyot", 2, 1, 500), new ParamInfo("OTT yüzde", 0.5, 0, 50, false, 0.1) },
            new[] { "%K (+1000)", "OTT" }),
        new(IndicatorKind.Most, "MOST (Moving Stop Loss)",
            new[] { new ParamInfo("MA periyot", 3, 1, 500), new ParamInfo("Stop yüzde", 2, 0, 50, false, 0.1), MaParam(MaType.Ema) },
            new[] { "MOST", "Hareketli ortalama (ExMov)", "Yön (1 = yükseliş, -1 = düşüş)" }),
        new(IndicatorKind.PMax, "PMax (Profit Maximizer)",
            new[] { new ParamInfo("ATR periyot", 10, 1, 500), new ParamInfo("ATR çarpanı", 3, 0.1, 20, false, 0.1),
                    new ParamInfo("MA periyot", 10, 1, 500), MaParam(MaType.Ema) },
            new[] { "PMax", "Hareketli ortalama (MAvg)", "Yön (1 = yükseliş, -1 = düşüş)" }),
        new(IndicatorKind.AlphaTrend, "AlphaTrend",
            new[] { new ParamInfo("Çarpan", 1, 0.1, 20, false, 0.1), new ParamInfo("Periyot", 14, 1, 500),
                    new ParamInfo("Hesaplama", 1, 0, 1, true, 1, new[] { "RSI (hacimsiz)", "MFI (hacimli)" }) },
            new[] { "AlphaTrend", "AlphaTrend 2 mum önce (sinyal)" }),
        new(IndicatorKind.TrendMagic, "Trend Magic",
            new[] { new ParamInfo("CCI periyot", 20, 2, 500), new ParamInfo("ATR çarpanı", 1, 0.1, 20, false, 0.1), new ParamInfo("ATR periyot", 5, 1, 500) },
            new[] { "Trend Magic", "Yön (1 = CCI ≥ 0, -1 = CCI < 0)" }),
        new(IndicatorKind.TillsonT3, "Tillson T3",
            new[] { new ParamInfo("Periyot", 8, 1, 500), new ParamInfo("Hacim faktörü", 0.7, 0, 2, false, 0.1) },
            new[] { "T3" }),
        new(IndicatorKind.MavilimW, "MavilimW",
            new[] { new ParamInfo("1. periyot", 3, 1, 100), new ParamInfo("2. periyot", 5, 1, 100) },
            new[] { "MavilimW" }),
    };

    /// <summary>Pine Script göstergelerinin genel kaydı; gerçek parametre ve çıktılar için <see cref="For"/> kullanın.</summary>
    private static readonly IndicatorInfo PineGeneric = new(IndicatorKind.Pine, "Pine Script göstergesi", None, new[] { "Çıktı" });

    public static IndicatorInfo Get(IndicatorKind k) => k == IndicatorKind.Pine ? PineGeneric : All.First(x => x.Kind == k);

    /// <summary>Operandın gösterge bilgisi: Pine göstergelerinde script'in girdileri ve çıktıları, diğerlerinde katalog kaydı.</summary>
    public static IndicatorInfo For(Operand o) => o.Kind == IndicatorKind.Pine ? PineLibrary.InfoFor(o.Script) : Get(o.Kind);

    public static readonly (Comparator Op, string Text)[] Comparators =
    {
        (Comparator.CrossesAbove, "aşağıdan yukarı keser"),
        (Comparator.CrossesBelow, "yukarıdan aşağı keser"),
        (Comparator.Above, "büyüktür"),
        (Comparator.Below, "küçüktür"),
        (Comparator.EqualTo, "eşittir (±tolerans)"),
    };
}

/// <summary>Kıvanç Özbilgiç göstergelerindeki hareketli ortalama tipi. Değerler kayıtlarda sayı olarak saklanır; değiştirmeyin.</summary>
public enum MaType { Sma = 0, Ema = 1, Wma = 2, Tma = 3, Var = 4, Wwma = 5, Zlema = 6, Tsf = 7 }

public class Operand
{
    public IndicatorKind Kind { get; set; } = IndicatorKind.Price;
    public double P1 { get; set; }
    public double P2 { get; set; }
    public double P3 { get; set; }
    /// <summary>4. parametre (PMax, TOTT, SOTT gibi 4 parametreli göstergeler). Eski kayıtlarda yoktur, 0 olarak yüklenir.</summary>
    public double P4 { get; set; }
    public int Output { get; set; }
    /// <summary>
    /// Göstergenin hesaplanacağı zaman dilimi (ör. "4h"). Boş ya da grafiğinkinden küçük/eşitse grafiğin zaman dilimi kullanılır.
    /// Büyük zaman diliminde yalnızca kapanmış mumların değeri kullanılır.
    /// </summary>
    public string? Timeframe { get; set; }

    /// <summary>Pine Script göstergesinin adı (yalnızca <see cref="IndicatorKind.Pine"/> için).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Script { get; set; }

    public static Operand Price(int output = 0) => new() { Kind = IndicatorKind.Price, Output = output };
    public static Operand Const(double v) => new() { Kind = IndicatorKind.Constant, P1 = v };

    public static Operand Of(IndicatorKind k, double p1 = 0, double p2 = 0, double p3 = 0, int output = 0, double p4 = 0) =>
        new() { Kind = k, P1 = p1, P2 = p2, P3 = p3, Output = output, P4 = p4 };

    /// <summary>Kataloğdaki varsayılan parametrelerle operand oluşturur.</summary>
    public static Operand WithDefaults(IndicatorKind k) => WithDefaults(new Operand { Kind = k });

    /// <summary>Pine göstergesi için varsayılan girdilerle operand.</summary>
    public static Operand PineOf(string name, int output = 0) =>
        WithDefaults(new Operand { Kind = IndicatorKind.Pine, Script = name, Output = output });

    private static Operand WithDefaults(Operand o)
    {
        var info = IndicatorCatalog.For(o);
        if (info.Params.Length > 0) o.P1 = info.Params[0].Default;
        if (info.Params.Length > 1) o.P2 = info.Params[1].Default;
        if (info.Params.Length > 2) o.P3 = info.Params[2].Default;
        if (info.Params.Length > 3) o.P4 = info.Params[3].Default;
        return o;
    }

    public double GetParam(int index) => index switch { 0 => P1, 1 => P2, 2 => P3, _ => P4 };

    public void SetParam(int index, double value)
    {
        if (index == 0) P1 = value; else if (index == 1) P2 = value; else if (index == 2) P3 = value; else P4 = value;
    }

    public string Key() => string.Create(CultureInfo.InvariantCulture, $"{Kind}|{P1}|{P2}|{P3}|{Output}")
                           + (P4 != 0 ? string.Create(CultureInfo.InvariantCulture, $"|p4={P4}") : "")
                           + (HasTimeframe ? "|" + Timeframe : "")
                           + (Kind == IndicatorKind.Pine ? "|pine=" + Script : "");

    public bool HasTimeframe => !string.IsNullOrWhiteSpace(Timeframe) && Kind != IndicatorKind.Constant;

    /// <summary>Zaman dilimi olmadan kopyası.</summary>
    public Operand WithoutTimeframe() => new() { Kind = Kind, P1 = P1, P2 = P2, P3 = P3, P4 = P4, Output = Output, Script = Script };

    public Operand OnTimeframe(string? tf) => new() { Kind = Kind, P1 = P1, P2 = P2, P3 = P3, P4 = P4, Output = Output, Timeframe = tf, Script = Script };

    /// <summary>Aynı gösterge ve parametreler, farklı çıktı (zaman dilimi korunur).</summary>
    public Operand WithOutput(int output) => new() { Kind = Kind, P1 = P1, P2 = P2, P3 = P3, P4 = P4, Output = output, Timeframe = Timeframe, Script = Script };

    /// <summary>Tam kopya.</summary>
    public Operand Clone() => WithOutput(Output);

    public string Describe() => HasTimeframe ? $"{DescribeBase()} [{MultiTimeframe.DisplayName(Timeframe!)}]" : DescribeBase();

    private string DescribeBase()
    {
        var info = IndicatorCatalog.For(this);
        var inv = CultureInfo.InvariantCulture;

        if (Kind == IndicatorKind.Constant) return P1.ToString("0.####", inv);

        string output = Output >= 0 && Output < info.Outputs.Length ? info.Outputs[Output] : "";
        if (Kind == IndicatorKind.Price) return $"Fiyat ({output})";
        if (Kind == IndicatorKind.Volume) return "Hacim";

        string args = ArgsText();
        if (Kind == IndicatorKind.Pine && args.Length == 0)
            return info.Outputs.Length > 1 ? $"{info.Name} {output}" : info.Name;
        return info.Outputs.Length > 1 ? $"{info.Name}({args}) {output}" : $"{info.Name}({args})";
    }

    /// <summary>Parametrelerin kısa yazımı, ör. "2,1.4,VAR".</summary>
    public string ArgsText()
    {
        var info = IndicatorCatalog.For(this);
        var inv = CultureInfo.InvariantCulture;
        return string.Join(",", Enumerable.Range(0, info.Params.Length).Select(i =>
            info.Params[i].Choices != null ? info.Params[i].Format(GetParam(i), inv) : GetParam(i).ToString("0.####", inv)));
    }
}

public class Condition
{
    public Operand Left { get; set; } = Operand.Of(IndicatorKind.Ema, 20);
    public Comparator Op { get; set; } = Comparator.CrossesAbove;
    public Operand Right { get; set; } = Operand.Of(IndicatorKind.Ema, 50);

    /// <summary>Koşul son kaç mum içinde gerçekleşmiş olabilir (1 = sadece şu anki mum).</summary>
    public int WithinBars { get; set; } = 1;

    /// <summary>"Eşittir" için yüzde tolerans (0.05 = %0.05).</summary>
    public double TolerancePct { get; set; } = 0.05;

    public string Describe()
    {
        string op = IndicatorCatalog.Comparators.First(x => x.Op == Op).Text;
        string text = $"{Left.Describe()} {op} {Right.Describe()}";
        if (Op == Comparator.EqualTo) text += $" (±%{TolerancePct})";
        if (WithinBars > 1) text += $"  [son {WithinBars} mum içinde]";
        return text;
    }
}

public class RuleGroup
{
    /// <summary>true = tüm koşullar (VE), false = herhangi biri (VEYA)</summary>
    public bool MatchAll { get; set; } = true;
    public List<Condition> Conditions { get; set; } = new();

    /// <summary>İç içe alt gruplar. Koşullarla birlikte bu grubun VE/VEYA kuralıyla birleştirilir.</summary>
    public List<RuleGroup> Groups { get; set; } = new();

    /// <summary>true ise grubun sonucu tersine çevrilir (DEĞİL). Boş grup her zaman "sağlanmadı" sayılır.</summary>
    public bool Negate { get; set; }

    /// <summary>Hiç koşul yok (alt gruplar da boş).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => (Conditions == null || Conditions.Count == 0) && (Groups == null || Groups.All(g => g == null || g.IsEmpty));

    /// <summary>Bu gruptaki ve tüm alt gruplardaki koşullar (derinlik öncelikli, sabit sıra).</summary>
    public IEnumerable<Condition> AllConditions()
    {
        if (Conditions != null)
            foreach (var c in Conditions) yield return c;
        if (Groups != null)
            foreach (var g in Groups)
                if (g != null)
                    foreach (var c in g.AllConditions()) yield return c;
    }

    /// <summary>Grubun okunabilir tek satırlık özeti, ör. "(A VE (B VEYA C))".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Conditions != null) parts.AddRange(Conditions.Select(c => c.Describe()));
        if (Groups != null) parts.AddRange(Groups.Where(g => g != null && !g.IsEmpty).Select(g => "(" + g.Describe() + ")"));
        if (parts.Count == 0) return "(koşul yok)";
        string body = string.Join(MatchAll ? " VE " : " VEYA ", parts);
        return Negate ? $"DEĞİL [{body}]" : body;
    }
}

/// <summary>
/// Koşullu dal: "EĞER [When] İSE bu dalın kurallarını kullan". Dallar sırayla denenir (EĞER, DEĞİLSE EĞER, ...);
/// her mumda koşulu sağlanan İLK dalın kuralları geçerlidir. Hiçbiri sağlanmazsa stratejinin ana kuralları (DEĞİLSE) kullanılır.
/// </summary>
public class StrategyBranch
{
    public string Name { get; set; } = "Yeni dal";
    public RuleGroup When { get; set; } = new();
    public RuleGroup LongEntry { get; set; } = new();
    public RuleGroup LongExit { get; set; } = new();
    public RuleGroup ShortEntry { get; set; } = new();
    public RuleGroup ShortExit { get; set; } = new();
}

public class StrategyDefinition
{
    public string Name { get; set; } = "Yeni Strateji";
    /// <summary>Ana kurallar. Dal yoksa her zaman, dal varsa hiçbir dal koşulu sağlanmadığında (DEĞİLSE) kullanılır.</summary>
    public RuleGroup LongEntry { get; set; } = new();
    public RuleGroup LongExit { get; set; } = new();
    public RuleGroup ShortEntry { get; set; } = new();
    public RuleGroup ShortExit { get; set; } = new();
    /// <summary>EĞER / DEĞİLSE EĞER dalları (sırayla). Eski kayıtlarda yoktur, boş liste olarak yüklenir.</summary>
    public List<StrategyBranch> Branches { get; set; } = new();
    /// <summary>
    /// true ise geçerli dal değiştiğinde (ör. EĞER dalından DEĞİLSE'ye geçiş) açık pozisyon o mumda kapatılır;
    /// aynı mumda yeni giriş yapılmaz, sonraki mumdan itibaren yeni dalın giriş kuralları çalışır.
    /// false (varsayılan) ise pozisyon açık kalır ve yeni dalın çıkış kurallarıyla kapanır.
    /// </summary>
    public bool CloseOnBranchChange { get; set; }
    /// <summary>İz süren stop (koşullu çıkışlara ek olarak; hangisi önce gelirse).</summary>
    public TrailingStopConfig Trailing { get; set; } = new();

    /// <summary>
    /// Stratejideki tüm kök kural grupları, sabit sırayla: önce ana kurallar (LG, LÇ, SG, SÇ),
    /// sonra her dal için koşul ve dört kural grubu. Parametre taraması ve grafik göstergeleri bunu kullanır.
    /// </summary>
    public IEnumerable<(string Label, string Abbr, RuleGroup Group)> RootGroups()
    {
        string elsePrefix = Branches is { Count: > 0 } ? "DEĞİLSE " : "";
        yield return (elsePrefix + "Long Giriş", "LG", LongEntry);
        yield return (elsePrefix + "Long Çıkış", "LÇ", LongExit);
        yield return (elsePrefix + "Short Giriş", "SG", ShortEntry);
        yield return (elsePrefix + "Short Çıkış", "SÇ", ShortExit);
        if (Branches == null) yield break;
        for (int b = 0; b < Branches.Count; b++)
        {
            var br = Branches[b];
            if (br == null) continue;
            string p = $"Dal {b + 1}";
            yield return ($"{p} EĞER koşulu", $"D{b + 1}K", br.When);
            yield return ($"{p} Long Giriş", $"D{b + 1}LG", br.LongEntry);
            yield return ($"{p} Long Çıkış", $"D{b + 1}LÇ", br.LongExit);
            yield return ($"{p} Short Giriş", $"D{b + 1}SG", br.ShortEntry);
            yield return ($"{p} Short Çıkış", $"D{b + 1}SÇ", br.ShortExit);
        }
    }

    /// <summary>Stratejideki tüm koşullar (dallar ve iç içe gruplar dahil).</summary>
    public IEnumerable<Condition> AllConditions() =>
        RootGroups().SelectMany(r => r.Group?.AllConditions() ?? Enumerable.Empty<Condition>());
}

public enum TrailingMode { None, Percent, Atr }

/// <summary>
/// İz süren stop: pozisyon açılınca en iyi fiyattan (long'da en yüksek, short'ta en düşük) belirli mesafe geride durur
/// ve yalnızca kâr yönünde ilerler. Mesafe yüzde ya da ATR × çarpan olabilir. Mum içinde dokunulunca çalışır.
/// </summary>
public class TrailingStopConfig
{
    public TrailingMode Mode { get; set; } = TrailingMode.None;
    /// <summary>Yüzde modunda % mesafe (3 = %3), ATR modunda ATR çarpanı.</summary>
    public double Value { get; set; } = 3;
    public int AtrPeriod { get; set; } = 14;
    public bool ForLong { get; set; } = true;
    public bool ForShort { get; set; } = true;

    public bool Active => Mode != TrailingMode.None && Value > 0 && (ForLong || ForShort);
    public bool AppliesTo(int direction) => Active && (direction == 1 ? ForLong : ForShort);

    public TrailingStopConfig Clone() => (TrailingStopConfig)MemberwiseClone();

    public string Describe()
    {
        if (!Active) return "Yok";
        var inv = CultureInfo.CurrentCulture;
        string dist = Mode == TrailingMode.Percent ? $"%{Value.ToString("0.##", inv)}" : $"ATR({AtrPeriod}) × {Value.ToString("0.##", inv)}";
        string sides = ForLong && ForShort ? "long ve short" : ForLong ? "yalnızca long" : "yalnızca short";
        return $"{dist} ({sides})";
    }
}
