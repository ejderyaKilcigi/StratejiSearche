using System.Globalization;

namespace StratejiSearche.Core;

public enum MultiCoinMetric { Return, Sharpe, ReturnOverDrawdown, ProfitFactor, ExcessReturn }

/// <summary>Bir coin için backtest sonucu.</summary>
public class MultiCoinRow
{
    public string Symbol { get; set; } = "";
    public int Bars { get; set; }
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public int Trades { get; set; }
    public double ReturnPct { get; set; }
    public double BuyHoldPct { get; set; }
    /// <summary>Stratejinin al-tut'a göre farkı (yüzde puan).</summary>
    public double ExcessPct => ReturnPct - BuyHoldPct;
    public double MaxDrawdownPct { get; set; }
    public double WinRatePct { get; set; }
    public double ProfitFactor { get; set; }
    public double Sharpe { get; set; }
    public int Liquidations { get; set; }
    public double Funding { get; set; }
    /// <summary>İstenen döneme göre geçmişi kısa (coin sonradan listelenmiş).</summary>
    public bool ShortHistory { get; set; }
    /// <summary>Veri alınamadı ya da yetersiz: sıralamaya girmez.</summary>
    public string? Error { get; set; }
    public bool Ok => Error == null;
}

public class MultiCoinSummary
{
    public int Tested { get; init; }
    public int Failed { get; init; }
    public int Profitable { get; init; }
    public int BeatBuyHold { get; init; }
    public double MedianReturn { get; init; }
    public double AverageReturn { get; init; }
    public double MedianDrawdown { get; init; }
}

/// <summary>
/// Çoklu coin taraması: aynı strateji ve ayarlarla birçok coinde backtest yapar ve sonuçları sıralar.
/// Stratejinin tek bir coine özel mi, genel mi çalıştığını görmeye yarar.
/// </summary>
public static class MultiCoinScan
{
    public const int MinBars = 200;

    /// <summary>Tek coin için backtest (saf fonksiyon).</summary>
    public static MultiCoinRow Evaluate(StrategyDefinition def, string symbol, IReadOnlyList<Candle> candles,
        BacktestSettings settings, DateTime? requestedFromUtc = null)
    {
        var row = new MultiCoinRow { Symbol = symbol, Bars = candles.Count };
        if (candles.Count < MinBars)
        {
            row.Error = candles.Count == 0 ? "veri yok" : $"yetersiz veri ({candles.Count} mum)";
            return row;
        }
        row.From = candles[0].OpenTime;
        row.To = candles[^1].OpenTime;
        if (requestedFromUtc is { } req)
        {
            var span = BacktestEngine.DetectBarSpan(candles);
            row.ShortHistory = row.From - req > TimeSpan.FromTicks(Math.Max(span.Ticks * 5, TimeSpan.FromDays(2).Ticks));
        }

        var list = candles as List<Candle> ?? candles.ToList();
        var targets = new RuleBasedStrategy(def).GenerateTargets(list);
        var r = new BacktestEngine().Run(list, targets, settings.ForStrategy(def));
        row.Trades = r.Trades.Count;
        row.ReturnPct = Math.Round((double)r.TotalReturnPct, 2);
        row.BuyHoldPct = candles[0].Close == 0 ? 0 : Math.Round((double)(candles[^1].Close / candles[0].Close - 1) * 100, 2);
        row.MaxDrawdownPct = Math.Round((double)r.MaxDrawdownPct, 2);
        row.WinRatePct = Math.Round((double)r.WinRatePct, 1);
        row.ProfitFactor = (double)r.ProfitFactor;
        row.Sharpe = Math.Round(r.Sharpe, 2);
        row.Liquidations = r.Liquidations;
        row.Funding = Math.Round((double)-r.Trades.Sum(t => t.Funding), 2);
        return row;
    }

    public static double Score(MultiCoinRow r, MultiCoinMetric m) => m switch
    {
        MultiCoinMetric.Sharpe => r.Sharpe,
        MultiCoinMetric.ReturnOverDrawdown => r.ReturnPct / Math.Max(1.0, Math.Abs(r.MaxDrawdownPct)),
        MultiCoinMetric.ProfitFactor => r.ProfitFactor,
        MultiCoinMetric.ExcessReturn => r.ExcessPct,
        _ => r.ReturnPct
    };

    /// <summary>
    /// Sıralama: hatasız ve yeterli işlemi olanlar ölçüte göre önce, az işlemliler sonra, hatalılar en sonda.
    /// </summary>
    public static List<MultiCoinRow> Rank(IEnumerable<MultiCoinRow> rows, MultiCoinMetric metric, int minTrades) =>
        rows.OrderBy(r => !r.Ok ? 2 : r.Trades < minTrades ? 1 : 0)
            .ThenByDescending(r => r.Ok ? Score(r, metric) : double.MinValue)
            .ThenBy(r => r.Symbol, StringComparer.Ordinal)
            .ToList();

