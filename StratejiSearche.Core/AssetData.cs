using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace StratejiSearche.Core;

/// <summary>Bir sembolün verisinin geldiği yer.</summary>
public enum AssetSource
{
    /// <summary>Binance spot (kripto çiftleri, ör. BTCUSDT).</summary>
    Binance,
    /// <summary>Yahoo Finance: Borsa İstanbul (THYAO.IS) ve yabancı borsa hisseleri (AAPL), endeksler, döviz.</summary>
    Yahoo,
    /// <summary>CoinGecko piyasa hakimiyeti yüzdesi (BTC.D, USDT.D...).</summary>
    Dominance
}

/// <summary>Arama kutusunda gösterilen öneri.</summary>
public record AssetSuggestion(string Symbol, string Name, string Exchange, AssetSource Source);

/// <summary>Sembol adlarını kaynağa göre ayırır ve yerel öneri listesini tutar.</summary>
public static class AssetCatalog
{
    /// <summary>
    /// Desteklenen kripto piyasa göstergeleri (hakimiyet yüzdeleri ve toplam piyasa değerleri).
    /// Key: CoinGecko'daki anahtar (yedek kaynak; boşsa CoinGecko'da yok). Veri TradingView'in CRYPTOCAP sembollerinden gelir.
    /// </summary>
    public static readonly (string Symbol, string Key, string Name)[] DominanceList =
    {
        ("BTC.D", "btc", "Bitcoin piyasa hakimiyeti (%)"),
        ("ETH.D", "eth", "Ethereum piyasa hakimiyeti (%)"),
        ("USDT.D", "usdt", "Tether (USDT) piyasa hakimiyeti (%)"),
        ("USDC.D", "usdc", "USD Coin piyasa hakimiyeti (%)"),
        ("BNB.D", "bnb", "BNB piyasa hakimiyeti (%)"),
        ("SOL.D", "sol", "Solana piyasa hakimiyeti (%)"),
        ("XRP.D", "xrp", "XRP piyasa hakimiyeti (%)"),
        ("OTHERS.D", "", "İlk 10 dışındaki coinlerin hakimiyeti (%)"),
        ("TOTAL", "", "Toplam kripto piyasa değeri (USD)"),
        ("TOTAL2", "", "BTC hariç toplam piyasa değeri (USD)"),
        ("TOTAL3", "", "BTC ve ETH hariç toplam piyasa değeri (USD)"),
    };

    private static readonly Regex BinanceLike = new(
        "^[A-Z0-9]{2,}(USDT|USDC|FDUSD|BTC|ETH|BNB|TRY|EUR|TUSD|DAI)$", RegexOptions.Compiled);

    private static volatile HashSet<string> _binance = new();
    private static volatile List<(string Symbol, string Base, string Quote)> _binanceList = new();
    private static Task? _loading;

    /// <summary>Yüklenmiş Binance spot çiftleri (liste henüz inmediyse boş).</summary>
    public static IReadOnlyList<(string Symbol, string Base, string Quote)> BinanceSymbols => _binanceList;

    /// <summary>Binance sembol listesi yüklendi mi?</summary>
    public static bool BinanceLoaded => _binance.Count > 0;

    /// <summary>Binance'te işlem gören spot çiftlerin listesini bir kez indirir (öneriler ve kaynak ayrımı için).</summary>
    public static Task EnsureBinanceSymbolsAsync()
    {
        if (BinanceLoaded) return Task.CompletedTask;
        lock (DominanceList)
        {
            if (_loading == null || _loading.IsFaulted) _loading = LoadBinanceAsync();
            return _loading;
        }
    }

