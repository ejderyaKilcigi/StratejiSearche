using System.Globalization;
using System.Text.Json;

namespace StratejiSearche.Core;

/// <summary>Bir sembolün son 24 saatlik özeti (Binance herkese açık veri).</summary>
public record MarketTicker(
    string Symbol, decimal LastPrice, decimal PriceChange, decimal PriceChangePercent,
    decimal HighPrice, decimal LowPrice, decimal Volume, decimal QuoteVolume);

/// <summary>İzleme listesi verisi: Binance 24 saatlik özetleri. API anahtarı gerekmez.</summary>
public class MarketDataService
{
    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("https://api.binance.com"),
        Timeout = TimeSpan.FromSeconds(20)
    };

    /// <summary>Birden fazla sembolün 24s özeti. Geçersiz semboller sessizce atlanır.</summary>
    public async Task<List<MarketTicker>> GetTickersAsync(IReadOnlyCollection<string> symbols, CancellationToken ct = default)
    {
        if (symbols.Count == 0) return new();
        var list = symbols.Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
        string json = JsonSerializer.Serialize(list);
        using var resp = await Http.GetAsync("/api/v3/ticker/24hr?symbols=" + Uri.EscapeDataString(json), ct);
        if (resp.IsSuccessStatusCode)
            return ParseTickers(await resp.Content.ReadAsStringAsync(ct));

        // Listede geçersiz bir sembol varsa Binance tüm isteği reddeder: tek tek dene
        var result = new List<MarketTicker>();
        foreach (var s in list)
        {
            var t = await GetTickerAsync(s, ct);
            if (t != null) result.Add(t);
        }
        return result;
    }

    /// <summary>Tek sembolün 24s özeti; sembol yoksa null.</summary>
    public async Task<MarketTicker?> GetTickerAsync(string symbol, CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync("/api/v3/ticker/24hr?symbol=" + Uri.EscapeDataString(symbol.Trim().ToUpperInvariant()), ct);
        if (!resp.IsSuccessStatusCode) return null;
        return ParseTickers("[" + await resp.Content.ReadAsStringAsync(ct) + "]").FirstOrDefault();
    }

    public static List<MarketTicker> ParseTickers(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new List<MarketTicker>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            result.Add(new MarketTicker(
                e.GetProperty("symbol").GetString()!,
                Dec(e, "lastPrice"), Dec(e, "priceChange"), Dec(e, "priceChangePercent"),
                Dec(e, "highPrice"), Dec(e, "lowPrice"), Dec(e, "volume"), Dec(e, "quoteVolume")));
        }
        return result;
    }

    private static decimal Dec(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? decimal.Parse(v.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
            : 0m;
}

/// <summary>Piyasa takibi grafiğindeki bir gösterge ve görünüm ayarları.</summary>
public class ChartIndicator
{
    public Operand Op { get; set; } = Operand.Of(IndicatorKind.Ema, 20);
    public bool Visible { get; set; } = true;
    /// <summary>Çizgi kalınlığı (piksel).</summary>
    public float Width { get; set; } = 1.6f;
    /// <summary>Çizilen her çıktının rengi, "#RRGGBB". Eksikse varsayılan renk kullanılır.</summary>
    public List<string> Colors { get; set; } = new();
}

/// <summary>Piyasa takibi penceresinin kaydedilen ayarları.</summary>
public class MarketWatchSettings
{
    public class Group
    {
        public string Name { get; set; } = "";
        public List<string> Symbols { get; set; } = new();
    }

    public List<Group> Groups { get; set; } = new()
    {
        new() { Name = "KRİPTO (USDT)", Symbols = { "BTCUSDT", "ETHUSDT", "BNBUSDT", "SOLUSDT", "XRPUSDT", "DOGEUSDT", "ADAUSDT", "AVAXUSDT" } },
        new() { Name = "BTC ÇİFTLERİ", Symbols = { "ETHBTC", "SOLBTC", "BNBBTC" } },
    };

    public string Symbol { get; set; } = "BTCUSDT";
    public string Interval { get; set; } = "1h";
    public int VisibleBars { get; set; } = 200;
    /// <summary>Grafikteki göstergeler (sıra, görünürlük, renk ve kalınlık ile).</summary>
    public List<ChartIndicator> ChartIndicators { get; set; } = new();

    /// <summary>Eski sürümün kaydı (sadece okuma, ilk açılışta ChartIndicators'a taşınır).</summary>
    public List<Operand>? Indicators { get; set; }

    private static List<ChartIndicator> Defaults() => new()
    {
        new() { Op = Operand.Of(IndicatorKind.Ema, 20), Colors = { "#1F77B4" } },
        new() { Op = Operand.Of(IndicatorKind.Ema, 50), Colors = { "#FF7F0E" } },
        new() { Op = Operand.Of(IndicatorKind.Rsi, 14), Colors = { "#9467BD" } },
    };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "marketwatch.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static MarketWatchSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<MarketWatchSettings>(File.ReadAllText(FilePath), Options) ?? new();
                if (s.ChartIndicators.Count == 0 && s.Indicators is { Count: > 0 })
                    s.ChartIndicators = s.Indicators.Select(o => new ChartIndicator { Op = o }).ToList();
                s.Indicators = null;
                return s;
            }
        }
        catch { /* bozuk dosya: varsayılanlar */ }
        return new() { ChartIndicators = Defaults() };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch { /* kaydedilemezse sadece bu oturumda geçerli */ }
    }

    /// <summary>Osilatörler için yaygın kullanılan yatay seviye çizgileri (ör. RSI 30/70).</summary>
    public static double[] GuideLevels(IndicatorKind k) => k switch
    {
        IndicatorKind.Rsi => new[] { 30.0, 70.0 },
        IndicatorKind.Stochastic or IndicatorKind.Mfi => new[] { 20.0, 80.0 },
        IndicatorKind.WilliamsR => new[] { -20.0, -80.0 },
        IndicatorKind.Cci => new[] { -100.0, 100.0 },
        IndicatorKind.Adx => new[] { 25.0 },
        IndicatorKind.Macd or IndicatorKind.Roc => new[] { 0.0 },
        _ => Array.Empty<double>()
    };
}
