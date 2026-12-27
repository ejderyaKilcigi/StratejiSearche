using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace StratejiSearche.Core;

/// <summary>
/// Binance USDⓈ-M vadeli işlemler TEST ortamı. Adresler koda sabitlenmiştir; gerçek (mainnet) adrese istek gönderilemez.
/// demo-fapi.binance.com: Binance'in güncel "Demo Trading" ortamı (anahtarlar demo.binance.com'dan alınır).
/// testnet.binancefuture.com: eski testnet (Binance artık aktif bakım yapmıyor).
/// </summary>
public static class TestnetHosts
{
    public const string Demo = "demo-fapi.binance.com";
    public const string LegacyTestnet = "testnet.binancefuture.com";
    public static readonly IReadOnlyList<string> Allowed = new[] { Demo, LegacyTestnet };

    public static bool IsAllowed(string? host) =>
        host != null && Allowed.Contains(host.Trim().ToLowerInvariant());
}

/// <summary>
/// Her isteğin yalnızca izin verilen HTTPS adreslerine gittiğini doğrular (ikinci güvenlik katmanı).
/// Yönlendirmeler (3xx) izlenmez: aksi halde API anahtarı / OKX parolası gibi başlıklar, denetimden geçmeden
/// başka bir adrese taşınabilirdi. Yönlendirme yanıtı hata olarak döner.
/// </summary>
public class HostAllowListHandler : DelegatingHandler
{
    private readonly string[] _hosts;
    private readonly string _error;

    public HostAllowListHandler(HttpMessageHandler inner, IEnumerable<string> hosts, string error) : base(DisableRedirects(inner))
    {
        _hosts = hosts.Select(h => h.Trim().ToLowerInvariant()).ToArray();
        _error = error;
    }

    private static HttpMessageHandler DisableRedirects(HttpMessageHandler inner)
    {
        switch (inner)
        {
            case HttpClientHandler h: h.AllowAutoRedirect = false; break;
            case SocketsHttpHandler s: s.AllowAutoRedirect = false; break;
        }
        return inner;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!IsAllowed(request.RequestUri)) throw new InvalidOperationException(_error);
        var resp = await base.SendAsync(request, ct).ConfigureAwait(false);
        int code = (int)resp.StatusCode;
        if (code is >= 300 and < 400)
        {
            resp.Dispose();
            throw new InvalidOperationException(_error + $" (sunucu başka adrese yönlendirdi: HTTP {code}; yönlendirme izlenmedi)");
        }
        return resp;
    }

    private bool IsAllowed(Uri? uri) =>
        uri != null && uri.Scheme == Uri.UriSchemeHttps && _hosts.Contains(uri.Host.ToLowerInvariant());
}

/// <summary>Her isteğin yalnızca test ortamına gittiğini doğrular (ikinci güvenlik katmanı).</summary>
public sealed class TestnetOnlyHandler : HostAllowListHandler
{
    public TestnetOnlyHandler(HttpMessageHandler inner)
        : base(inner, TestnetHosts.Allowed, "Güvenlik: yalnızca Binance test ortamına istek gönderilebilir.") { }
}

public record TestnetSymbolRules(string Symbol, decimal StepSize, decimal MinQty, decimal MaxQty, decimal MinNotional, decimal TickSize = 0);
public record TestnetPosition(string Symbol, decimal Amount, decimal EntryPrice, decimal MarkPrice, decimal UnrealizedPnl, int Leverage);
public record TestnetBalance(decimal WalletBalance, decimal AvailableBalance, decimal UnrealizedPnl);
public record TestnetOrderResult(long OrderId, string ClientOrderId, string Status, string Side, decimal ExecutedQty, decimal AvgPrice);
/// <summary>Borsada bekleyen koşullu emir (Algo Service): STOP_MARKET ya da TAKE_PROFIT_MARKET.</summary>
public record TestnetAlgoOrder(long AlgoId, string ClientAlgoId, string Type, string Side, decimal TriggerPrice, string Status);

/// <summary>Test ortamı API'si (testlerde sahte uygulama ile değiştirilir).</summary>
public interface ITestnetApi
{
    Task<TestnetSymbolRules> GetSymbolRulesAsync(string symbol, CancellationToken ct);
    Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct);
    Task<TestnetPosition> GetPositionAsync(string symbol, CancellationToken ct);
    Task<TestnetBalance> GetBalanceAsync(CancellationToken ct);
    Task<TestnetOrderResult> PlaceMarketOrderAsync(string symbol, bool buy, decimal quantity, bool reduceOnly, string clientId, CancellationToken ct);
    /// <summary>Pozisyonun tamamını kapatan koşullu emir (closePosition). type: STOP_MARKET ya da TAKE_PROFIT_MARKET.</summary>
    Task<TestnetAlgoOrder> PlaceClosePositionTriggerAsync(string symbol, bool buy, string type, decimal triggerPrice, string clientAlgoId, CancellationToken ct);
    Task<List<TestnetAlgoOrder>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct);
    Task CancelAllAlgoOrdersAsync(string symbol, CancellationToken ct);
}

