using System.Globalization;
using System.Text.Json;

namespace StratejiSearche.Core;

/// <summary>Cüzdandaki bir alım: hangi coin, ne kadar, kaçtan alındı.</summary>
public class WalletHolding
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Binance çifti, ör. BTCUSDT. Kâr/zarar bu çiftin karşı varlığı (USDT) cinsindendir.</summary>
    public string Symbol { get; set; } = "BTCUSDT";
    public decimal Quantity { get; set; }
    /// <summary>Birim alış fiyatı (karşı varlık cinsinden).</summary>
    public decimal BuyPrice { get; set; }
    public string Note { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;

    public decimal Cost => Quantity * BuyPrice;
}

/// <summary>Bir alımın güncel fiyatla değerlendirmesi. Fiyat bilinmiyorsa değer ve kâr/zarar null'dır.</summary>
public record HoldingPnl(WalletHolding Holding, decimal? Price, decimal Cost, decimal? Value, decimal? Pnl, double? PnlPct);

/// <summary>Bir karşı varlık (USDT, TRY...) için toplamlar. Yalnızca fiyatı bilinen alımlar toplama girer.</summary>
public record WalletTotal(string Quote, decimal Cost, decimal Value, decimal Pnl, double? PnlPct, int Count, int Missing);

/// <summary>Cüzdan kâr/zarar hesabı (saf fonksiyonlar, test edilebilir).</summary>
public static class WalletCalculator
{
    /// <summary>Çiftin sonunda aranan karşı varlıklar (uzundan kısaya).</summary>
    public static readonly string[] Quotes =
        { "FDUSD", "USDT", "USDC", "TUSD", "BUSD", "TRY", "EUR", "BTC", "ETH", "BNB" };

    /// <summary>
    /// Kullanıcının yazdığı coini Binance çiftine çevirir: "btc" → BTCUSDT, "ETHTRY" → ETHTRY, "sol/usdt" → SOLUSDT.
    /// Boşsa null.
    /// </summary>
    public static string? NormalizeSymbol(string? input, string defaultQuote = "USDT")
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = new string(input.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (s.Length == 0) return null;
        return QuoteOf(s) != null ? s : s + defaultQuote;
    }

    /// <summary>Çiftin karşı varlığı (BTCUSDT → USDT). Bilinmiyorsa null.</summary>
    public static string? QuoteOf(string symbol)
    {
        foreach (var q in Quotes)
            if (symbol.Length > q.Length && symbol.EndsWith(q, StringComparison.Ordinal)) return q;
        return null;
    }

    /// <summary>Çiftin coin kısmı (BTCUSDT → BTC).</summary>
    public static string BaseOf(string symbol)
    {
        var q = QuoteOf(symbol);
        return q == null ? symbol : symbol[..^q.Length];
    }

    public static HoldingPnl Evaluate(WalletHolding h, decimal? price)
    {
        decimal cost = h.Cost;
        if (price is not { } p || p <= 0) return new HoldingPnl(h, null, cost, null, null, null);
        decimal value = h.Quantity * p;
        decimal pnl = value - cost;
        double? pct = cost > 0 ? (double)(pnl / cost) * 100 : null;
        return new HoldingPnl(h, p, cost, value, pnl, pct);
    }

    public static List<HoldingPnl> Evaluate(IEnumerable<WalletHolding> holdings, IReadOnlyDictionary<string, decimal> prices) =>
        holdings.Select(h => Evaluate(h, prices.TryGetValue(h.Symbol, out var p) ? p : null)).ToList();

    /// <summary>Karşı varlığa göre toplamlar (USDT ile TRY toplanmaz). Fiyatı olmayan alımlar Missing'de sayılır.</summary>
    public static List<WalletTotal> Totals(IEnumerable<HoldingPnl> rows)
    {
        return rows
            .GroupBy(r => QuoteOf(r.Holding.Symbol) ?? "?")
            .Select(g =>
            {
                var priced = g.Where(r => r.Value.HasValue).ToList();
                decimal cost = priced.Sum(r => r.Cost);
                decimal value = priced.Sum(r => r.Value!.Value);
                decimal pnl = value - cost;
                return new WalletTotal(g.Key, cost, value, pnl, cost > 0 ? (double)(pnl / cost) * 100 : null,
                    g.Count(), g.Count() - priced.Count);
            })
            .OrderByDescending(t => t.Cost)
            .ToList();
    }

    /// <summary>
    /// Sayıyı hem "1234,56" hem "1234.56" hem "1.234,56" / "1,234.56" yazımıyla okur.
    /// İki ayraç da varsa sondaki ondalıktır; tek tür ayraç bir kez geçiyorsa ondalık, birden çok geçiyorsa binlik sayılır.
    /// </summary>
    public static bool TryParseNumber(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace(" ", "").Replace(" ", "");
        int lastDot = s.LastIndexOf('.'), lastComma = s.LastIndexOf(',');
        if (lastDot >= 0 && lastComma >= 0)
        {
            char dec = lastDot > lastComma ? '.' : ',';
            char thou = dec == '.' ? ',' : '.';
            s = s.Replace(thou.ToString(), "").Replace(dec, '.');
        }
        else if (lastComma >= 0)
        {
            s = s.Count(c => c == ',') > 1 ? s.Replace(",", "") : s.Replace(',', '.');
        }
        else if (lastDot >= 0 && s.Count(c => c == '.') > 1)
        {
            s = s.Replace(".", "");
        }
        return decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>Cüzdanı %AppData%\StratejiSearche\wallet.json dosyasında saklar.</summary>
public static class WalletStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "wallet.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static List<WalletHolding> Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path)) return new();
            return JsonSerializer.Deserialize<List<WalletHolding>>(File.ReadAllText(path), Options) ?? new();
        }
        catch { return new(); }
    }

    public static void Save(IEnumerable<WalletHolding> holdings, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(holdings.ToList(), Options));
        File.Move(tmp, path, overwrite: true);
    }
}