    public static MultiCoinSummary Summarize(IReadOnlyCollection<MultiCoinRow> rows)
    {
        var ok = rows.Where(r => r.Ok).ToList();
        return new MultiCoinSummary
        {
            Tested = ok.Count,
            Failed = rows.Count - ok.Count,
            Profitable = ok.Count(r => r.ReturnPct > 0),
            BeatBuyHold = ok.Count(r => r.ExcessPct > 0),
            MedianReturn = Median(ok.Select(r => r.ReturnPct)),
            AverageReturn = ok.Count == 0 ? 0 : Math.Round(ok.Average(r => r.ReturnPct), 2),
            MedianDrawdown = Median(ok.Select(r => r.MaxDrawdownPct))
        };
    }

    private static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToList();
        if (v.Count == 0) return 0;
        return Math.Round(v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2, 2);
    }

    /// <summary>
    /// Tüm coinleri tarar. Veriler sırayla indirilir (önbellek veritabanına aynı anda yazılmasın diye),
    /// backtestler ise indirme sürerken arka planda paralel çalışır.
    /// </summary>
    public static async Task<List<MultiCoinRow>> RunAsync(StrategyDefinition def, IReadOnlyList<string> symbols,
        Func<string, CancellationToken, Task<List<Candle>>> loadCandles, BacktestSettings settings, DateTime requestedFromUtc,
        IProgress<(int Done, int Total, string Symbol)>? progress, CancellationToken ct)
    {
        var tasks = new List<Task<MultiCoinRow>>();
        int done = 0;
        foreach (var sym in symbols)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((Volatile.Read(ref done), symbols.Count, sym));
            List<Candle> candles;
            try { candles = await loadCandles(sym, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                tasks.Add(Task.FromResult(new MultiCoinRow { Symbol = sym, Error = "veri alınamadı: " + ex.Message }));
                Interlocked.Increment(ref done);
                continue;
            }
            var s = settings.Clone();
            tasks.Add(Task.Run(() =>
            {
                try { return Evaluate(def, sym, candles, s, requestedFromUtc); }
                catch (Exception ex) { return new MultiCoinRow { Symbol = sym, Bars = candles.Count, Error = "backtest hatası: " + ex.Message }; }
                finally { Interlocked.Increment(ref done); }
            }, ct));
        }
        var rows = await Task.WhenAll(tasks);
        progress?.Report((symbols.Count, symbols.Count, ""));
        return rows.ToList();
    }

    // ------------------------------------------------------------ coin listesi

    private static readonly HashSet<string> StableBases = new(StringComparer.Ordinal)
    {
        "USDC", "FDUSD", "TUSD", "BUSD", "DAI", "USDP", "PAX", "USDD", "UST", "USTC", "PYUSD", "USDE", "USD1", "RLUSD",
        "EUR", "EURI", "AEUR", "GBP", "TRY", "BRL", "AUD", "JPY", "RUB", "UAH", "ZAR", "PLN", "ARS", "BIDR", "IDRT", "BKRW", "XUSD", "BFUSD"
    };

    /// <summary>Kaldıraçlı token (BTCUP, ETHDOWN, BULL/BEAR) mı?</summary>
    public static bool IsLeveragedToken(string baseAsset) =>
        baseAsset.Length > 2 && (baseAsset.EndsWith("UP", StringComparison.Ordinal) && baseAsset != "JUP" && baseAsset != "SUP"
                                 || baseAsset.EndsWith("DOWN", StringComparison.Ordinal)
                                 || baseAsset.EndsWith("BULL", StringComparison.Ordinal)
                                 || baseAsset.EndsWith("BEAR", StringComparison.Ordinal));

    /// <summary>
    /// 24 saatlik özetlerden, verilen kotasyon birimindeki (ör. USDT) en yüksek hacimli N çifti seçer.
    /// Sabit coinler, itibari paralar ve kaldıraçlı tokenlar elenir.
    /// </summary>
    public static List<string> TopByVolume(IEnumerable<MarketTicker> tickers, int count, string quote = "USDT") =>
        tickers.Where(t => t.Symbol.EndsWith(quote, StringComparison.Ordinal) && t.Symbol.Length > quote.Length)
               .Where(t => t.QuoteVolume > 0 && t.LastPrice > 0)
               .Where(t =>
               {
                   string b = t.Symbol[..^quote.Length];
                   return !StableBases.Contains(b) && !IsLeveragedToken(b);
               })
               .OrderByDescending(t => t.QuoteVolume)
               .Take(Math.Max(0, count))
               .Select(t => t.Symbol)
               .ToList();

    /// <summary>"btcusdt, ETHUSDT  sol" gibi serbest yazıyı sembol listesine çevirir.</summary>
    public static List<string> ParseSymbols(string text, string defaultQuote = "USDT") =>
        text.Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().ToUpperInvariant())
            .Where(s => s.Length >= 2 && s.All(char.IsLetterOrDigit))
            .Select(s => HasQuote(s, defaultQuote) ? s : s + defaultQuote)
            .Distinct()
            .ToList();

    private static readonly string[] KnownQuotes = { "USDT", "USDC", "FDUSD", "BTC", "ETH", "BNB", "TRY", "EUR" };

    private static bool HasQuote(string s, string defaultQuote) =>
        KnownQuotes.Append(defaultQuote).Any(q => s.Length >= q.Length + 2 && s.EndsWith(q, StringComparison.Ordinal));

    public static string FormatPct(double v) => v.ToString("0.00", CultureInfo.CurrentCulture);
}