public class BinanceApiException : Exception
{
    public int Code { get; }
    public BinanceApiException(int code, string message) : base(message) { Code = code; }
}

/// <summary>
/// Binance REST çağrıları (HMAC-SHA256 imzalı, sunucu saatine eşitlenmiş). Anahtar ve gizli anahtar hiçbir hata
/// mesajına ya da günlüğe yazılmaz. İstekler yalnızca verilen adrese gidebilir.
/// </summary>
public sealed class BinanceRest : IDisposable
{
    private readonly HttpClient _http;
    private readonly byte[] _secret;
    private readonly string _timePath;
    private readonly string _label;
    private long _timeOffsetMs;
    private bool _timeSynced;

    public string Host { get; }

    public BinanceRest(string apiKey, string apiSecret, string host, string timePath, string label, HttpMessageHandler inner)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret))
            throw new ArgumentException("API anahtarı ve gizli anahtar gerekli.");
        Host = host.Trim().ToLowerInvariant();
        _timePath = timePath;
        _label = label;
        _secret = Encoding.UTF8.GetBytes(apiSecret.Trim());
        _http = new HttpClient(inner) { BaseAddress = new Uri("https://" + Host), Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.Add("X-MBX-APIKEY", apiKey.Trim());
    }

    public void Dispose() => _http.Dispose();

    private async Task SyncTimeAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, _timePath, null, signed: false, ct).ConfigureAwait(false);
        long server = doc.RootElement.GetProperty("serverTime").GetInt64();
        _timeOffsetMs = server - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _timeSynced = true;
    }

    public async Task<JsonDocument> SendAsync(HttpMethod method, string path, List<KeyValuePair<string, string>>? args, bool signed, CancellationToken ct)
    {
        args ??= new();
        if (signed)
        {
            if (!_timeSynced) await SyncTimeAsync(ct).ConfigureAwait(false);
            args.Add(new("recvWindow", "10000"));
            args.Add(new("timestamp", (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + _timeOffsetMs).ToString(CultureInfo.InvariantCulture)));
        }
        string query = string.Join("&", args.Select(a => $"{Uri.EscapeDataString(a.Key)}={Uri.EscapeDataString(a.Value)}"));
        if (signed) query += (query.Length > 0 ? "&" : "") + "signature=" + BinanceFuturesClient.Sign(query, _secret);

        using var req = new HttpRequestMessage(method, path + (query.Length > 0 ? "?" + query : ""));
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            // Hata mesajına istek adresi (imza, zaman damgası) eklenmez
            int code = 0; string msg = $"HTTP {(int)resp.StatusCode}";
            try
            {
                using var err = JsonDocument.Parse(body);
                if (err.RootElement.TryGetProperty("code", out var c)) code = c.GetInt32();
                if (err.RootElement.TryGetProperty("msg", out var m)) msg = m.GetString() ?? msg;
            }
            catch (JsonException) { }
            if (code == -1021) _timeSynced = false;   // saat farkı: bir sonraki istekte yeniden eşitlenir
            throw new BinanceApiException(code, $"{_label} hatası {code}: {msg}");
        }
        return JsonDocument.Parse(body);
    }
}

/// <summary>
/// Binance USDⓈ-M vadeli REST istemcisi. Test ortamı için <see cref="BinanceTestnetClient"/>,
/// gerçek hesap için <see cref="Live"/> kullanılır; her biri yalnızca kendi adresine bağlanabilir.
/// </summary>
public class BinanceFuturesClient : ILiveExchangeApi, IDisposable
{
    private readonly BinanceRest _rest;

    public string Host => _rest.Host;
    public virtual string Name => "Binance Vadeli";
    public bool IsSpot => false;

    protected BinanceFuturesClient(string apiKey, string apiSecret, string host, IEnumerable<string> allowedHosts, string label,
        string error, HttpMessageHandler? handler)
    {
        if (!allowedHosts.Contains(host.Trim().ToLowerInvariant()))
            throw new ArgumentException(error, nameof(host));
        _rest = new BinanceRest(apiKey, apiSecret, host, "/fapi/v1/time", label,
            new HostAllowListHandler(handler ?? new HttpClientHandler(), allowedHosts, "Güvenlik: " + error));
    }

    /// <summary>GERÇEK hesap (fapi.binance.com). Yalnızca bu adrese istek gider.</summary>
    public static BinanceFuturesClient Live(string apiKey, string apiSecret, HttpMessageHandler? handler = null) =>
        new LiveBinanceFutures(apiKey, apiSecret, handler);

