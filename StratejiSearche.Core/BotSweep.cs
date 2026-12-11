using System.Globalization;

namespace StratejiSearche.Core;

public enum BotKind { Grid, Dca, Breakout, Regime }

/// <summary>Taranabilir bir bot parametresi.</summary>
public record BotParamInfo(string Key, string Name, double Min, double Max, bool Integer, double Step);

/// <summary>Taranacak aralık.</summary>
public record BotRange(string Key, double From, double To, double Step);

public class BotMetrics
{
    public double ReturnPct { get; init; }
    public double MaxDrawdownPct { get; init; }
    /// <summary>İşlem / döngü sayısı.</summary>
    public int Count { get; init; }
    public double BuyHoldPct { get; init; }
    public double ReturnOverDd => ReturnPct / Math.Max(1.0, MaxDrawdownPct);
}

public class BotSweepRow
{
    public int Id { get; init; }
    public double[] Values { get; init; } = Array.Empty<double>();
    public string ParamsText { get; init; } = "";
    public BotMetrics? Train { get; init; }
    public BotMetrics? Test { get; init; }
    /// <summary>Geçersiz kombinasyon (ör. yatay eşiği ≥ trend eşiği): sonuç yok.</summary>
    public string? Error { get; init; }
}

/// <summary>
/// Botlar için parametre taraması: seçilen parametrelerin tüm kombinasyonları eğitim (ve isteğe bağlı test) verisinde denenir.
/// </summary>
public static class BotSweep
{
    public const int MaxCombinations = 20_000;

    public static IReadOnlyList<BotParamInfo> Params(BotKind kind) => kind switch
    {
        BotKind.Grid => new BotParamInfo[]
        {
            new("Grids", "Izgara sayısı", 2, 500, true, 5),
            new("Lower", "Alt fiyat", 0, 1e9, false, 0),
            new("Upper", "Üst fiyat", 0, 1e9, false, 0),
            new("Geometric", "Geometrik (0/1)", 0, 1, true, 1),
            new("StopLoss", "Stop fiyatı (0 = yok)", 0, 1e9, false, 0),
            new("TakeProfit", "Kâr al fiyatı (0 = yok)", 0, 1e9, false, 0),
        },
        BotKind.Dca => new BotParamInfo[]
        {
            new("SafetyOrder", "Güvenlik emri tutarı", 1, 1e7, false, 10),
            new("MaxSafetyOrders", "Güvenlik emri sayısı", 0, 50, true, 1),
            new("DeviationPct", "İlk sapma %", 0.1, 50, false, 0.5),
            new("StepScale", "Mesafe çarpanı", 0.1, 5, false, 0.1),
            new("VolumeScale", "Tutar çarpanı", 0.1, 5, false, 0.1),
            new("TakeProfitPct", "Kâr hedefi %", 0.1, 100, false, 0.5),
            new("StopLossPct", "Zarar durdur % (0 = yok)", 0, 99, false, 5),
            new("CooldownBars", "Bekleme (mum)", 0, 1000, true, 1),
        },
        BotKind.Breakout => BreakoutParams(""),
        _ => new BotParamInfo[]
        {
            new("AdxPeriod", "ADX periyodu", 2, 200, true, 2),
            new("TrendOn", "Trend eşiği", 5, 80, false, 5),
            new("TrendOff", "Yatay eşiği", 1, 79, false, 5),
            new("GridLookback", "Grid aralığı (mum)", 10, 2000, true, 50),
            new("Grids", "Izgara sayısı", 2, 500, true, 5),
            new("GridExitPct", "Aralık dışı kapat %", 0, 50, false, 1),
        }.Concat(BreakoutParams("Br.")).ToArray()
    };

    private static BotParamInfo[] BreakoutParams(string prefix) => new BotParamInfo[]
    {
        new(prefix + "EntryPeriod", (prefix.Length > 0 ? "Kırılım: " : "") + "Giriş kanalı", 2, 1000, true, 5),
        new(prefix + "ExitPeriod", (prefix.Length > 0 ? "Kırılım: " : "") + "Çıkış kanalı (0 = yok)", 0, 1000, true, 5),
        new(prefix + "AtrPeriod", (prefix.Length > 0 ? "Kırılım: " : "") + "ATR periyodu", 1, 500, true, 2),
        new(prefix + "AtrMultiplier", (prefix.Length > 0 ? "Kırılım: " : "") + "Stop = ATR ×", 0.5, 20, false, 0.5),
    };