    private static async Task LoadBinanceAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        string json = await http.GetStringAsync("https://api.binance.com/api/v3/exchangeInfo?symbolStatus=TRADING&showPermissionSets=false");
        SetBinanceSymbols(ParseExchangeInfo(json));
    }

    public static List<(string Symbol, string Base, string Quote)> ParseExchangeInfo(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<(string, string, string)>();
        foreach (var s in doc.RootElement.GetProperty("symbols").EnumerateArray())
            list.Add((s.GetProperty("symbol").GetString()!, s.GetProperty("baseAsset").GetString()!, s.GetProperty("quoteAsset").GetString()!));
        return list;
    }

    /// <summary>Binance sembol listesini ayarlar (testlerde de kullanılır).</summary>
    public static void SetBinanceSymbols(List<(string Symbol, string Base, string Quote)> list)
    {
        _binanceList = list;
        _binance = list.Select(x => x.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsDominance(string symbol) =>
        DominanceList.Any(d => string.Equals(d.Symbol, symbol.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string? DominanceKey(string symbol)
    {
        foreach (var d in DominanceList)
            if (string.Equals(d.Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return d.Key;
        return null;
    }

    /// <summary>Sembolün hangi kaynaktan okunacağı.</summary>
    public static AssetSource Classify(string symbol)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        if (IsDominance(symbol)) return AssetSource.Dominance;
        var set = _binance;
        if (set.Count > 0) return set.Contains(symbol) ? AssetSource.Binance : AssetSource.Yahoo;
        // liste henüz yüklenmedi: Binance çiftine benzeyen adlar Binance kabul edilir
        return BinanceLike.IsMatch(symbol) ? AssetSource.Binance : AssetSource.Yahoo;
    }

    private static readonly string[] LabQuotes = { "USDT", "USDC", "FDUSD", "BTC", "ETH", "BNB", "TRY", "EUR", "TUSD", "DAI" };

    /// <summary>
    /// Laboratuvara yazılan sembolü düzeltir. Kripto için "btc", "BTC/USDT", "avax" → BTCUSDT, AVAXUSDT.
    /// Hisse / endeks / hakimiyet sembollerine (ASELS.IS, AAPL, ^XU100, BTC.D) dokunmaz.
    /// </summary>
    public static string NormalizeLabSymbol(string text)
    {
        string raw = text.Trim().ToUpperInvariant();
        if (raw.Length == 0) return raw;
        if (IsDominance(raw) || raw.IndexOfAny(new[] { '.', '^', '=' }) >= 0) return raw;
        string t = raw.Replace("/", "").Replace("-", "").Replace(" ", "");
        var set = _binance;
        if (set.Count > 0)
        {
            if (set.Contains(t)) return t;
            if (set.Contains(t + "USDT")) return t + "USDT";
            return raw;   // Binance'te yok: hisse (AAPL, BRK-B) olarak Yahoo'dan okunur
        }
        if (!LabQuotes.Any(q => t.Length > q.Length && t.EndsWith(q, StringComparison.Ordinal))) t += "USDT";
        return t;
    }

    public static string SourceName(AssetSource s) => s switch
    {
        AssetSource.Binance => "Binance",
        AssetSource.Yahoo => "Yahoo Finance",
        _ => "TradingView"
    };

    /// <summary>Türkçe harfleri ASCII karşılığına çevirir (arama için: "türk hava" → "turk hava").</summary>
    public static string FoldTurkish(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            sb.Append(c switch
            {
                'ç' => 'c', 'Ç' => 'C', 'ğ' => 'g', 'Ğ' => 'G', 'ı' => 'i', 'İ' => 'I',
                'ö' => 'o', 'Ö' => 'O', 'ş' => 's', 'Ş' => 'S', 'ü' => 'u', 'Ü' => 'U',
                _ => c
            });
        return sb.ToString();
    }

    /// <summary>Yerel öneriler: hakimiyet sembolleri ve Binance çiftleri (önce tam eşleşme, sonra başı tutan, sonra içeren).</summary>
    public static List<AssetSuggestion> MatchLocal(string query, int max = 12)
    {
        string q = FoldTurkish(query.Trim()).ToUpperInvariant().Replace("/", "").Replace(" ", "");
        var result = new List<AssetSuggestion>();
        if (q.Length == 0) return result;

        var dominance = new List<AssetSuggestion>();
        bool domWords = q.Contains("DOM") || q.Contains("HAKIM");
        foreach (var d in DominanceList)
            if (domWords || d.Symbol.StartsWith(q, StringComparison.Ordinal) ||
                q.Length >= 4 && d.Symbol.Replace(".", "").StartsWith(q, StringComparison.Ordinal))
                dominance.Add(new AssetSuggestion(d.Symbol, d.Name, "TradingView", AssetSource.Dominance));

        int Rank((string Symbol, string Base, string Quote) x)
        {
            if (x.Symbol == q) return 0;
            if (x.Base == q) return x.Quote == "USDT" ? 1 : x.Quote is "TRY" or "USDC" or "FDUSD" or "BTC" ? 2 : 3;
            if (x.Symbol.StartsWith(q, StringComparison.Ordinal)) return x.Quote == "USDT" ? 4 : 5;
            if (x.Base.StartsWith(q, StringComparison.Ordinal)) return 6;
            if (q.Length >= 3 && x.Symbol.Contains(q, StringComparison.Ordinal)) return 7;
            return -1;
        }
        result.AddRange(_binanceList
            .Select(x => (x, r: Rank(x)))
            .Where(t => t.r >= 0)
            .OrderBy(t => t.r).ThenBy(t => t.x.Symbol.Length).ThenBy(t => t.x.Symbol, StringComparer.Ordinal)
            .Take(max)
            .Select(t => new AssetSuggestion(t.x.Symbol, $"{t.x.Base} / {t.x.Quote}", "Binance", AssetSource.Binance)));
        // hakimiyet: ".D" yazıldıysa en başta, değilse en iyi iki kripto eşleşmesinin ardından
        result.InsertRange(q.Contains('.') || domWords ? 0 : Math.Min(2, result.Count), dominance);
        return result.Take(max).ToList();
    }
}

/// <summary>
/// Yahoo Finance'in herkese açık (anahtarsız, resmi olmayan) uç noktaları: mumlar, son fiyat ve sembol arama.
/// Borsa İstanbul verisi yaklaşık 15 dakika gecikmelidir.
/// </summary>
public class YahooFinanceService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient { BaseAddress = new Uri("https://query1.finance.yahoo.com"), Timeout = TimeSpan.FromSeconds(20) };
        // tarayıcı kimliği olmadan Yahoo isteği reddediyor
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) StratejiSearche");
        return h;
    }

    /// <summary>Sembolün adı / borsası / para birimi (grafik başlığı için).</summary>
    public record Meta(string Symbol, string Name, string Exchange, string Currency);

    private static readonly Dictionary<string, Meta> MetaCache = new(StringComparer.OrdinalIgnoreCase);

    public static Meta? CachedMeta(string symbol)
    {
        lock (MetaCache) return MetaCache.TryGetValue(symbol, out var m) ? m : null;
    }

    /// <summary>Yahoo'nun desteklediği aralık ve her aralık için geriye gidilebilen en uzun süre.</summary>
    private static (string Yahoo, TimeSpan MaxBack, int AggregateTo) MapInterval(string interval) => interval switch
    {
        "1m" => ("1m", TimeSpan.FromDays(7), 0),
        "5m" => ("5m", TimeSpan.FromDays(59), 0),
        "15m" => ("15m", TimeSpan.FromDays(59), 0),
        "30m" => ("30m", TimeSpan.FromDays(59), 0),
        "1h" => ("60m", TimeSpan.FromDays(720), 0),
        "4h" => ("60m", TimeSpan.FromDays(720), 4),
        "1d" => ("1d", TimeSpan.FromDays(365 * 30), 0),
        "1w" => ("1wk", TimeSpan.FromDays(365 * 30), 0),
        _ => ("1d", TimeSpan.FromDays(365 * 30), 0)
    };

    /// <summary>startUtc–endUtc arasındaki mumlar (en sondaki devam eden mum dahil).</summary>
    public async Task<List<Candle>> GetCandlesAsync(string symbol, string interval, DateTime startUtc, DateTime endUtc, CancellationToken ct = default)
    {
        var (yi, maxBack, agg) = MapInterval(interval);
        var now = DateTime.UtcNow;
        if (startUtc < now - maxBack) startUtc = now - maxBack;
        if (endUtc > now.AddMinutes(5)) endUtc = now.AddMinutes(5);
        if (startUtc >= endUtc) startUtc = endUtc.AddDays(-1);
        long p1 = new DateTimeOffset(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        long p2 = new DateTimeOffset(DateTime.SpecifyKind(endUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        string url = $"/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval={yi}&period1={p1}&period2={p2}&includePrePost=false";
        using var resp = await Http.GetAsync(url, ct);
        string json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode && !json.Contains("\"chart\"")) resp.EnsureSuccessStatusCode();
        var (candles, meta) = ParseChart(json);
        if (meta != null) lock (MetaCache) MetaCache[symbol] = meta;
        if (agg > 0) candles = Aggregate(candles, TimeSpan.FromHours(agg));
        return candles.Where(c => c.OpenTime >= startUtc.AddTicks(-TimeSpan.FromHours(Math.Max(agg, 1)).Ticks)).ToList();
    }

    /// <summary>Yahoo grafik cevabını mumlara çevirir. Boş (null) satırlar atlanır.</summary>
    public static (List<Candle> Candles, Meta? Meta) ParseChart(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var chart = doc.RootElement.GetProperty("chart");
        if (chart.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            throw new InvalidOperationException(err.TryGetProperty("description", out var d) ? d.GetString() : "Yahoo hatası");
        var res = chart.GetProperty("result");
        if (res.ValueKind != JsonValueKind.Array || res.GetArrayLength() == 0) return (new(), null);
        var r = res[0];
        Meta? meta = null;
        if (r.TryGetProperty("meta", out var m))
            meta = new Meta(Str(m, "symbol"), FirstNonEmpty(Str(m, "longName"), Str(m, "shortName"), Str(m, "symbol")),
                Str(m, "fullExchangeName"), Str(m, "currency"));

        var list = new List<Candle>();
        if (!r.TryGetProperty("timestamp", out var ts) || ts.ValueKind != JsonValueKind.Array) return (list, meta);
        var q = r.GetProperty("indicators").GetProperty("quote")[0];
        var o = q.GetProperty("open"); var h = q.GetProperty("high"); var l = q.GetProperty("low");
        var c = q.GetProperty("close");
        q.TryGetProperty("volume", out var v);
        int n = ts.GetArrayLength();
        for (int i = 0; i < n; i++)
        {
            if (!Num(o, i, out var oo) || !Num(h, i, out var hh) || !Num(l, i, out var ll) || !Num(c, i, out var cc)) continue;
            Num(v, i, out var vv);
            var t = DateTimeOffset.FromUnixTimeSeconds(ts[i].GetInt64()).UtcDateTime;
            if (list.Count > 0 && list[^1].OpenTime == t) list.RemoveAt(list.Count - 1);   // son satır bazen tekrar gelir
            list.Add(new Candle(t, oo, hh, ll, cc, vv));
        }
        return (list, meta);
    }

    /// <summary>Saatlik mumları daha büyük zaman dilimine birleştirir (UTC'ye hizalı).</summary>
    public static List<Candle> Aggregate(List<Candle> src, TimeSpan span)
    {
        var res = new List<Candle>();
        foreach (var c in src)
        {
            var open = new DateTime(c.OpenTime.Ticks - c.OpenTime.Ticks % span.Ticks, DateTimeKind.Utc);
            if (res.Count > 0 && res[^1].OpenTime == open)
            {
                var p = res[^1];
                res[^1] = new Candle(open, p.Open, Math.Max(p.High, c.High), Math.Min(p.Low, c.Low), c.Close, p.Volume + c.Volume);
            }
            else res.Add(new Candle(open, c.Open, c.High, c.Low, c.Close, c.Volume));
        }
        return res;
    }

    /// <summary>Son fiyat ve günlük değişim.</summary>
    public async Task<MarketTicker?> GetTickerAsync(string symbol, CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync($"/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d&range=5d", ct);
        if (!resp.IsSuccessStatusCode) return null;
        try { return ParseTicker(symbol, await resp.Content.ReadAsStringAsync(ct)); }
        catch { return null; }
    }

    public static MarketTicker? ParseTicker(string symbol, string json)
    {
        var (candles, meta) = ParseChart(json);
        if (meta != null) lock (MetaCache) MetaCache[symbol] = meta;
        using var doc = JsonDocument.Parse(json);
        var m = doc.RootElement.GetProperty("chart").GetProperty("result")[0].GetProperty("meta");
        if (!m.TryGetProperty("regularMarketPrice", out var pe) || pe.ValueKind != JsonValueKind.Number) return null;
        decimal price = pe.GetDecimal();
        decimal pct, chg;
        if (m.TryGetProperty("regularMarketChangePercent", out var pc) && pc.ValueKind == JsonValueKind.Number)
        {
            pct = pc.GetDecimal();
            decimal prev = pct == -100 ? 0 : price / (1 + pct / 100);
            chg = price - prev;
        }
        else
        {
            // önceki günün kapanışı: son mum bugünse bir önceki mum
            decimal prev = candles.Count >= 2 ? candles[^2].Close : DecOr(m, "chartPreviousClose", price);
            chg = price - prev;
            pct = prev != 0 ? chg / prev * 100 : 0;
        }
        decimal hi = DecOr(m, "regularMarketDayHigh", candles.Count > 0 ? candles[^1].High : price);
        decimal lo = DecOr(m, "regularMarketDayLow", candles.Count > 0 ? candles[^1].Low : price);
        decimal vol = DecOr(m, "regularMarketVolume", 0);
        return new MarketTicker(symbol, price, Math.Round(chg, 6), Math.Round(pct, 4), hi, lo, vol, vol * price);
    }

    /// <summary>Hisse / endeks / döviz araması (yazılan harflere göre öneri).</summary>
    public async Task<List<AssetSuggestion>> SearchAsync(string query, CancellationToken ct = default)
    {
        string q = AssetCatalog.FoldTurkish(query.Trim());
        if (q.Length == 0) return new();
        string url = "/v1/finance/search?q=" + Uri.EscapeDataString(q) + "&quotesCount=10&newsCount=0&listsCount=0&lang=tr-TR&region=TR";
        using var resp = await Http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return new();
        return ParseSearch(await resp.Content.ReadAsStringAsync(ct));
    }

    public static List<AssetSuggestion> ParseSearch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<AssetSuggestion>();
        if (!doc.RootElement.TryGetProperty("quotes", out var qs)) return list;
        foreach (var e in qs.EnumerateArray())
        {
            string sym = Str(e, "symbol");
            string type = Str(e, "quoteType");
            if (sym.Length == 0 || type is "OPTION" or "CRYPTOCURRENCY") continue;   // kripto zaten Binance'ten
            string name = FirstNonEmpty(Str(e, "longname"), Str(e, "shortname"), sym).Trim();
            string exch = FirstNonEmpty(Str(e, "exchDisp"), Str(e, "exchange"));
            string typeTr = type switch
            {
                "EQUITY" => "Hisse", "ETF" => "ETF", "INDEX" => "Endeks", "CURRENCY" => "Döviz",
                "FUTURE" => "Vadeli", "MUTUALFUND" => "Fon", _ => type
            };
            list.Add(new AssetSuggestion(sym, name, $"{exch} · {typeTr}", AssetSource.Yahoo));
        }
        // Borsa İstanbul hisseleri öne
        return list.OrderBy(x => x.Symbol.EndsWith(".IS", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string FirstNonEmpty(params string[] s) => s.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";

    private static decimal DecOr(JsonElement e, string name, decimal fallback) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : fallback;

    private static bool Num(JsonElement arr, int i, out decimal value)
    {
        value = 0;
        if (arr.ValueKind != JsonValueKind.Array || i >= arr.GetArrayLength()) return false;
        var x = arr[i];
        if (x.ValueKind != JsonValueKind.Number) return false;
        double d = x.GetDouble();
        if (!double.IsFinite(d)) return false;
        value = (decimal)d;
        return true;
    }
}

/// <summary>
/// Piyasa hakimiyeti (BTC.D, USDT.D...) CoinGecko'nun ücretsiz /global ucundan okunur.
/// Ücretsiz uç sadece anlık değeri verdiği için geçmiş, uygulama açıkken alınan ölçümlerden
/// yerel olarak biriktirilir (SQLite) ve mumlar bu ölçümlerden oluşturulur.
/// </summary>
public class DominanceService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _fetchedUtc = DateTime.MinValue;
    private static Dictionary<string, decimal> _last = new();

    /// <summary>CoinGecko'ya en sık bu aralıkla gidilir (ücretsiz kullanım sınırı için).</summary>
    public static TimeSpan MinRefresh { get; set; } = TimeSpan.FromSeconds(60);

    private readonly string _connStr;

    public DominanceService(string? dbPath = null)
    {
        dbPath ??= CandleRepository.DbPath;
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connStr = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = @"CREATE TABLE IF NOT EXISTS dominance(
            symbol TEXT NOT NULL, ts INTEGER NOT NULL, value REAL NOT NULL, PRIMARY KEY(symbol, ts));";
        cmd.ExecuteNonQuery();
    }

    private static HttpClient CreateClient()
    {
        var h = new HttpClient { BaseAddress = new Uri("https://api.coingecko.com"), Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("StratejiSearche");
        return h;
    }

    /// <summary>Anlık hakimiyet yüzdeleri (sembol → yüzde). Önbellek tazeyse CoinGecko'ya gidilmez.</summary>
    public async Task<Dictionary<string, decimal>> GetCurrentAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (DateTime.UtcNow - _fetchedUtc < MinRefresh && _last.Count > 0) return _last;
            using var resp = await Http.GetAsync("/api/v3/global", ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (_last.Count > 0) return _last;   // sınır aşıldıysa son değerle devam
                resp.EnsureSuccessStatusCode();
            }
            var (values, updated) = ParseGlobal(await resp.Content.ReadAsStringAsync(ct));
            _last = values;
            _fetchedUtc = DateTime.UtcNow;
            Record(values, updated);
            return _last;
        }
        finally { Gate.Release(); }
    }

    public static (Dictionary<string, decimal> Values, DateTime UpdatedUtc) ParseGlobal(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        var pct = data.GetProperty("market_cap_percentage");
        var d = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sym, key, _) in AssetCatalog.DominanceList)
            if (key.Length > 0 && pct.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number) d[sym] = Math.Round(v.GetDecimal(), 4);
        var updated = data.TryGetProperty("updated_at", out var u) && u.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeSeconds(u.GetInt64()).UtcDateTime
            : DateTime.UtcNow;
        return (d, updated);
    }

    /// <summary>Ölçümleri yerel geçmişe yazar.</summary>
    public void Record(Dictionary<string, decimal> values, DateTime utc)
    {
        long ts = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR IGNORE INTO dominance(symbol, ts, value) VALUES($s,$t,$v)";
        var ps = cmd.Parameters.Add("$s", SqliteType.Text);
        var pt = cmd.Parameters.Add("$t", SqliteType.Integer);
        var pv = cmd.Parameters.Add("$v", SqliteType.Real);
        foreach (var (s, v) in values)
        {
            ps.Value = s.ToUpperInvariant(); pt.Value = ts; pv.Value = (double)v;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private List<(DateTime T, decimal V)> LoadPoints(string symbol, DateTime fromUtc)
    {
        long from = new DateTimeOffset(DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var list = new List<(DateTime, decimal)>();
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT ts, value FROM dominance WHERE symbol=$s AND ts>=$f ORDER BY ts";
        cmd.Parameters.AddWithValue("$s", symbol.ToUpperInvariant());
        cmd.Parameters.AddWithValue("$f", from);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)).UtcDateTime, (decimal)r.GetDouble(1)));
        return list;
    }

    /// <summary>Biriktirilen ölçümlerden mumlar (en sondaki devam eden mum dahil).</summary>
    public async Task<List<Candle>> GetCandlesAsync(string symbol, TimeSpan span, DateTime startUtc, CancellationToken ct = default)
    {
        try { await GetCurrentAsync(ct); } catch when (!ct.IsCancellationRequested) { /* ağ yoksa kayıtlı geçmişle devam */ }
        return BuildCandles(LoadPoints(symbol, startUtc), span);
    }

    /// <summary>Zaman sıralı ölçümleri mumlara böler. Her mumun açılışı bir önceki mumun kapanışıdır (boşluk kalmasın).</summary>
    public static List<Candle> BuildCandles(List<(DateTime T, decimal V)> points, TimeSpan span)
    {
        var res = new List<Candle>();
        foreach (var (t, v) in points)
        {
            var open = new DateTime(t.Ticks - t.Ticks % span.Ticks, DateTimeKind.Utc);
            if (res.Count > 0 && res[^1].OpenTime == open)
            {
                var p = res[^1];
                res[^1] = new Candle(open, p.Open, Math.Max(p.High, v), Math.Min(p.Low, v), v, 0);
            }
            else
            {
                decimal o = res.Count > 0 ? res[^1].Close : v;
                res.Add(new Candle(open, o, Math.Max(o, v), Math.Min(o, v), v, 0));
            }
        }
        return res;
    }

    /// <summary>Anlık değer ve 24 saatlik değişim (24 saat önceki ölçüme göre; yoksa en eski ölçüme göre).</summary>
    public async Task<MarketTicker?> GetTickerAsync(string symbol, CancellationToken ct = default)
    {
        var cur = await GetCurrentAsync(ct);
        if (!cur.TryGetValue(symbol, out var v)) return null;
        var pts = LoadPoints(symbol, DateTime.UtcNow.AddHours(-24.5));
        decimal prev = pts.Count > 0 ? pts[0].V : v;
        decimal hi = pts.Count > 0 ? Math.Max(v, pts.Max(p => p.V)) : v;
        decimal lo = pts.Count > 0 ? Math.Min(v, pts.Min(p => p.V)) : v;
        decimal chg = v - prev;
        return new MarketTicker(symbol.ToUpperInvariant(), v, chg, prev != 0 ? Math.Round(chg / prev * 100, 4) : 0, hi, lo, 0, 0);
    }

    /// <summary>Yerel geçmişin ne zamandan beri tutulduğu (yoksa null).</summary>
    public DateTime? HistoryStart(string symbol)
    {
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT MIN(ts) FROM dominance WHERE symbol=$s";
        cmd.Parameters.AddWithValue("$s", symbol.ToUpperInvariant());
        var v = cmd.ExecuteScalar();
        return v == null || v is DBNull ? null : DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(v)).UtcDateTime;
    }
}