    private sealed class LiveBinanceFutures : BinanceFuturesClient
    {
        public LiveBinanceFutures(string k, string s, HttpMessageHandler? h)
            : base(k, s, LiveHosts.BinanceFutures, new[] { LiveHosts.BinanceFutures }, "Binance", "yalnızca Binance vadeli adresine istek gönderilebilir.", h) { }
    }

    public void Dispose() => _rest.Dispose();

    /// <summary>İmza: gizli anahtarla, sorgu metninin HMAC-SHA256 değeri (küçük harf hex).</summary>
    public static string Sign(string query, byte[] secret)
    {
        using var h = new HMACSHA256(secret);
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(query))).ToLowerInvariant();
    }

    private static string Inv(decimal d) => d.ToString(CultureInfo.InvariantCulture);
    internal static decimal Dec(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? (decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0m)
            : v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m
            : 0m;

    private Task<JsonDocument> SendAsync(HttpMethod method, string path, List<KeyValuePair<string, string>>? args, bool signed, CancellationToken ct) =>
        _rest.SendAsync(method, path, args, signed, ct);

    /// <summary>Tek yönlü pozisyon modu gerekir (hedge modunda "BOTH" pozisyonu olmaz).</summary>
    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/fapi/v1/positionSide/dual", null, true, ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("dualSidePosition", out var d) && d.ValueKind == JsonValueKind.True)
            throw new InvalidOperationException("Hesap 'Hedge' pozisyon modunda. Binance vadeli ayarlarından 'Tek yönlü' (One-way) moda geç.");
    }

    /// <summary>Hesaptaki BÜTÜN vadeli pozisyonları market emriyle kapatır, bekleyen emirleri iptal eder.</summary>
    public async Task<List<string>> EmergencyCloseAllAsync(string symbol, CancellationToken ct)
    {
        var report = new List<string>();
        using var doc = await SendAsync(HttpMethod.Get, "/fapi/v2/positionRisk", null, true, ct).ConfigureAwait(false);
        var open = doc.RootElement.EnumerateArray()
            .Select(p => (Symbol: p.GetProperty("symbol").GetString() ?? "", Amt: Dec(p, "positionAmt")))
            .Where(p => p.Amt != 0).ToList();
        foreach (var (sym, amt) in open)
        {
            try
            {
                try { await CancelAllAlgoOrdersAsync(sym, ct).ConfigureAwait(false); } catch (BinanceApiException) { }
                try { using var _ = await SendAsync(HttpMethod.Delete, "/fapi/v1/allOpenOrders", new() { new("symbol", sym) }, true, ct).ConfigureAwait(false); } catch (BinanceApiException) { }
                var r = await PlaceMarketOrderAsync(sym, buy: amt < 0, Math.Abs(amt), reduceOnly: true, ClientOrderIds.Next("x"), ct).ConfigureAwait(false);
                report.Add($"{sym}: {Inv(amt)} kapatıldı (emir #{r.OrderId}, {r.Status})");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Add($"{sym}: KAPATILAMADI: {ex.Message}");
            }
        }
        if (open.Count == 0) report.Add("Açık vadeli pozisyon yok.");
        return report;
    }

    public async Task<TestnetSymbolRules> GetSymbolRulesAsync(string symbol, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/fapi/v1/exchangeInfo", null, false, ct).ConfigureAwait(false);
        foreach (var s in doc.RootElement.GetProperty("symbols").EnumerateArray())
        {
            if (s.GetProperty("symbol").GetString() != symbol) continue;
            decimal step = 0, minQty = 0, maxQty = decimal.MaxValue, minNotional = 0, tick = 0;
            foreach (var f in s.GetProperty("filters").EnumerateArray())
            {
                string type = f.GetProperty("filterType").GetString() ?? "";
                if (type == "MARKET_LOT_SIZE" || (type == "LOT_SIZE" && step == 0))
                {
                    step = Dec(f, "stepSize"); minQty = Dec(f, "minQty");
                    var mx = Dec(f, "maxQty"); if (mx > 0) maxQty = mx;
                }
                else if (type == "MIN_NOTIONAL") minNotional = Dec(f, "notional");
                else if (type == "PRICE_FILTER") tick = Dec(f, "tickSize");
            }
            return new TestnetSymbolRules(symbol, step, minQty, maxQty, minNotional, tick);
        }
        throw new InvalidOperationException($"{symbol} borsada bulunamadı.");
    }

    public async Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Post, "/fapi/v1/leverage",
            new() { new("symbol", symbol), new("leverage", leverage.ToString(CultureInfo.InvariantCulture)) }, true, ct).ConfigureAwait(false);
    }

    public async Task<TestnetPosition> GetPositionAsync(string symbol, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/fapi/v2/positionRisk", new() { new("symbol", symbol) }, true, ct).ConfigureAwait(false);
        foreach (var p in doc.RootElement.EnumerateArray())
        {
            if (p.GetProperty("symbol").GetString() != symbol) continue;
            string side = p.TryGetProperty("positionSide", out var ps) ? ps.GetString() ?? "BOTH" : "BOTH";
            if (side != "BOTH") continue;   // tek yönlü mod
            int lev = (int)Dec(p, "leverage");
            return new TestnetPosition(symbol, Dec(p, "positionAmt"), Dec(p, "entryPrice"), Dec(p, "markPrice"), Dec(p, "unRealizedProfit"), lev);
        }
        return new TestnetPosition(symbol, 0, 0, 0, 0, 0);
    }

    public async Task<TestnetBalance> GetBalanceAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/fapi/v2/balance", null, true, ct).ConfigureAwait(false);
        foreach (var b in doc.RootElement.EnumerateArray())
            if (b.GetProperty("asset").GetString() == "USDT")
                return new TestnetBalance(Dec(b, "balance"), Dec(b, "availableBalance"), Dec(b, "crossUnPnl"));
        return new TestnetBalance(0, 0, 0);
    }

    public async Task<TestnetAlgoOrder> PlaceClosePositionTriggerAsync(string symbol, bool buy, string type, decimal triggerPrice,
        string clientAlgoId, CancellationToken ct)
    {
        if (type != "STOP_MARKET" && type != "TAKE_PROFIT_MARKET") throw new ArgumentException("Geçersiz koşullu emir türü.", nameof(type));
        var args = new List<KeyValuePair<string, string>>
        {
            new("algoType", "CONDITIONAL"), new("symbol", symbol), new("side", buy ? "BUY" : "SELL"), new("type", type),
            new("triggerPrice", Inv(triggerPrice)), new("closePosition", "true"), new("workingType", "CONTRACT_PRICE"),
            new("clientAlgoId", clientAlgoId)
        };
        using var doc = await SendAsync(HttpMethod.Post, "/fapi/v1/algoOrder", args, true, ct).ConfigureAwait(false);
        return TestnetAlgoParsing.Parse(doc.RootElement);
    }

    public async Task<List<TestnetAlgoOrder>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/fapi/v1/openAlgoOrders", new() { new("symbol", symbol) }, true, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        // yanıt dizi ya da {"orders":[...]} biçiminde olabilir
        var arr = root.ValueKind == JsonValueKind.Array ? root
            : root.TryGetProperty("orders", out var o) ? o : default;
        var list = new List<TestnetAlgoOrder>();
        if (arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray()) list.Add(TestnetAlgoParsing.Parse(e));
        return list;
    }

    public async Task CancelAllAlgoOrdersAsync(string symbol, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Delete, "/fapi/v1/algoOpenOrders", new() { new("symbol", symbol) }, true, ct).ConfigureAwait(false);
    }

    public async Task<TestnetOrderResult> PlaceMarketOrderAsync(string symbol, bool buy, decimal quantity, bool reduceOnly, string clientId, CancellationToken ct)
    {
        var args = new List<KeyValuePair<string, string>>
        {
            new("symbol", symbol), new("side", buy ? "BUY" : "SELL"), new("type", "MARKET"),
            new("quantity", Inv(quantity)), new("newClientOrderId", clientId), new("newOrderRespType", "RESULT")
        };
        if (reduceOnly) args.Add(new("reduceOnly", "true"));
        using var doc = await SendAsync(HttpMethod.Post, "/fapi/v1/order", args, true, ct).ConfigureAwait(false);
        var r = doc.RootElement;
        decimal qty = Dec(r, "executedQty");
        decimal avg = Dec(r, "avgPrice");
        if (avg == 0 && qty > 0) avg = Dec(r, "cumQuote") / qty;
        return new TestnetOrderResult(r.GetProperty("orderId").GetInt64(), r.GetProperty("clientOrderId").GetString() ?? clientId,
            r.GetProperty("status").GetString() ?? "", buy ? "BUY" : "SELL", qty, avg);
    }
}

