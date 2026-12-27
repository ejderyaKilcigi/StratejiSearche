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

    private readonly YahooFinanceService _yahoo = new();
    private readonly TradingViewService _tv = new();
    private readonly Lazy<DominanceService> _dominance = new(() => new DominanceService());

    /// <summary>
    /// Birden fazla sembolün özeti. Binance çiftleri tek istekle, Yahoo Finance hisseleri ve
    /// hakimiyet (BTC.D...) değerleri kendi kaynaklarından alınır. Geçersiz semboller sessizce atlanır.
    /// </summary>
    public async Task<List<MarketTicker>> GetTickersAsync(IReadOnlyCollection<string> symbols, CancellationToken ct = default)
    {
        var all = symbols.Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
        var bySource = all.ToLookup(AssetCatalog.Classify);
        var others = bySource[AssetSource.Yahoo].Concat(bySource[AssetSource.Dominance]).ToList();
        var binanceTask = GetBinanceTickersAsync(bySource[AssetSource.Binance].ToList(), ct);
        var otherTasks = others.Select(s => SafeTickerAsync(s, ct)).ToList();
        var result = await binanceTask;
        foreach (var t in await Task.WhenAll(otherTasks)) if (t != null) result.Add(t);
        return result;
    }

    private async Task<MarketTicker?> SafeTickerAsync(string symbol, CancellationToken ct)
    {
        try { return await GetTickerAsync(symbol, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    private async Task<List<MarketTicker>> GetBinanceTickersAsync(List<string> list, CancellationToken ct)
    {
        if (list.Count == 0) return new();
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

    /// <summary>Borsadaki tüm çiftlerin 24s özeti (çoklu coin taraması için en hacimli coinleri seçmeye yarar).</summary>
    public async Task<List<MarketTicker>> GetAllTickersAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync("/api/v3/ticker/24hr", ct);
        resp.EnsureSuccessStatusCode();
        return ParseTickers(await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Tek sembolün özeti (kaynağına göre); sembol yoksa null.</summary>
    public async Task<MarketTicker?> GetTickerAsync(string symbol, CancellationToken ct = default)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        switch (AssetCatalog.Classify(symbol))
        {
            case AssetSource.Yahoo: return await _yahoo.GetTickerAsync(symbol, ct);
            case AssetSource.Dominance:
                try
                {
                    var tv = await _tv.GetTickerAsync(symbol, ct);
                    if (tv != null) return tv;
                }
                catch (Exception) when (!ct.IsCancellationRequested) { /* yedek: CoinGecko */ }
                return AssetCatalog.DominanceKey(symbol) is { Length: > 0 } ? await _dominance.Value.GetTickerAsync(symbol, ct) : null;
        }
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
    /// <summary>Her çizginin kalınlığı. Eksikse <see cref="Width"/> kullanılır.</summary>
    public List<float> Widths { get; set; } = new();
    /// <summary>Her çizginin opaklığı (yüzde, 0-100). Eksikse 100.</summary>
    public List<int> Opacities { get; set; } = new();

    public float WidthOf(int output) => output < Widths.Count && Widths[output] > 0 ? Widths[output] : Width;
    public int OpacityOf(int output) => output < Opacities.Count ? Math.Clamp(Opacities[output], 0, 100) : 100;

    /// <summary>Boyanan alanlar. Eski kayıtlarda yoksa (null) göstergenin varsayılanı kullanılır.</summary>
    public List<AreaFill>? Fills { get; set; }

    /// <summary>Göstergenin varsayılan alan boyamaları (Ichimoku bulutu gibi).</summary>
    public static List<AreaFill> DefaultFills(IndicatorKind kind) => kind switch
    {
        IndicatorKind.Ichimoku => new() { new AreaFill { From = 2, To = 3, UpColor = "#26A69A", DownColor = "#EF5350", Opacity = 25 } },
        IndicatorKind.AlphaTrend => new() { new AreaFill { From = 0, To = 1, UpColor = "#26A69A", DownColor = "#EF5350", Opacity = 25 } },
        IndicatorKind.Awesome or IndicatorKind.SqueezeMomentum or IndicatorKind.Cmf =>
            new() { new AreaFill { From = 0, To = -1, Level = 0, UpColor = "#26A69A", DownColor = "#EF5350", Opacity = 35 } },
        _ => new()
    };

    /// <summary>Operandın varsayılan alanları: Pine göstergelerinde script'teki fill(...) çağrıları.</summary>
    public static List<AreaFill> DefaultFills(Operand op)
    {
        if (op.Kind != IndicatorKind.Pine) return DefaultFills(op.Kind);
        var s = PineLibrary.Script(op.Script);
        if (s == null) return new();
        return s.Fills.Where(f => f.From < s.Plots.Count && f.To < s.Plots.Count && f.From != f.To)
            .Select(f => new AreaFill { From = f.From, To = f.To, UpColor = f.Color ?? "#26A69A", DownColor = f.Color ?? "#EF5350", Opacity = 15 })
            .ToList();
    }
}

/// <summary>
/// Göstergenin iki çizgisi arasını ya da bir çizgi ile sabit seviye arasını boyar.
/// From çizgisi To'nun üstündeyken UpColor, altındayken DownColor kullanılır.
/// </summary>
public class AreaFill
{
    /// <summary>Göstergenin çizilen çıktılarından birinin sırası (0 = ilk çizgi).</summary>
    public int From { get; set; }
    /// <summary>Diğer çizginin sırası; -1 ise <see cref="Level"/> seviyesi kullanılır.</summary>
    public int To { get; set; } = -1;
    public double Level { get; set; }
    public string UpColor { get; set; } = "#26A69A";
    public string DownColor { get; set; } = "#EF5350";
    /// <summary>Opaklık yüzdesi: 0 tamamen şeffaf, 100 tamamen dolu.</summary>
    public int Opacity { get; set; } = 20;

    /// <summary>
    /// Değer aralığı: panelde <see cref="Min"/> ile <see cref="Max"/> arasındaki yatay bant UpColor ile boyanır
    /// (RSI'da 30-70 arası gibi). From, To, Level ve DownColor kullanılmaz.
    /// </summary>
    public bool Band { get; set; }
    /// <summary>Bandın alt değeri; null ise panelin altına kadar ("30 altı" gibi).</summary>
    public double? Min { get; set; }
    /// <summary>Bandın üst değeri; null ise panelin üstüne kadar ("70 üstü" gibi).</summary>
    public double? Max { get; set; }

    public AreaFill Copy() => (AreaFill)MemberwiseClone();

    public static AreaFill Range(double? min, double? max, string color) =>
        new() { Band = true, Min = min, Max = max, UpColor = color, DownColor = color };

    /// <summary>
    /// "Değer aralığı ekle" için sıradaki öneri. Kılavuz seviyeleri 30 / 70 olan göstergede sırayla
    /// 30-70 arası yeşil, 30 altı kırmızı, 70 üstü kırmızı; tek seviyede üstü yeşil, altı kırmızı.
    /// </summary>
    public static AreaFill NextRange(IEnumerable<AreaFill> existing, IEnumerable<double> guideLevels)
    {
        const string green = "#26A69A", red = "#EF5350";
        var g = guideLevels.OrderBy(v => v).ToList();
        if (g.Count == 0) return Range(0, 100, green);
        var order = g.Count == 1
            ? new[] { Range(g[0], null, green), Range(null, g[0], red) }
            : new[] { Range(g[0], g[^1], green), Range(null, g[0], red), Range(g[^1], null, red) };
        var bands = existing.Where(f => f.Band).ToList();
        return order.FirstOrDefault(o => !bands.Any(b => b.Min.HasValue == o.Min.HasValue && b.Max.HasValue == o.Max.HasValue)) ?? order[0];
    }
}

/// <summary>Alan boyamasının çokgenlerini hesaplar (çizgilerin kesiştiği yerde renk değişir).</summary>
public static class AreaFillGeometry
{
    public record Piece(bool Up, double[] X, double[] Y);

    /// <summary>
    /// a ve b dizileri arasındaki alanı, a'nın b'nin üstünde/altında olduğu kesintisiz parçalara böler.
    /// Her parça kapalı bir çokgendir: önce a boyunca ileri, sonra b boyunca geri. NaN olan yerlerde alan kesilir.
    /// </summary>
    public static List<Piece> Build(double[] x, double[] a, double[] b)
    {
        var pieces = new List<Piece>();
        int n = Math.Min(x.Length, Math.Min(a.Length, b.Length));
        var px = new List<double>(); var pa = new List<double>(); var pb = new List<double>();
        bool up = true;

        void Flush()
        {
            if (px.Count >= 2)
            {
                var xs = new double[px.Count * 2];
                var ys = new double[px.Count * 2];
                for (int k = 0; k < px.Count; k++)
                {
                    xs[k] = px[k]; ys[k] = pa[k];
                    xs[px.Count * 2 - 1 - k] = px[k]; ys[px.Count * 2 - 1 - k] = pb[k];
                }
                pieces.Add(new Piece(up, xs, ys));
            }
            px.Clear(); pa.Clear(); pb.Clear();
        }

        bool Valid(int i) => double.IsFinite(a[i]) && double.IsFinite(b[i]) && double.IsFinite(x[i]);

        for (int i = 0; i < n; i++)
        {
            if (!Valid(i)) { Flush(); continue; }
            double d = a[i] - b[i];
            if (px.Count == 0)
            {
                up = d >= 0;
            }
            else
            {
                bool nowUp = d > 0 || (d == 0 && up);
                if (nowUp != up)
                {
                    // kesişme noktası: iki parça da bu noktada biter / başlar
                    double prevD = pa[^1] - pb[^1];
                    double t = prevD / (prevD - d);
                    double cx = px[^1] + t * (x[i] - px[^1]);
                    double cy = pa[^1] + t * (a[i] - pa[^1]);
                    px.Add(cx); pa.Add(cy); pb.Add(cy);
                    Flush();
                    up = nowUp;
                    px.Add(cx); pa.Add(cy); pb.Add(cy);
                }
            }
            px.Add(x[i]); pa.Add(a[i]); pb.Add(b[i]);
        }
        Flush();
        return pieces;
    }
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
    /// <summary>İzleme listesi sütunlarının sırası (sütun adlarıyla: sym, last, chg, pct).</summary>
    public List<string>? ColumnOrder { get; set; }
    /// <summary>İzleme listesi sütun genişlikleri (doldurma oranı, sütun adına göre).</summary>
    public Dictionary<string, float>? ColumnWeights { get; set; }
    /// <summary>Sağdaki izleme listesi panelinin genişliği (piksel).</summary>
    public int ListPanelWidth { get; set; } = 380;
    /// <summary>Fiyat ve osilatör panellerinin yükseklik payları (panel anahtarına göre, fiyat = 100). Null = varsayılan.</summary>
    public Dictionary<string, double>? PaneHeights { get; set; }
    /// <summary>Kılavuz çizgiler sürekli açık mı (kapalıyken yalnızca Ctrl basılı tutulunca görünür).</summary>
    public bool GuideLines { get; set; }
    /// <summary>Sembole göre kaydedilen grafik çizimleri.</summary>
    public Dictionary<string, List<ChartDrawing>> Drawings { get; set; } = new();
    /// <summary>Yeni çizimlerin rengi.</summary>
    public string DrawingColor { get; set; } = "#2962FF";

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
                return FromJson(File.ReadAllText(FilePath));
        }
        catch { /* bozuk dosya: varsayılanlar */ }
        return new() { ChartIndicators = Defaults() };
    }

    /// <summary>Kayıt metnini okur (grupların ve sembollerin sırası dosyadaki sırayla korunur).</summary>
    public static MarketWatchSettings FromJson(string json)
    {
        var s = JsonSerializer.Deserialize<MarketWatchSettings>(json, Options) ?? new();
        if (s.ChartIndicators.Count == 0 && s.Indicators is { Count: > 0 })
            s.ChartIndicators = s.Indicators.Select(o => new ChartIndicator { Op = o }).ToList();
        foreach (var ci in s.ChartIndicators) ci.Fills ??= ChartIndicator.DefaultFills(ci.Op.Kind);
        s.Indicators = null;
        return s;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, ToJson());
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
        IndicatorKind.Sott => new[] { 1020.0, 1080.0 },
        IndicatorKind.StochRsi => new[] { 20.0, 80.0 },
        IndicatorKind.UltimateOsc or IndicatorKind.Aroon => new[] { 30.0, 70.0 },
        IndicatorKind.WaveTrend => new[] { -60.0, -53.0, 53.0, 60.0 },
        IndicatorKind.Awesome or IndicatorKind.Cmf or IndicatorKind.Trix or IndicatorKind.Tsi or IndicatorKind.SqueezeMomentum => new[] { 0.0 },
        IndicatorKind.Vortex => new[] { 1.0 },
        _ => Array.Empty<double>()
    };

    /// <summary>Operandın kılavuz çizgileri: Pine göstergelerinde hline(...) seviyeleri.</summary>
    public static double[] GuideLevels(Operand op) =>
        op.Kind == IndicatorKind.Pine ? PineLibrary.Script(op.Script)?.HLines.ToArray() ?? Array.Empty<double>() : GuideLevels(op.Kind);
}