/// <summary>
/// Kaynağa göre doğru servise yönlendiren mum verisi: Binance, Yahoo Finance (BIST / yabancı hisse) ve hakimiyet.
/// </summary>
public class AssetDataService : ILiveCandleSource
{
    private readonly BinanceDataService _binance = new();
    private readonly YahooFinanceService _yahoo = new();
    private readonly Lazy<DominanceService> _dominance = new(() => new DominanceService());

    public YahooFinanceService Yahoo => _yahoo;
    public DominanceService Dominance => _dominance.Value;

    /// <summary>startUtc'den itibaren mumlar; en sonda devam eden mum olabilir.</summary>
    public Task<List<Candle>> GetCandlesAsync(string symbol, string interval, DateTime startUtc, DateTime endUtc, CancellationToken ct = default)
    {
        var span = AlertEvaluator.IntervalSpan(interval);
        return AssetCatalog.Classify(symbol) switch
        {
            AssetSource.Yahoo => _yahoo.GetCandlesAsync(symbol, interval, startUtc, endUtc, ct),
            AssetSource.Dominance => GetDominanceCandlesAsync(symbol, interval, span, startUtc, ct),
            _ => _binance.GetCandlesAsync(symbol, interval, startUtc, endUtc, ct)
        };
    }

    private readonly TradingViewService _tv = new();