/// <summary>Binance vadeli TEST ortamı istemcisi. Adresler koda sabitlenmiştir; gerçek (mainnet) adrese istek gönderilemez.</summary>
public sealed class BinanceTestnetClient : BinanceFuturesClient
{
    public override string Name => "Binance Testnet";

    public BinanceTestnetClient(string apiKey, string apiSecret, string host = TestnetHosts.Demo, HttpMessageHandler? handler = null)
        : base(apiKey, apiSecret, host, TestnetHosts.Allowed, "Binance testnet",
            "yalnızca Binance test ortamı adresleri kullanılabilir.", handler) { }
}

/// <summary>Koşullu emirler (2025-12-09'dan beri Binance'te Algo Service üzerinden: /fapi/v1/algoOrder).</summary>
public static class TestnetAlgoParsing
{
    public static TestnetAlgoOrder Parse(JsonElement e)
    {
        static decimal D(JsonElement x, string n) =>
            x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
                ? decimal.Parse(v.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
                : x.TryGetProperty(n, out var w) && w.ValueKind == JsonValueKind.Number ? w.GetDecimal() : 0m;
        static string S(JsonElement x, string n) => x.TryGetProperty(n, out var v) ? v.ToString() : "";
        return new TestnetAlgoOrder(
            e.TryGetProperty("algoId", out var id) ? id.GetInt64() : 0,
            S(e, "clientAlgoId"),
            e.TryGetProperty("orderType", out _) ? S(e, "orderType") : S(e, "type"),
            S(e, "side"), D(e, "triggerPrice"),
            S(e, "algoStatus"));
    }
}

/// <summary>Test ortamında gerçekleşen bir emir (arayüzde paper ile karşılaştırmak için).</summary>
public record TestnetFill(DateTime TimeUtc, string Action, string Side, decimal Quantity, decimal AvgPrice,
    decimal PaperPrice, long OrderId, string Status)
{
    /// <summary>Testnet dolum fiyatının paper fiyatından farkı (%), yöne göre: pozitif = paper'dan kötü.</summary>
    public decimal SlippagePct => PaperPrice > 0 && AvgPrice > 0
        ? (Side == "BUY" ? AvgPrice / PaperPrice - 1 : 1 - AvgPrice / PaperPrice) * 100
        : 0;
}

/// <summary>
/// Paper oturumunun kararlarını test ortamına emir olarak iletir. Hedef yön (1 long, -1 short, 0 düz) değiştikçe
/// test hesabındaki pozisyonu ona eşitler: önce ters pozisyonu reduce-only ile kapatır, sonra yenisini açar.
/// Pozisyon büyüklüğü: teminat (USDT) × kaldıraç / fiyat, borsanın adım büyüklüğüne yuvarlanır.
/// Stop / hedef ayarlıysa pozisyon açılınca borsaya koşullu "pozisyonu kapat" emirleri konur; böylece koruma
/// program kapalıyken de sürer. Bütün emir işlemleri tek bir kuyrukta sırayla yapılır (çakışma olmaz).
/// </summary>
public sealed class TestnetExecutor : IAsyncDisposable
{
    private readonly ITestnetApi _api;
    private readonly Channel<Func<CancellationToken, Task>> _queue =
        Channel.CreateUnbounded<Func<CancellationToken, Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private Task? _worker;
    private readonly List<TestnetFill> _fills = new();
    private readonly object _lock = new();
    private int _requested;   // oturum düz başlar: yalnızca paper yönü değişince emir gönderilir
    private int _checkQueued;
    /// <summary>Programın bildiği borsa pozisyonu yönü (borsadaki stop/hedefin tetiklendiğini anlamak için).</summary>
    private int _knownDirection;

