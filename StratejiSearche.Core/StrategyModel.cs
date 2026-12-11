using System.Globalization;

namespace StratejiSearche.Core;

public enum IndicatorKind
{
    Price, Constant, Volume, Sma, Ema, Rsi, Macd, Bollinger, Atr, Stochastic,
    // Sona eklenir: kayıtlı stratejiler (JSON) ad ile saklandığı için sıra önemli değil ama değerler sabit kalsın
    Wma, Vwap, Supertrend, ParabolicSar, Ichimoku, Donchian, Adx, Cci, WilliamsR, Mfi, Obv, Roc
}

public enum Comparator { CrossesAbove, CrossesBelow, Above, Below, EqualTo }

/// <param name="Step">Editördeki artış miktarı (0 = tam sayıda 1, ondalıkta 0.1).</param>
public record ParamInfo(string Name, double Default, double Min, double Max, bool Integer = true, double Step = 0);

public record IndicatorInfo(IndicatorKind Kind, string Name, ParamInfo[] Params, string[] Outputs);

public static class IndicatorCatalog
{
    private static readonly ParamInfo[] None = Array.Empty<ParamInfo>();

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

        // ---- osilatörler (alt panel)
        new(IndicatorKind.Adx, "ADX / DMI", new[] { new ParamInfo("Periyot", 14, 2, 200) }, new[] { "ADX", "+DI", "-DI" }),
        new(IndicatorKind.Cci, "CCI", new[] { new ParamInfo("Periyot", 20, 2, 500) }, new[] { "CCI" }),
        new(IndicatorKind.WilliamsR, "Williams %R", new[] { new ParamInfo("Periyot", 14, 1, 500) }, new[] { "%R" }),
        new(IndicatorKind.Mfi, "MFI", new[] { new ParamInfo("Periyot", 14, 2, 500) }, new[] { "MFI" }),
        new(IndicatorKind.Obv, "OBV", None, new[] { "OBV" }),
        new(IndicatorKind.Roc, "ROC (% değişim)", new[] { new ParamInfo("Periyot", 12, 1, 1000) }, new[] { "ROC" }),
    };

    public static IndicatorInfo Get(IndicatorKind k) => All.First(x => x.Kind == k);

    public static readonly (Comparator Op, string Text)[] Comparators =
    {
        (Comparator.CrossesAbove, "aşağıdan yukarı keser"),
        (Comparator.CrossesBelow, "yukarıdan aşağı keser"),
        (Comparator.Above, "büyüktür"),
        (Comparator.Below, "küçüktür"),
        (Comparator.EqualTo, "eşittir (±tolerans)"),
    };
}

public class Operand
{
    public IndicatorKind Kind { get; set; } = IndicatorKind.Price;
    public double P1 { get; set; }
    public double P2 { get; set; }
    public double P3 { get; set; }
    public int Output { get; set; }
    /// <summary>
    /// Göstergenin hesaplanacağı zaman dilimi (ör. "4h"). Boş ya da grafiğinkinden küçük/eşitse grafiğin zaman dilimi kullanılır.
    /// Büyük zaman diliminde yalnızca kapanmış mumların değeri kullanılır.
    /// </summary>
    public string? Timeframe { get; set; }

    public static Operand Price(int output = 0) => new() { Kind = IndicatorKind.Price, Output = output };
    public static Operand Const(double v) => new() { Kind = IndicatorKind.Constant, P1 = v };

    public static Operand Of(IndicatorKind k, double p1 = 0, double p2 = 0, double p3 = 0, int output = 0) =>
        new() { Kind = k, P1 = p1, P2 = p2, P3 = p3, Output = output };

    /// <summary>Kataloğdaki varsayılan parametrelerle operand oluşturur.</summary>
    public static Operand WithDefaults(IndicatorKind k)
    {
        var info = IndicatorCatalog.Get(k);
        var o = new Operand { Kind = k };
        if (info.Params.Length > 0) o.P1 = info.Params[0].Default;
        if (info.Params.Length > 1) o.P2 = info.Params[1].Default;
        if (info.Params.Length > 2) o.P3 = info.Params[2].Default;
        return o;
    }

    public double GetParam(int index) => index switch { 0 => P1, 1 => P2, _ => P3 };

    public void SetParam(int index, double value)
    {
        if (index == 0) P1 = value; else if (index == 1) P2 = value; else P3 = value;
    }

    public string Key() => string.Create(CultureInfo.InvariantCulture, $"{Kind}|{P1}|{P2}|{P3}|{Output}")
                           + (HasTimeframe ? "|" + Timeframe : "");

    public bool HasTimeframe => !string.IsNullOrWhiteSpace(Timeframe) && Kind != IndicatorKind.Constant;

    /// <summary>Zaman dilimi olmadan kopyası.</summary>
    public Operand WithoutTimeframe() => new() { Kind = Kind, P1 = P1, P2 = P2, P3 = P3, Output = Output };

    public Operand OnTimeframe(string? tf) => new() { Kind = Kind, P1 = P1, P2 = P2, P3 = P3, Output = Output, Timeframe = tf };

    public string Describe() => HasTimeframe ? $"{DescribeBase()} [{MultiTimeframe.DisplayName(Timeframe!)}]" : DescribeBase();

    private string DescribeBase()
    {
        var info = IndicatorCatalog.Get(Kind);
        var inv = CultureInfo.InvariantCulture;

        if (Kind == IndicatorKind.Constant) return P1.ToString("0.####", inv);

        string output = Output >= 0 && Output < info.Outputs.Length ? info.Outputs[Output] : "";
        if (Kind == IndicatorKind.Price) return $"Fiyat ({output})";
        if (Kind == IndicatorKind.Volume) return "Hacim";

        string args = string.Join(",", Enumerable.Range(0, info.Params.Length)
            .Select(i => GetParam(i).ToString("0.##", inv)));
        return info.Outputs.Length > 1 ? $"{info.Name}({args}) {output}" : $"{info.Name}({args})";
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
}

public class StrategyDefinition
{
    public string Name { get; set; } = "Yeni Strateji";
    public RuleGroup LongEntry { get; set; } = new();
    public RuleGroup LongExit { get; set; } = new();
    public RuleGroup ShortEntry { get; set; } = new();
    public RuleGroup ShortExit { get; set; } = new();
    /// <summary>İz süren stop (koşullu çıkışlara ek olarak; hangisi önce gelirse).</summary>
    public TrailingStopConfig Trailing { get; set; } = new();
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