    // ------------------------------------------------------------ ayar okuma / yazma

    public static double Get(BotKind kind, object settings, string key) => kind switch
    {
        BotKind.Grid => GetGrid((GridBotSettings)settings, key),
        BotKind.Dca => GetDca((DcaBotSettings)settings, key),
        BotKind.Breakout => GetBreakout((BreakoutSettings)settings, key),
        _ => GetRegime((RegimeSettings)settings, key)
    };

    private static double GetGrid(GridBotSettings s, string k) => k switch
    {
        "Grids" => s.Grids, "Lower" => s.Lower, "Upper" => s.Upper, "Geometric" => s.Spacing == GridSpacing.Geometric ? 1 : 0,
        "StopLoss" => s.StopLoss, "TakeProfit" => s.TakeProfit, _ => throw new ArgumentException(k)
    };

    private static double GetDca(DcaBotSettings s, string k) => k switch
    {
        "SafetyOrder" => s.SafetyOrder, "MaxSafetyOrders" => s.MaxSafetyOrders, "DeviationPct" => s.DeviationPct,
        "StepScale" => s.StepScale, "VolumeScale" => s.VolumeScale, "TakeProfitPct" => s.TakeProfitPct,
        "StopLossPct" => s.StopLossPct, "CooldownBars" => s.CooldownBars, _ => throw new ArgumentException(k)
    };

    private static double GetBreakout(BreakoutSettings s, string k) => k switch
    {
        "EntryPeriod" => s.EntryPeriod, "ExitPeriod" => s.ExitPeriod, "AtrPeriod" => s.AtrPeriod, "AtrMultiplier" => s.AtrMultiplier,
        _ => throw new ArgumentException(k)
    };

    private static double GetRegime(RegimeSettings s, string k) => k.StartsWith("Br.", StringComparison.Ordinal)
        ? GetBreakout(s.Breakout, k[3..])
        : k switch
        {
            "AdxPeriod" => s.AdxPeriod, "TrendOn" => s.TrendOn, "TrendOff" => s.TrendOff, "GridLookback" => s.GridLookback,
            "Grids" => s.Grids, "GridExitPct" => s.GridExitPct, _ => throw new ArgumentException(k)
        };