    public string Symbol { get; }
    public decimal MarginUsdt { get; }
    public int Leverage { get; }
    /// <summary>Stop-loss ve take-profit, fiyat hareketi oranı olarak (0.03 = %3). 0 = konmaz.</summary>
    public decimal StopLossPct { get; }
    public decimal TakeProfitPct { get; }
    public TestnetSymbolRules? Rules { get; private set; }
    /// <summary>Borsada bekleyen koruma emirleri (son bilinen durum).</summary>
    public decimal ActiveStop { get; private set; }
    public decimal ActiveTakeProfit { get; private set; }

    /// <summary>Günlüğe / Telegram'a gidecek olaylar. Mesajlar "[Testnet]" ile başlar.</summary>
    public event Action<PaperEvent>? EventRaised;
    /// <summary>Emir gerçekleşince.</summary>
    public event Action<TestnetFill>? Filled;

    /// <summary>Günlük mesajlarının öneki ("Testnet", "CANLI Binance Vadeli" ...).</summary>
    public string Label { get; }
    /// <summary>Yalnızca long (spot): short kararı düz pozisyon olarak uygulanır.</summary>
    public bool LongOnly { get; }
    /// <summary>Pozisyon değerinin üst sınırı (USDT). 0 = sınırsız.</summary>
    public decimal MaxNotionalUsdt { get; }

    public TestnetExecutor(ITestnetApi api, string symbol, decimal marginUsdt, int leverage,
        decimal stopLossPct = 0, decimal takeProfitPct = 0, string label = "Testnet", bool longOnly = false, decimal maxNotionalUsdt = 0)
    {
        Label = label;
        LongOnly = longOnly;
        MaxNotionalUsdt = Math.Max(0, maxNotionalUsdt);
        if (marginUsdt <= 0) throw new ArgumentOutOfRangeException(nameof(marginUsdt));
        _api = api;
        Symbol = symbol;
        MarginUsdt = marginUsdt;
        Leverage = Math.Clamp(leverage, 1, 125);
        StopLossPct = Math.Max(0, stopLossPct);
        TakeProfitPct = Math.Max(0, takeProfitPct);
    }