    /// <summary>Hakimiyet / toplam piyasa değeri: TradingView; ulaşılamazsa CoinGecko'dan biriktirilen yerel geçmiş.</summary>
    private async Task<List<Candle>> GetDominanceCandlesAsync(string symbol, string interval, TimeSpan span, DateTime startUtc, CancellationToken ct)
    {
        try
        {
            var list = await _tv.GetCandlesAsync(symbol, interval, startUtc, ct);
            if (list.Count > 0) return list;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { /* yedek kaynağa geç */ }
        if (AssetCatalog.DominanceKey(symbol) is not { Length: > 0 }) return new();
        return await _dominance.Value.GetCandlesAsync(symbol, span, startUtc, ct);
    }

    /// <summary>
    /// Strateji testi (backtest, tarama, walk-forward) için geçmiş: startUtc'den bugüne, yalnızca kapanmış mumlar.
    /// Binance çiftleri yerel önbellekten (CandleRepository), hisse / endeks (Yahoo) ve hakimiyet (TradingView) doğrudan indirilir.
    /// Yahoo gün içi aralıklarda geriye sınırlı veri verir (15m/30m ~60 gün, 1h/4h ~2 yıl).
    /// </summary>
    public async Task<List<Candle>> GetBacktestCandlesAsync(CandleRepository repo, string symbol, string interval, DateTime startUtc,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var source = AssetCatalog.Classify(symbol);
        if (source == AssetSource.Binance)
            return await repo.GetCandlesAsync(symbol, interval, startUtc, progress, ct);
        progress?.Report($"{symbol} {interval}: {AssetCatalog.SourceName(source)} verisi indiriliyor...");
        var span = AlertEvaluator.IntervalSpan(interval);
        var now = DateTime.UtcNow;
        var all = await GetCandlesAsync(symbol, interval, startUtc, now + span, ct);
        return ClosedSince(all, startUtc, span, now);
    }

    /// <summary>startUtc'den sonra açılmış ve kapanmış mumlar.</summary>
    public static List<Candle> ClosedSince(IEnumerable<Candle> candles, DateTime startUtc, TimeSpan span, DateTime nowUtc) =>
        candles.Where(c => c.OpenTime >= startUtc && c.OpenTime + span <= nowUtc).ToList();

    /// <summary>
    /// Yıllık mum sayısını veriden tahmin eder (Sharpe yıllıklaştırması için). Borsalar 7/24 açık olmadığından
    /// hisselerde sabit kripto değerleri (ör. günlükte 365) fazla gelir; BIST günlükte ~250 çıkar.
    /// Veri bir aydan kısaysa fallback döner.
    /// </summary>
    public static double EstimatePeriodsPerYear(IReadOnlyList<Candle> candles, double fallback)
    {
        if (candles.Count < 20) return fallback;
        double days = (candles[^1].OpenTime - candles[0].OpenTime).TotalDays;
        if (days < 30) return fallback;
        return Math.Min(fallback, (candles.Count - 1) / (days / 365.25));
    }

    public Task<List<Candle>> GetSinceAsync(string symbol, string interval, TimeSpan span, DateTime fromOpenUtc, CancellationToken ct) =>
        GetCandlesAsync(symbol, interval, fromOpenUtc, DateTime.UtcNow + span, ct);

    /// <summary>
    /// Borsalar 7/24 açık değil: istenen mum sayısına ulaşmak için takvimde ne kadar geriye gidilmeli.
    /// Günlükte yılda ~252 işlem günü (×1,6); gün içinde günde ~8 saat ve hafta sonu tatili (×5).
    /// Yahoo'nun geriye gidiş sınırı yine geçerlidir.
    /// </summary>
    public static double YahooRangeFactor(string interval) => interval switch
    {
        "1d" => 1.6,
        "1w" => 1.1,
        _ => 5.0
    };

    /// <summary>
    /// Grafik geçmişi: sadece kapanmış mumlar. Binance verisi yerel önbellekten (CandleRepository) gelir,
    /// diğer kaynaklar her seferinde indirilir.
    /// </summary>
    public async Task<List<Candle>> GetHistoryAsync(CandleRepository repo, string symbol, string interval, DateTime startUtc, CancellationToken ct = default)
    {
        if (AssetCatalog.Classify(symbol) == AssetSource.Binance)
            return await repo.GetCandlesAsync(symbol, interval, startUtc, null, ct);
        var span = AlertEvaluator.IntervalSpan(interval);
        var now = DateTime.UtcNow;
        if (AssetCatalog.Classify(symbol) == AssetSource.Yahoo)
            startUtc = now - TimeSpan.FromTicks((long)((now - startUtc).Ticks * YahooRangeFactor(interval)));
        var all = await GetCandlesAsync(symbol, interval, startUtc, now + span, ct);
        return all.Where(c => c.OpenTime + span <= now).ToList();
    }
}