    /// <summary>Temel ayarların kopyasını alıp verilen değerleri uygular.</summary>
    public static object With(BotKind kind, object baseSettings, IReadOnlyList<string> keys, IReadOnlyList<double> values)
    {
        switch (kind)
        {
            case BotKind.Grid:
            {
                var b = (GridBotSettings)baseSettings;
                var s = new GridBotSettings
                {
                    Lower = b.Lower, Upper = b.Upper, Grids = b.Grids, Spacing = b.Spacing, Investment = b.Investment,
                    FeeRate = b.FeeRate, StopLoss = b.StopLoss, TakeProfit = b.TakeProfit
                };
                for (int i = 0; i < keys.Count; i++)
                {
                    double v = values[i];
                    switch (keys[i])
                    {
                        case "Grids": s.Grids = (int)Math.Round(v); break;
                        case "Lower": s.Lower = v; break;
                        case "Upper": s.Upper = v; break;
                        case "Geometric": s.Spacing = v >= 0.5 ? GridSpacing.Geometric : GridSpacing.Arithmetic; break;
                        case "StopLoss": s.StopLoss = v; break;
                        case "TakeProfit": s.TakeProfit = v; break;
                        default: throw new ArgumentException(keys[i]);
                    }
                }
                return s;
            }
            case BotKind.Dca:
            {
                var b = (DcaBotSettings)baseSettings;
                var s = new DcaBotSettings
                {
                    BaseOrder = b.BaseOrder, SafetyOrder = b.SafetyOrder, MaxSafetyOrders = b.MaxSafetyOrders, DeviationPct = b.DeviationPct,
                    StepScale = b.StepScale, VolumeScale = b.VolumeScale, TakeProfitPct = b.TakeProfitPct, StopLossPct = b.StopLossPct,
                    Start = b.Start, CooldownBars = b.CooldownBars, FeeRate = b.FeeRate
                };
                for (int i = 0; i < keys.Count; i++)
                {
                    double v = values[i];
                    switch (keys[i])
                    {
                        case "SafetyOrder": s.SafetyOrder = v; break;
                        case "MaxSafetyOrders": s.MaxSafetyOrders = (int)Math.Round(v); break;
                        case "DeviationPct": s.DeviationPct = v; break;
                        case "StepScale": s.StepScale = v; break;
                        case "VolumeScale": s.VolumeScale = v; break;
                        case "TakeProfitPct": s.TakeProfitPct = v; break;
                        case "StopLossPct": s.StopLossPct = v; break;
                        case "CooldownBars": s.CooldownBars = (int)Math.Round(v); break;
                        default: throw new ArgumentException(keys[i]);
                    }
                }
                return s;
            }
            case BotKind.Breakout:
            {
                var s = ((BreakoutSettings)baseSettings).Clone();
                for (int i = 0; i < keys.Count; i++) SetBreakout(s, keys[i], values[i]);
                return s;
            }
            default:
            {
                var b = (RegimeSettings)baseSettings;
                var s = new RegimeSettings
                {
                    AdxPeriod = b.AdxPeriod, TrendOn = b.TrendOn, TrendOff = b.TrendOff, GridLookback = b.GridLookback, Grids = b.Grids,
                    Spacing = b.Spacing, GridMarginPct = b.GridMarginPct, GridExitPct = b.GridExitPct, Breakout = b.Breakout.Clone()
                };
                for (int i = 0; i < keys.Count; i++)
                {
                    double v = values[i];
                    string k = keys[i];
                    if (k.StartsWith("Br.", StringComparison.Ordinal)) { SetBreakout(s.Breakout, k[3..], v); continue; }
                    switch (k)
                    {
                        case "AdxPeriod": s.AdxPeriod = (int)Math.Round(v); break;
                        case "TrendOn": s.TrendOn = v; break;
                        case "TrendOff": s.TrendOff = v; break;
                        case "GridLookback": s.GridLookback = (int)Math.Round(v); break;
                        case "Grids": s.Grids = (int)Math.Round(v); break;
                        case "GridExitPct": s.GridExitPct = v; break;
                        default: throw new ArgumentException(k);
                    }
                }
                return s;
            }
        }
    }

    private static void SetBreakout(BreakoutSettings s, string k, double v)
    {
        switch (k)
        {
            case "EntryPeriod": s.EntryPeriod = (int)Math.Round(v); break;
            case "ExitPeriod": s.ExitPeriod = (int)Math.Round(v); break;
            case "AtrPeriod": s.AtrPeriod = (int)Math.Round(v); break;
            case "AtrMultiplier": s.AtrMultiplier = v; break;
            default: throw new ArgumentException(k);
        }
    }

    // ------------------------------------------------------------ çalıştırma

    /// <summary>Botu çalıştırıp ortak ölçüleri döndürür. Geçersiz ayarda ArgumentException fırlatır.</summary>
    public static BotMetrics Evaluate(BotKind kind, object settings, IReadOnlyList<Candle> candles, int[]? targets = null)
    {
        switch (kind)
        {
            case BotKind.Grid:
            {
                var r = GridBot.Run(candles, (GridBotSettings)settings);
                return new BotMetrics { ReturnPct = r.ReturnPct, MaxDrawdownPct = r.MaxDrawdownPct, Count = r.RoundTrips, BuyHoldPct = r.BuyHoldPct };
            }
            case BotKind.Dca:
            {
                var r = DcaBot.Run(candles, (DcaBotSettings)settings, targets);
                return new BotMetrics { ReturnPct = r.ReturnPct, MaxDrawdownPct = r.MaxDrawdownPct, Count = r.Deals.Count, BuyHoldPct = r.BuyHoldPct };
            }
            case BotKind.Breakout:
            {
                var r = BreakoutBot.Run(candles, (BreakoutSettings)settings);
                return new BotMetrics { ReturnPct = r.ReturnPct, MaxDrawdownPct = r.MaxDrawdownPct, Count = r.Trades.Count, BuyHoldPct = r.BuyHoldPct };
            }
            default:
            {
                var r = RegimeBot.Run(candles, (RegimeSettings)settings);
                return new BotMetrics { ReturnPct = r.ReturnPct, MaxDrawdownPct = r.MaxDrawdownPct, Count = r.Trades.Count + r.GridRoundTrips, BuyHoldPct = r.BuyHoldPct };
            }
        }
    }