    public IReadOnlyList<TestnetFill> Fills { get { lock (_lock) return _fills.ToList(); } }
    public bool Protects => StopLossPct > 0 || TakeProfitPct > 0;

    private void Raise(PaperEventKind kind, string msg) => EventRaised?.Invoke(new PaperEvent(DateTime.UtcNow, kind, $"[{Label}] " + msg));
    private static string Px(decimal p) => p.ToString("0.########", CultureInfo.InvariantCulture);

    /// <summary>Sembol kurallarını alır, kaldıracı ayarlar, hesaptaki pozisyon ve emirleri eşleştirir, kuyruğu başlatır.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        Rules = await _api.GetSymbolRulesAsync(Symbol, ct).ConfigureAwait(false);
        await _api.SetLeverageAsync(Symbol, Leverage, ct).ConfigureAwait(false);
        string msg = await ReconcileAsync(ct).ConfigureAwait(false);
        Raise(PaperEventKind.Info, $"Bağlandı: {Symbol}, {Leverage}x, işlem başına teminat {MarginUsdt:N2} USDT. {msg}");
        _worker = Task.Run(() => WorkAsync(_cts.Token));
    }

    /// <summary>
    /// Yeniden başlatmada: açık pozisyon varsa ve koruması eksikse borsaya stop/hedef koyar;
    /// pozisyon yoksa geride kalmış koşullu emirleri iptal eder.
    /// </summary>
    public async Task<string> ReconcileAsync(CancellationToken ct)
    {
        var pos = await _api.GetPositionAsync(Symbol, ct).ConfigureAwait(false);
        var open = await _api.GetOpenAlgoOrdersAsync(Symbol, ct).ConfigureAwait(false);
        _knownDirection = Math.Sign(pos.Amount);
        if (pos.Amount == 0)
        {
            ActiveStop = ActiveTakeProfit = 0;
            if (open.Count > 0)
            {
                await _api.CancelAllAlgoOrdersAsync(Symbol, ct).ConfigureAwait(false);
                return $"Açık pozisyon yok; geride kalan {open.Count} koşullu emir iptal edildi.";
            }
            return "Açık pozisyon yok.";
        }

        var stop = open.FirstOrDefault(o => o.Type == "STOP_MARKET");
        var tp = open.FirstOrDefault(o => o.Type == "TAKE_PROFIT_MARKET");
        ActiveStop = stop?.TriggerPrice ?? 0;
        ActiveTakeProfit = tp?.TriggerPrice ?? 0;
        string text = $"Hesapta açık pozisyon var: {pos.Amount.ToString(CultureInfo.InvariantCulture)} @ {Px(pos.EntryPrice)}.";
        bool missing = (StopLossPct > 0 && stop == null) || (TakeProfitPct > 0 && tp == null);
        if (missing)
        {
            await PlaceProtectionAsync(Math.Sign(pos.Amount), pos.EntryPrice, onlyMissing: true, stop != null, tp != null, ct).ConfigureAwait(false);
            text += " Eksik stop/hedef emirleri borsaya kondu.";
        }
        else if (stop != null || tp != null)
            text += $" Borsadaki koruma: stop {Px(ActiveStop)}, hedef {Px(ActiveTakeProfit)}.";
        return text;
    }

    /// <summary>Paper oturumunun güncel yönünü bildirir. Yön değişmediyse bir şey yapmaz.</summary>
    public void OnTarget(int direction, decimal paperPrice, decimal lastPrice)
    {
        direction = Math.Sign(direction);
        if (LongOnly && direction < 0) direction = 0;
        lock (_lock)
        {
            if (direction == _requested) return;
            _requested = direction;
        }
        _queue.Writer.TryWrite(ct => SyncAsync(direction, paperPrice, lastPrice, ct));
    }

    /// <summary>Hesaptaki pozisyonu kapatır (durdururken kullanıcı isterse).</summary>
    public void RequestFlat(decimal lastPrice)
    {
        lock (_lock) _requested = 0;
        _queue.Writer.TryWrite(ct => SyncAsync(0, 0, lastPrice, ct));
    }

    /// <summary>Borsadaki stop/hedefin tetiklenip tetiklenmediğini kontrol eder (kuyruğa bir kez eklenir).</summary>
    public void RequestCheck()
    {
        if (Interlocked.Exchange(ref _checkQueued, 1) == 1) return;
        _queue.Writer.TryWrite(async ct =>
        {
            Interlocked.Exchange(ref _checkQueued, 0);
            await CheckExchangeExitAsync(ct).ConfigureAwait(false);
        });
    }

    public static decimal RoundDown(decimal qty, decimal step) =>
        step <= 0 ? qty : Math.Floor(qty / step) * step;

    public static decimal RoundToTick(decimal price, decimal tick) =>
        tick <= 0 ? price : Math.Round(price / tick, MidpointRounding.AwayFromZero) * tick;

