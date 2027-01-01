namespace StratejiSearche.Core;

/// <summary>Hazır bir strateji ailesi: aynı fikrin küçük bir parametre ızgarası.</summary>
public class StrategyTemplate
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Fikir neden çalışabilir (tek cümle). Gerekçesi olmayan kural, veriye uydurulmuş kuraldır.</summary>
    public string Rationale { get; init; } = "";
    public string[] ParamNames { get; init; } = Array.Empty<string>();
    public double[][] Grid { get; init; } = Array.Empty<double[]>();
    public Func<double[], StrategyDefinition> Build { get; init; } = _ => new StrategyDefinition();
}

/// <summary>
/// 1 saat ve altındaki grafikler için strateji kütüphanesi. Izgaralar bilerek küçüktür: ne kadar çok kombinasyon
/// denenirse, tesadüfen iyi görünen bir sonuç bulma olasılığı o kadar artar.
/// Periyotlar mum sayısıdır. 4 saatlik trend filtresi yalnızca kapanmış 4s mumlarını kullanır.
/// </summary>
public static class ShortTermStrategies
{
    public static readonly IReadOnlyList<StrategyTemplate> All = new List<StrategyTemplate>
    {
        new()
        {
            Id = "donchian", Name = "Kanal Kırılımı + 4s Trend",
            Rationale = "Büyük hareketler yeni bir tepe ya da dip ile başlar; 4s trend filtresi ters yöndeki sahte kırılımları eler.",
            ParamNames = new[] { "Kanal", "ATR×" },
            Grid = new[] { new double[] { 48, 96, 192 }, new double[] { 4, 6, 8 } },
            Build = v => WithTrend(
                longEntry: C(Close, Comparator.Above, Op(IndicatorKind.Donchian, v[0])),
                shortEntry: C(Close, Comparator.Below, Op(IndicatorKind.Donchian, v[0], output: 2)),
                longExit: C(Close, Comparator.Below, Op(IndicatorKind.Donchian, v[0] / 2, output: 2)),
                shortExit: C(Close, Comparator.Above, Op(IndicatorKind.Donchian, v[0] / 2)),
                atrStop: v[1])
        },
        new()
        {
            Id = "momentum", Name = "Zaman Serisi Momentumu",
            Rationale = "Son 1-4 günün yönü bir süre daha devam etme eğilimindedir; eşik, yönsüz dönemlerde işlem açılmasını önler.",
            ParamNames = new[] { "ROC periyot", "Eşik %" },
            Grid = new[] { new double[] { 96, 192, 384 }, new double[] { 2, 4, 6 } },
            Build = v => Def(
                C(Op(IndicatorKind.Roc, v[0]), Comparator.Above, K(v[1])), C(Op(IndicatorKind.Roc, v[0]), Comparator.Below, K(0)),
                C(Op(IndicatorKind.Roc, v[0]), Comparator.Below, K(-v[1])), C(Op(IndicatorKind.Roc, v[0]), Comparator.Above, K(0)), 8)
        },
        new()
        {
            Id = "ema-slow", Name = "Yavaş EMA Trendi",
            Rationale = "Kısa grafikte uzun ortalama kullanmak işlem sayısını, dolayısıyla komisyonu düşürür.",
            ParamNames = new[] { "Hızlı EMA", "Yavaş EMA" },
            Grid = new[] { new double[] { 50, 75, 100 }, new double[] { 200, 300, 400 } },
            Build = v => Def(
                C(Op(IndicatorKind.Ema, v[0]), Comparator.CrossesAbove, Op(IndicatorKind.Ema, v[1])), null,
                C(Op(IndicatorKind.Ema, v[0]), Comparator.CrossesBelow, Op(IndicatorKind.Ema, v[1])), null, 10)
        },
        new()
        {
            Id = "supertrend", Name = "Supertrend + 4s Trend",
            Rationale = "Oynaklığa göre genişleyen takip çizgisi, trendi erken bırakmadan izler.",
            ParamNames = new[] { "ATR periyot", "Çarpan" },
            Grid = new[] { new double[] { 14, 28, 56 }, new double[] { 4, 6, 8 } },
            Build = v => WithTrend(
                C(Op(IndicatorKind.Supertrend, v[0], v[1], output: 1), Comparator.Above, K(0)),
                C(Op(IndicatorKind.Supertrend, v[0], v[1], output: 1), Comparator.Below, K(0)),
                C(Op(IndicatorKind.Supertrend, v[0], v[1], output: 1), Comparator.Below, K(0)),
                C(Op(IndicatorKind.Supertrend, v[0], v[1], output: 1), Comparator.Above, K(0)), 0)
        },
        new()
        {
            Id = "keltner", Name = "Keltner Kırılımı",
            Rationale = "Fiyatın oynaklık bandının dışına taşması, sıradan gürültüden büyük bir hareketi gösterir.",
            ParamNames = new[] { "EMA periyot", "Bant ATR×" },
            Grid = new[] { new double[] { 50, 100, 200 }, new double[] { 2, 3, 4 } },
            Build = v => Def(
                C(Close, Comparator.Above, Op(IndicatorKind.Keltner, v[0], v[1], 28)), C(Close, Comparator.Below, Op(IndicatorKind.Keltner, v[0], v[1], 28, 1)),
                C(Close, Comparator.Below, Op(IndicatorKind.Keltner, v[0], v[1], 28, 2)), C(Close, Comparator.Above, Op(IndicatorKind.Keltner, v[0], v[1], 28, 1)), 8)
        },
        new()
        {
            Id = "ott-pmax", Name = "OTT + PMax",
            Rationale = "OTT erken sinyal, PMax oynaklığa duyarlı yön onayı verir (Kıvanç Özbilgiç göstergeleri).",
            ParamNames = new[] { "OTT %", "PMax çarpan" },
            Grid = new[] { new double[] { 2, 3, 4 }, new double[] { 3, 5, 7 } },
            Build = v =>
            {
                var ott = Op(IndicatorKind.Ott, 20, v[0], 4);
                var sup = Op(IndicatorKind.Ott, 20, v[0], 4, 1);
                var dir = Op(IndicatorKind.PMax, 14, v[1], 20, 2, 1);
                var d = Def(null, C(sup, Comparator.Below, ott), null, C(sup, Comparator.Above, ott), 0);
                d.LongEntry = And(C(sup, Comparator.Above, ott), C(dir, Comparator.Above, K(0)));
                d.ShortEntry = And(C(sup, Comparator.Below, ott), C(dir, Comparator.Below, K(0)));
                return d;
            }
        },
        new()
        {
            Id = "rsi-pullback", Name = "Trendde Geri Çekilme (RSI)",
            Rationale = "4s trend yönündeyken kısa süreli geri çekilmeler, trende daha iyi fiyattan katılma fırsatıdır.",
            ParamNames = new[] { "RSI periyot", "Aşırı satım" },
            Grid = new[] { new double[] { 7, 14, 21 }, new double[] { 25, 30, 35 } },
            Build = v => WithTrend(
                C(Op(IndicatorKind.Rsi, v[0]), Comparator.Below, K(v[1])), C(Op(IndicatorKind.Rsi, v[0]), Comparator.Above, K(100 - v[1])),
                C(Op(IndicatorKind.Rsi, v[0]), Comparator.Above, K(65)), C(Op(IndicatorKind.Rsi, v[0]), Comparator.Below, K(35)), 6)
        },
        new()
        {
            Id = "bollinger-range", Name = "Yatay Piyasada Bollinger Dönüşü",
            Rationale = "Trend yokken (düşük ADX) fiyat bandın dışından ortalamaya dönme eğilimindedir.",
            ParamNames = new[] { "Periyot", "Sapma" },
            Grid = new[] { new double[] { 20, 40, 80 }, new double[] { 2, 2.5, 3 } },
            Build = v =>
            {
                var calm = C(Op(IndicatorKind.Adx, 14), Comparator.Below, K(20));
                var d = Def(null, C(Close, Comparator.Above, Op(IndicatorKind.Bollinger, v[0], v[1], output: 1)),
                    null, C(Close, Comparator.Below, Op(IndicatorKind.Bollinger, v[0], v[1], output: 1)), 5);
                d.LongEntry = And(C(Close, Comparator.Below, Op(IndicatorKind.Bollinger, v[0], v[1], output: 2)), calm);
                d.ShortEntry = And(C(Close, Comparator.Above, Op(IndicatorKind.Bollinger, v[0], v[1])), calm);
                return d;
            }
        },
        new()
        {
            Id = "squeeze", Name = "Sıkışma Sonrası Momentum",
            Rationale = "Oynaklık daraldıktan sonra genişler; sıkışma yeni bitmişken momentumun yönüne girilir.",
            ParamNames = new[] { "Periyot", "Keltner ×" },
            Grid = new[] { new double[] { 20, 40, 80 }, new double[] { 1, 1.5, 2 } },
            Build = v =>
            {
                var mom = Op(IndicatorKind.SqueezeMomentum, v[0], 2, v[0], 0, v[1]);
                var on = Op(IndicatorKind.SqueezeMomentum, v[0], 2, v[0], 1, v[1]);
                var recent = C(on, Comparator.Above, K(0.5)); recent.WithinBars = 6;
                var released = C(on, Comparator.Below, K(0.5));
                var d = Def(null, C(mom, Comparator.Below, K(0)), null, C(mom, Comparator.Above, K(0)), 5);
                d.LongEntry = And(recent, released, C(mom, Comparator.Above, K(0)));
                d.ShortEntry = And(C2(recent), released, C(mom, Comparator.Below, K(0)));
                return d;
            }
        },
        new()
        {
            Id = "trend-vote", Name = "Trend Oylaması (3'te 2)",
            Rationale = "Üç farklı trend ölçüsünden (EMA, momentum, Supertrend) ikisi aynı yönü gösterince girilir; tek göstergenin hatası sonucu bozmaz.",
            ParamNames = new[] { "ROC periyot", "Eşik %" },
            Grid = new[] { new double[] { 288, 384, 480 }, new double[] { 1, 2, 3 } },
            Build = v =>
            {
                RuleGroup Vote(Comparator op, double roc)
                {
                    Condition E() => C(Op(IndicatorKind.Ema, 100), op, Op(IndicatorKind.Ema, 400));
                    Condition M() => C(Op(IndicatorKind.Roc, v[0]), op, K(roc));
                    Condition S() => C(Op(IndicatorKind.Supertrend, 28, 8, output: 1), op, K(0));
                    return new RuleGroup { MatchAll = false, Groups = { And(E(), M()), And(E(), S()), And(M(), S()) } };
                }
                var d = Def(null, null, null, null, 10);
                d.LongEntry = Vote(Comparator.Above, v[1]);
                d.LongExit = Vote(Comparator.Below, 0);
                d.ShortEntry = Vote(Comparator.Below, -v[1]);
                d.ShortExit = Vote(Comparator.Above, 0);
                return d;
            }
        },
        new()
        {
            Id = "ema-fast", Name = "Hızlı EMA Kesişimi (kıyas)",
            Rationale = "İnternette en çok önerilen scalping kuralı. Kıyas için listede: çok işlem açar, maliyete duyarlıdır.",
            ParamNames = new[] { "Hızlı EMA", "Yavaş EMA" },
            Grid = new[] { new double[] { 7, 9, 12 }, new double[] { 21, 26, 34 } },
            Build = v => Def(
                C(Op(IndicatorKind.Ema, v[0]), Comparator.CrossesAbove, Op(IndicatorKind.Ema, v[1])), null,
                C(Op(IndicatorKind.Ema, v[0]), Comparator.CrossesBelow, Op(IndicatorKind.Ema, v[1])), null, 0)
        },
    };