    public static List<double> Values(BotRange r)
    {
        var list = new List<double>();
        if (r.Step <= 0 || r.To < r.From) { list.Add(r.From); return list; }
        for (int i = 0; ; i++)
        {
            double v = Math.Round(r.From + i * r.Step, 10);
            if (v > r.To + 1e-9) break;
            list.Add(v);
            if (list.Count > MaxCombinations) break;
        }
        return list;
    }

    public static long CountCombinations(IEnumerable<BotRange> ranges)
    {
        long n = 1;
        foreach (var r in ranges)
        {
            n *= Values(r).Count;
            if (n > MaxCombinations * 10L) return n;
        }
        return n;
    }

    /// <param name="trainRatio">Eğitim payı (0.5–1). 1 ise test bölümü yoktur.</param>
    /// <param name="targets">DCA'yı strateji sinyaliyle başlatmak için tüm veri üzerinden hesaplanmış sinyaller.</param>
    public static List<BotSweepRow> Run(BotKind kind, object baseSettings, IReadOnlyList<Candle> candles, IReadOnlyList<BotRange> ranges,
        double trainRatio, int[]? targets, IProgress<int>? progress, CancellationToken ct)
    {
        if (ranges.Count == 0) throw new ArgumentException("Taranacak en az bir parametre seç.");
        long total = CountCombinations(ranges);
        if (total > MaxCombinations) throw new ArgumentException($"{total:N0} kombinasyon çok fazla (en fazla {MaxCombinations:N0}). Adımları büyüt ya da aralıkları daralt.");

        trainRatio = Math.Clamp(trainRatio, 0.3, 1);
        int split = trainRatio >= 0.999 ? candles.Count : (int)(candles.Count * trainRatio);
        var train = candles.Take(split).ToList();
        var test = candles.Skip(split).ToList();
        int[]? trainT = targets?[..split], testT = targets?[split..];
        bool hasTest = test.Count >= 50;

        var keys = ranges.Select(r => r.Key).ToList();
        var lists = ranges.Select(Values).ToList();
        var names = ranges.Select(r => Params(kind).FirstOrDefault(p => p.Key == r.Key)?.Name ?? r.Key).ToList();
        int count = (int)total;
        var rows = new BotSweepRow[count];
        int done = 0, every = Math.Max(1, count / 200);

        Parallel.For(0, count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, k =>
        {
            var values = new double[keys.Count];
            long rem = k;
            for (int i = 0; i < keys.Count; i++) { values[i] = lists[i][(int)(rem % lists[i].Count)]; rem /= lists[i].Count; }
            string text = string.Join(" | ", names.Select((n, i) => $"{n}={values[i].ToString("0.####", CultureInfo.CurrentCulture)}"));
            try
            {
                var s = With(kind, baseSettings, keys, values);
                var tr = Evaluate(kind, s, train, trainT);
                var te = hasTest ? Evaluate(kind, s, test, testT) : null;
                rows[k] = new BotSweepRow { Id = k + 1, Values = values, ParamsText = text, Train = tr, Test = te };
            }
            catch (ArgumentException ex)
            {
                rows[k] = new BotSweepRow { Id = k + 1, Values = values, ParamsText = text, Error = ex.Message };
            }
            int d = Interlocked.Increment(ref done);
            if (d % every == 0) progress?.Report(d);
        });
        progress?.Report(count);
        return rows.ToList();
    }
}