    /// <summary>Açılacak miktar: teminat × kaldıraç / fiyat, adıma aşağı yuvarlanır. Kurallara uymuyorsa 0.</summary>
    public decimal QuantityFor(decimal price)
    {
        if (Rules == null || price <= 0) return 0;
        decimal notional = MarginUsdt * Leverage;
        if (MaxNotionalUsdt > 0) notional = Math.Min(notional, MaxNotionalUsdt);
        decimal q = RoundDown(notional / price, Rules.StepSize);
        if (q > Rules.MaxQty) q = RoundDown(Rules.MaxQty, Rules.StepSize);
        if (q < Rules.MinQty || q * price < Rules.MinNotional) return 0;
        return q;
    }

    /// <summary>Giriş fiyatına göre stop ve hedef tetik fiyatları (paper ile aynı formül), fiyat adımına yuvarlanmış.</summary>
    public (decimal Stop, decimal TakeProfit) ProtectionPrices(int direction, decimal entry)
    {
        decimal tick = Rules?.TickSize ?? 0;
        decimal stop = StopLossPct > 0 ? RoundToTick(entry * (1 - direction * StopLossPct), tick) : 0;
        decimal tp = TakeProfitPct > 0 ? RoundToTick(entry * (1 + direction * TakeProfitPct), tick) : 0;
        return (stop, tp);
    }