    // ------------------------------------------------------------ kural kurma yardımcıları

    private static Operand Close => Operand.Price();
    private static Operand K(double v) => Operand.Const(v);
    private static Operand Op(IndicatorKind k, double p1, double p2 = 0, double p3 = 0, int output = 0, double p4 = 0) =>
        Operand.Of(k, p1, p2, p3, output, p4);
    private static Condition C(Operand l, Comparator op, Operand r) => new() { Left = l.Clone(), Op = op, Right = r.Clone() };
    private static Condition C2(Condition c) => new() { Left = c.Left.Clone(), Op = c.Op, Right = c.Right.Clone(), WithinBars = c.WithinBars };
    private static RuleGroup And(params Condition[] c) => new() { MatchAll = true, Conditions = c.ToList() };

    private static StrategyDefinition Def(Condition? le, Condition? lx, Condition? se, Condition? sx, double atrStop)
    {
        static RuleGroup G(Condition? c) => c == null ? new RuleGroup() : And(c);
        return new StrategyDefinition
        {
            LongEntry = G(le), LongExit = G(lx), ShortEntry = G(se), ShortExit = G(sx),
            Trailing = atrStop > 0
                ? new TrailingStopConfig { Mode = TrailingMode.Atr, AtrPeriod = 28, Value = atrStop }
                : new TrailingStopConfig()
        };
    }

    /// <summary>Girişlere 4 saatlik EMA 50 yön filtresi ekler (yükselişte yalnızca long, düşüşte yalnızca short).</summary>
    private static StrategyDefinition WithTrend(Condition longEntry, Condition shortEntry, Condition longExit, Condition shortExit, double atrStop)
    {
        var d = Def(longEntry, longExit, shortEntry, shortExit, atrStop);
        var price4h = Operand.Price().OnTimeframe("4h");
        var ema4h = Op(IndicatorKind.Ema, 50).OnTimeframe("4h");
        d.LongEntry.Conditions.Add(C(price4h, Comparator.Above, ema4h));
        d.ShortEntry.Conditions.Add(C(price4h, Comparator.Below, ema4h));
        return d;
    }
}