    private async Task WorkAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try { await job(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Raise(PaperEventKind.Warning, "Emir işlemi başarısız: " + ex.Message); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Program pozisyon açık sanırken borsada pozisyon kalmadıysa, borsadaki stop ya da hedef tetiklenmiştir:
    /// bunu bildirir ve geride kalan koşullu emri iptal eder. Paper aynı yöne devam etse bile yeniden pozisyon açılmaz.
    /// </summary>
    public async Task CheckExchangeExitAsync(CancellationToken ct)
    {
        if (_knownDirection == 0) return;
        var pos = await _api.GetPositionAsync(Symbol, ct).ConfigureAwait(false);
        if (pos.Amount != 0) return;
        int was = _knownDirection;
        _knownDirection = 0;
        string which = ActiveStop > 0 && ActiveTakeProfit > 0 ? "stop ya da hedef"
            : ActiveStop > 0 ? "stop" : ActiveTakeProfit > 0 ? "hedef" : "pozisyon dışarıdan";
        ActiveStop = ActiveTakeProfit = 0;
        await _api.CancelAllAlgoOrdersAsync(Symbol, ct).ConfigureAwait(false);
        Raise(PaperEventKind.Close, $"{(was > 0 ? "Long" : "Short")} borsada kapandı ({which} tetiklendi). Kalan koşullu emirler iptal edildi.");
    }

    /// <summary>Test hesabındaki pozisyonu hedef yöne getirir.</summary>
    public async Task SyncAsync(int target, decimal paperPrice, decimal lastPrice, CancellationToken ct)
    {
        var pos = await _api.GetPositionAsync(Symbol, ct).ConfigureAwait(false);
        int cur = Math.Sign(pos.Amount);
        if (cur == 0 && _knownDirection != 0)
        {
            // borsadaki stop/hedef bizden önce kapattı: çift kapatma yapılmaz
            await CheckExchangeExitAsync(ct).ConfigureAwait(false);
        }
        if (cur == target) return;

        if (cur != 0)
        {
            // Önce koruma emirlerini kaldır, sonra pozisyonu yeniden oku: arada borsadaki emir tetiklendiyse kapatma emri gönderilmez
            await _api.CancelAllAlgoOrdersAsync(Symbol, ct).ConfigureAwait(false);
            ActiveStop = ActiveTakeProfit = 0;
            pos = await _api.GetPositionAsync(Symbol, ct).ConfigureAwait(false);
            if (Math.Sign(pos.Amount) == cur)
            {
                decimal qty = Math.Abs(pos.Amount);
                var r = await _api.PlaceMarketOrderAsync(Symbol, buy: cur < 0, qty, reduceOnly: true, NextId("c"), ct).ConfigureAwait(false);
                decimal pnl = r.AvgPrice > 0 ? (r.AvgPrice - pos.EntryPrice) * pos.Amount : 0;
                AddFill(new TestnetFill(DateTime.UtcNow, "Kapat", r.Side, r.ExecutedQty, r.AvgPrice, target == 0 ? paperPrice : 0, r.OrderId, r.Status));
                Raise(PaperEventKind.Close, $"{(cur > 0 ? "Long" : "Short")} kapatıldı: {r.ExecutedQty.ToString(CultureInfo.InvariantCulture)} @ {Px(r.AvgPrice)} " +
                                            $"(giriş {Px(pos.EntryPrice)}, yaklaşık K/Z {pnl:N2} USDT, emir #{r.OrderId})");
            }
            else
            {
                Raise(PaperEventKind.Info, "Pozisyon, kapatma emrinden hemen önce borsadaki stop/hedef ile kapanmış; ikinci kapatma gönderilmedi.");
            }
            _knownDirection = 0;
        }

        if (target != 0)
        {
            decimal price = lastPrice > 0 ? lastPrice : paperPrice;
            decimal qty = QuantityFor(price);
            if (qty <= 0)
            {
                Raise(PaperEventKind.Warning, $"Emir açılmadı: {MarginUsdt:N2} USDT teminat × {Leverage}x" +
                    (MaxNotionalUsdt > 0 ? $" (üst sınır {MaxNotionalUsdt:N2} USDT)" : "") + ", borsanın en küçük miktar/tutar kuralının altında kalıyor.");
                return;
            }
            var r = await _api.PlaceMarketOrderAsync(Symbol, buy: target > 0, qty, reduceOnly: false, NextId("o"), ct).ConfigureAwait(false);
            _knownDirection = target;
            AddFill(new TestnetFill(DateTime.UtcNow, "Aç", r.Side, r.ExecutedQty, r.AvgPrice, paperPrice, r.OrderId, r.Status));
            Raise(PaperEventKind.Open, $"{(target > 0 ? "Long" : "Short")} açıldı: {r.ExecutedQty.ToString(CultureInfo.InvariantCulture)} @ {Px(r.AvgPrice)} " +
                                       $"(paper {Px(paperPrice)}, emir #{r.OrderId}, durum {r.Status})");
            if (Protects)
                await PlaceProtectionAsync(target, r.AvgPrice > 0 ? r.AvgPrice : price, onlyMissing: false, false, false, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Borsaya "pozisyonu kapat" koşullu emirlerini koyar. Hata olursa uyarır (pozisyon korumasız kalabilir).</summary>
    private async Task PlaceProtectionAsync(int direction, decimal entry, bool onlyMissing, bool hasStop, bool hasTp, CancellationToken ct)
    {
        var (stop, tp) = ProtectionPrices(direction, entry);
        bool closeBuy = direction < 0;   // short'u kapatmak için alış
        var notes = new List<string>();
        if (stop > 0 && !(onlyMissing && hasStop))
        {
            try
            {
                var o = await _api.PlaceClosePositionTriggerAsync(Symbol, closeBuy, "STOP_MARKET", stop, NextId("s"), ct).ConfigureAwait(false);
                ActiveStop = o.TriggerPrice > 0 ? o.TriggerPrice : stop;
                notes.Add($"stop {Px(ActiveStop)}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Raise(PaperEventKind.Warning, $"Borsaya stop emri konamadı ({Px(stop)}): {ex.Message}. Pozisyon program açıkken paper sinyaliyle kapatılır.");
            }
        }
        if (tp > 0 && !(onlyMissing && hasTp))
        {
            try
            {
                var o = await _api.PlaceClosePositionTriggerAsync(Symbol, closeBuy, "TAKE_PROFIT_MARKET", tp, NextId("t"), ct).ConfigureAwait(false);
                ActiveTakeProfit = o.TriggerPrice > 0 ? o.TriggerPrice : tp;
                notes.Add($"hedef {Px(ActiveTakeProfit)}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Raise(PaperEventKind.Warning, $"Borsaya hedef emri konamadı ({Px(tp)}): {ex.Message}.");
            }
        }
        if (notes.Count > 0) Raise(PaperEventKind.Info, "Borsaya koruma emri kondu: " + string.Join(", ", notes) + " (program kapalıyken de geçerli).");
    }

    private static string NextId(string kind) => ClientOrderIds.Next(kind);

    private void AddFill(TestnetFill f)
    {
        lock (_lock) _fills.Add(f);
        Filled?.Invoke(f);
    }

    public Task<TestnetPosition> GetPositionAsync(CancellationToken ct) => _api.GetPositionAsync(Symbol, ct);
    public Task<TestnetBalance> GetBalanceAsync(CancellationToken ct) => _api.GetBalanceAsync(ct);

    /// <summary>Yeni emir kabul etmez, kuyruktaki emirlerin bitmesini (en fazla 15 sn) bekler. Bağlantı açık kalır, pozisyon okunabilir.</summary>
    public async Task DrainAsync()
    {
        _queue.Writer.TryComplete();
        if (_worker != null)
        {
            var done = await Task.WhenAny(_worker, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
            if (done != _worker) _cts.Cancel();
        }
    }

    /// <summary>Kuyruktaki emirlerin bitmesini (en fazla 15 sn) bekler ve durur. Borsadaki koruma emirleri yerinde kalır.</summary>
    public async ValueTask DisposeAsync()
    {
        await DrainAsync().ConfigureAwait(false);
        _cts.Cancel();
        _cts.Dispose();
        (_api as IDisposable)?.Dispose();
    }
}
