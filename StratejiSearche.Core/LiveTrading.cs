using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StratejiSearche.Core;

/// <summary>GERÇEK hesap adresleri. Her istemci yalnızca kendi adresine bağlanabilir.</summary>
public static class LiveHosts
{
    public const string BinanceFutures = "fapi.binance.com";
    public const string BinanceSpot = "api.binance.com";
    /// <summary>OKX gerçek ve demo hesap aynı adresi kullanır; demo için "x-simulated-trading: 1" başlığı eklenir.</summary>
    public const string Okx = "www.okx.com";
}

public enum LiveExchange { Binance, Okx }
public enum LiveMarket { Futures, Spot }

/// <summary>Gerçek hesap emir API'si: test ortamı arayüzüne ek olarak hazırlık kontrolü ve acil kapatma.</summary>
public interface ILiveExchangeApi : ITestnetApi
{
    string Name { get; }
    bool IsSpot { get; }
    /// <summary>Hesap ayarlarını denetler (pozisyon modu vb.). Uygun değilse açıklayıcı istisna fırlatır.</summary>
    Task EnsureReadyAsync(CancellationToken ct);
    /// <summary>
    /// Acil durum: vadelide hesaptaki bütün pozisyonları kapatır ve koşullu emirleri iptal eder;
    /// spotta yalnızca programın verilen sembolde aldığı miktarı satar (kullanıcının diğer coinlerine dokunmaz).
    /// </summary>
    Task<List<string>> EmergencyCloseAllAsync(string symbol, CancellationToken ct);
}

/// <summary>Spot istemcilerinde programın aldığı (ve satabileceği) miktar.</summary>
public interface ISpotHoldingTracker
{
    decimal Held { get; }
    decimal HeldEntryPrice { get; }
    event Action<decimal, decimal>? HeldChanged;
}

public static class LiveSymbols
{
    private static readonly string[] Quotes = { "USDT", "USDC" };

    /// <summary>BTCUSDT → BTC-USDT (spot) ya da BTC-USDT-SWAP (sürekli vadeli).</summary>
    public static string OkxInstId(string symbol, bool swap)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        foreach (var q in Quotes)
            if (symbol.EndsWith(q) && symbol.Length > q.Length)
                return symbol[..^q.Length] + "-" + q + (swap ? "-SWAP" : "");
        throw new ArgumentException($"{symbol} OKX'te desteklenmiyor (yalnızca USDT / USDC pariteleri).");
    }

    /// <summary>BTCUSDT → BTC (spot bakiyesi için temel varlık).</summary>
    public static string BaseAsset(string symbol)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        foreach (var q in Quotes.Append("BTC").Append("FDUSD"))
            if (symbol.EndsWith(q) && symbol.Length > q.Length) return symbol[..^q.Length];
        throw new ArgumentException($"{symbol} için temel varlık bulunamadı.");
    }

    public static string QuoteAsset(string symbol) => symbol.Trim().ToUpperInvariant()[BaseAsset(symbol).Length..];
}

/// <summary>Gerçek hesap güvenlik sınırları. MaxTotalUsdt: aynı anda çalışan bütün işlemlerin toplam pozisyon değeri (0 = sınır yok).</summary>
public record LiveLimits(decimal MaxPositionUsdt, int MaxLeverage, int MaxOrdersPerDay, decimal MaxTotalUsdt = 0);

/// <summary>Acil durdurma anahtarı: devredeyken hiçbir pozisyon açan emir gönderilmez (kapatma emirleri serbest).</summary>
public static class LiveKillSwitch
{
    private static volatile bool _engaged;
    public static bool Engaged => _engaged;
    public static void Engage() => _engaged = true;
    public static void Reset() => _engaged = false;
}

/// <summary>
/// Günlük emir sayacı. Uygulama bunu dosyada tutar: oturumu ya da programı yeniden başlatmak günlük sınırı sıfırlamaz.
/// </summary>
public interface ILiveOrderCounter
{
    /// <summary>Verilen (UTC) günde sayılan emir adedi.</summary>
    int Count(DateTime dayUtc);
    /// <summary>Sayacı bir artırır.</summary>
    void Increment(DateTime dayUtc);
}

/// <summary>Bellekte tutulan sayaç (testler ve tek oturum için).</summary>
public sealed class InMemoryLiveOrderCounter : ILiveOrderCounter
{
    private readonly object _lock = new();
    private DateTime _day;
    private int _count;

    public int Count(DateTime dayUtc) { lock (_lock) return _day == dayUtc.Date ? _count : 0; }

    public void Increment(DateTime dayUtc)
    {
        lock (_lock)
        {
            if (_day != dayUtc.Date) { _day = dayUtc.Date; _count = 0; }
            _count++;
        }
    }
}

/// <summary>
/// Gerçek hesap API'sinin önüne konan güvenlik katmanı: kaldıraç sınırı, pozisyon değeri sınırı, günlük emir sınırı
/// ve acil durdurma anahtarı. Sınırı aşan emir borsaya hiç gönderilmez.
/// </summary>
public sealed class GuardedLiveApi : ILiveExchangeApi, IDisposable
{
    private readonly ILiveExchangeApi _inner;
    private readonly LiveLimits _limits;
    private readonly Func<DateTime> _now;
    private readonly ILiveOrderCounter _counter;
    private readonly Func<decimal>? _othersNotional;
    private static readonly object CounterLock = new();

    public GuardedLiveApi(ILiveExchangeApi inner, LiveLimits limits, Func<DateTime>? now = null, ILiveOrderCounter? counter = null,
        Func<decimal>? othersNotional = null)
    {
        if (limits.MaxPositionUsdt <= 0) throw new ArgumentOutOfRangeException(nameof(limits), "En büyük pozisyon değeri sıfırdan büyük olmalı.");
        if (limits.MaxLeverage < 1) throw new ArgumentOutOfRangeException(nameof(limits), "En büyük kaldıraç en az 1 olmalı.");
        if (limits.MaxOrdersPerDay < 1) throw new ArgumentOutOfRangeException(nameof(limits), "Günlük emir sınırı en az 1 olmalı.");
        _inner = inner;
        _limits = limits;
        _now = now ?? (() => DateTime.UtcNow);
        _counter = counter ?? new InMemoryLiveOrderCounter();
        _othersNotional = othersNotional;
    }

    public ILiveExchangeApi Inner => _inner;
    public LiveLimits Limits => _limits;
    public string Name => _inner.Name;
    public bool IsSpot => _inner.IsSpot;
    public int OrdersToday { get { lock (CounterLock) return _counter.Count(_now().Date); } }

    public Task EnsureReadyAsync(CancellationToken ct) => _inner.EnsureReadyAsync(ct);
    public Task<List<string>> EmergencyCloseAllAsync(string symbol, CancellationToken ct) => _inner.EmergencyCloseAllAsync(symbol, ct);
    public Task<TestnetSymbolRules> GetSymbolRulesAsync(string symbol, CancellationToken ct) => _inner.GetSymbolRulesAsync(symbol, ct);
    public Task<TestnetPosition> GetPositionAsync(string symbol, CancellationToken ct) => _inner.GetPositionAsync(symbol, ct);
    public Task<TestnetBalance> GetBalanceAsync(CancellationToken ct) => _inner.GetBalanceAsync(ct);
    public Task<List<TestnetAlgoOrder>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct) => _inner.GetOpenAlgoOrdersAsync(symbol, ct);
    public Task CancelAllAlgoOrdersAsync(string symbol, CancellationToken ct) => _inner.CancelAllAlgoOrdersAsync(symbol, ct);

    public Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct)
    {
        if (leverage > _limits.MaxLeverage)
            throw new InvalidOperationException($"Güvenlik: {leverage}x kaldıraç, izin verilen en fazla {_limits.MaxLeverage}x sınırını aşıyor.");
        return _inner.SetLeverageAsync(symbol, leverage, ct);
    }

    public Task<TestnetAlgoOrder> PlaceClosePositionTriggerAsync(string symbol, bool buy, string type, decimal triggerPrice, string clientAlgoId, CancellationToken ct) =>
        _inner.PlaceClosePositionTriggerAsync(symbol, buy, type, triggerPrice, clientAlgoId, ct);

    public async Task<TestnetOrderResult> PlaceMarketOrderAsync(string symbol, bool buy, decimal quantity, bool reduceOnly, string clientId, CancellationToken ct)
    {
        if (!reduceOnly)
        {
            if (LiveKillSwitch.Engaged)
                throw new InvalidOperationException("Güvenlik: acil durdurma devrede, yeni pozisyon açılmaz.");
            var pos = await _inner.GetPositionAsync(symbol, ct).ConfigureAwait(false);
            if (pos.MarkPrice <= 0) throw new InvalidOperationException("Güvenlik: güncel fiyat alınamadı, emir gönderilmedi.");
            decimal after = (Math.Abs(pos.Amount) + quantity) * pos.MarkPrice;
            if (after > _limits.MaxPositionUsdt * 1.02m)   // fiyat oynaması için %2 pay
                throw new InvalidOperationException(
                    $"Güvenlik: emirden sonra pozisyon ≈ {after:N2} USDT olur, sınır {_limits.MaxPositionUsdt:N2} USDT. Emir gönderilmedi.");
            decimal others = _othersNotional?.Invoke() ?? 0;
            if (_limits.MaxTotalUsdt > 0 && after + others > _limits.MaxTotalUsdt * 1.02m)
                throw new InvalidOperationException(
                    $"Güvenlik: bütün canlı işlemlerin toplamı ≈ {after + others:N2} USDT olur, sınır {_limits.MaxTotalUsdt:N2} USDT. Emir gönderilmedi.");
        }
        lock (CounterLock)
        {
            var today = _now().Date;
            // Kapatma emirleri günlük sınırdan muaf ve sayılmaz: pozisyon her zaman kapatılabilmeli
            if (!reduceOnly)
            {
                if (_counter.Count(today) >= _limits.MaxOrdersPerDay)
                    throw new InvalidOperationException($"Güvenlik: günlük {_limits.MaxOrdersPerDay} emir sınırına ulaşıldı. Yeni pozisyon açılmaz.");
                _counter.Increment(today);   // emir gönderilmeden önce sayılır: hata olsa da hak düşer (temkinli)
            }
        }
        return await _inner.PlaceMarketOrderAsync(symbol, buy, quantity, reduceOnly, clientId, ct).ConfigureAwait(false);
    }

    public void Dispose() => (_inner as IDisposable)?.Dispose();
}

/// <summary>
/// Binance SPOT gerçek hesap istemcisi (api.binance.com). Spotta yalnızca long vardır. "Pozisyon", programın bu
/// sembolde aldığı miktardır (hesaptaki diğer coinlere dokunulmaz); en fazla serbest bakiye kadar satılır.
/// </summary>
public sealed class BinanceSpotClient : ILiveExchangeApi, ISpotHoldingTracker, IDisposable
{
    private readonly BinanceRest _rest;
    private readonly Dictionary<string, TestnetSymbolRules> _rules = new();

    public string Name => "Binance Spot";
    public bool IsSpot => true;
    public decimal Held { get; private set; }
    public decimal HeldEntryPrice { get; private set; }
    public event Action<decimal, decimal>? HeldChanged;

    public BinanceSpotClient(string apiKey, string apiSecret, decimal held = 0, decimal heldEntry = 0, HttpMessageHandler? handler = null)
    {
        _rest = new BinanceRest(apiKey, apiSecret, LiveHosts.BinanceSpot, "/api/v3/time", "Binance spot",
            new HostAllowListHandler(handler ?? new HttpClientHandler(), new[] { LiveHosts.BinanceSpot },
                "Güvenlik: yalnızca Binance spot adresine istek gönderilebilir."));
        Held = Math.Max(0, held);
        HeldEntryPrice = heldEntry;
    }

    public void Dispose() => _rest.Dispose();

    private static decimal D(JsonElement e, string n) => BinanceFuturesClient.Dec(e, n);

    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Get, "/api/v3/account", new() { new("omitZeroBalances", "true") }, true, ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("canTrade", out var t) && t.ValueKind == JsonValueKind.False)
            throw new InvalidOperationException("Bu API anahtarının spot işlem izni yok (Enable Spot & Margin Trading).");
    }

    public async Task<TestnetSymbolRules> GetSymbolRulesAsync(string symbol, CancellationToken ct)
    {
        if (_rules.TryGetValue(symbol, out var cached)) return cached;
        using var doc = await _rest.SendAsync(HttpMethod.Get, "/api/v3/exchangeInfo", new() { new("symbol", symbol) }, false, ct).ConfigureAwait(false);
        foreach (var s in doc.RootElement.GetProperty("symbols").EnumerateArray())
        {
            if (s.GetProperty("symbol").GetString() != symbol) continue;
            decimal step = 0, minQty = 0, maxQty = decimal.MaxValue, minNotional = 0, tick = 0;
            foreach (var f in s.GetProperty("filters").EnumerateArray())
            {
                string type = f.GetProperty("filterType").GetString() ?? "";
                if (type == "LOT_SIZE")
                {
                    step = D(f, "stepSize"); minQty = D(f, "minQty");
                    var mx = D(f, "maxQty"); if (mx > 0) maxQty = mx;
                }
                else if (type == "MARKET_LOT_SIZE")
                {
                    var mx = D(f, "maxQty"); if (mx > 0) maxQty = Math.Min(maxQty, mx);
                }
                else if (type is "NOTIONAL" or "MIN_NOTIONAL") minNotional = D(f, "minNotional");
                else if (type == "PRICE_FILTER") tick = D(f, "tickSize");
            }
            return _rules[symbol] = new TestnetSymbolRules(symbol, step, minQty, maxQty, minNotional, tick);
        }
        throw new InvalidOperationException($"{symbol} Binance spotta bulunamadı.");
    }

    public Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct) =>
        leverage == 1 ? Task.CompletedTask : throw new InvalidOperationException("Spotta kaldıraç kullanılamaz (1x olmalı).");

    private async Task<decimal> FreeAsync(string asset, CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Get, "/api/v3/account", new() { new("omitZeroBalances", "true") }, true, ct).ConfigureAwait(false);
        foreach (var b in doc.RootElement.GetProperty("balances").EnumerateArray())
            if (b.GetProperty("asset").GetString() == asset) return D(b, "free");
        return 0;
    }

    private async Task<decimal> PriceAsync(string symbol, CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Get, "/api/v3/ticker/price", new() { new("symbol", symbol) }, false, ct).ConfigureAwait(false);
        return D(doc.RootElement, "price");
    }

    public async Task<TestnetPosition> GetPositionAsync(string symbol, CancellationToken ct)
    {
        decimal price = await PriceAsync(symbol, ct).ConfigureAwait(false);
        decimal amount = 0;
        if (Held > 0)
        {
            var rules = await GetSymbolRulesAsync(symbol, ct).ConfigureAwait(false);
            decimal free = await FreeAsync(LiveSymbols.BaseAsset(symbol), ct).ConfigureAwait(false);
            amount = TestnetExecutor.RoundDown(Math.Min(Held, free), rules.StepSize);
            if (amount < rules.MinQty || amount * price < rules.MinNotional) amount = 0;   // satılamayacak kadar az: toz
            if (amount == 0) SetHeld(0, 0);   // dışarıdan satılmış ya da toz kalmış
        }
        decimal upl = amount > 0 && HeldEntryPrice > 0 ? (price - HeldEntryPrice) * amount : 0;
        return new TestnetPosition(symbol, amount, HeldEntryPrice, price, upl, 1);
    }

    public async Task<TestnetBalance> GetBalanceAsync(CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Get, "/api/v3/account", new() { new("omitZeroBalances", "true") }, true, ct).ConfigureAwait(false);
        foreach (var b in doc.RootElement.GetProperty("balances").EnumerateArray())
            if (b.GetProperty("asset").GetString() == "USDT")
                return new TestnetBalance(D(b, "free") + D(b, "locked"), D(b, "free"), 0);
        return new TestnetBalance(0, 0, 0);
    }

    public async Task<TestnetOrderResult> PlaceMarketOrderAsync(string symbol, bool buy, decimal quantity, bool reduceOnly, string clientId, CancellationToken ct)
    {
        if (!buy && !reduceOnly) throw new InvalidOperationException("Spotta açığa satış (short) yapılamaz.");
        if (buy && reduceOnly) throw new InvalidOperationException("Spotta kapatılacak short pozisyon yok.");
        var rules = await GetSymbolRulesAsync(symbol, ct).ConfigureAwait(false);
        if (!buy) quantity = Math.Min(quantity, Held);
        quantity = TestnetExecutor.RoundDown(quantity, rules.StepSize);
        if (quantity <= 0 || quantity < rules.MinQty) throw new InvalidOperationException("Satılacak miktar borsanın en küçük miktarının altında.");

        var args = new List<KeyValuePair<string, string>>
        {
            new("symbol", symbol), new("side", buy ? "BUY" : "SELL"), new("type", "MARKET"),
            new("quantity", quantity.ToString(CultureInfo.InvariantCulture)), new("newClientOrderId", clientId), new("newOrderRespType", "FULL")
        };
        using var doc = await _rest.SendAsync(HttpMethod.Post, "/api/v3/order", args, true, ct).ConfigureAwait(false);
        var r = doc.RootElement;
        decimal qty = D(r, "executedQty");
        decimal quote = D(r, "cummulativeQuoteQty");
        decimal avg = qty > 0 ? quote / qty : 0;
        string baseAsset = LiveSymbols.BaseAsset(symbol);
        decimal baseFee = 0;
        if (r.TryGetProperty("fills", out var fills) && fills.ValueKind == JsonValueKind.Array)
            foreach (var f in fills.EnumerateArray())
                if (f.TryGetProperty("commissionAsset", out var ca) && ca.GetString() == baseAsset) baseFee += D(f, "commission");
        if (buy)
        {
            decimal got = Math.Max(0, qty - baseFee);
            decimal newHeld = Held + got;
            decimal entry = newHeld > 0 ? (Held * HeldEntryPrice + got * avg) / newHeld : 0;
            SetHeld(newHeld, entry);
        }
        else
        {
            decimal left = Math.Max(0, Held - qty);
            SetHeld(left, left > 0 ? HeldEntryPrice : 0);
        }
        return new TestnetOrderResult(r.GetProperty("orderId").GetInt64(), r.GetProperty("clientOrderId").GetString() ?? clientId,
            r.GetProperty("status").GetString() ?? "", buy ? "BUY" : "SELL", qty, avg);
    }

    private void SetHeld(decimal held, decimal entry)
    {
        if (held == Held && entry == HeldEntryPrice) return;
        Held = held; HeldEntryPrice = entry;
        HeldChanged?.Invoke(held, entry);
    }

    public Task<TestnetAlgoOrder> PlaceClosePositionTriggerAsync(string symbol, bool buy, string type, decimal triggerPrice, string clientAlgoId, CancellationToken ct) =>
        throw new NotSupportedException("Spotta borsaya stop/hedef emri konmaz; stop/hedef program açıkken sinyalle uygulanır.");

    public Task<List<TestnetAlgoOrder>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct) => Task.FromResult(new List<TestnetAlgoOrder>());
    public Task CancelAllAlgoOrdersAsync(string symbol, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Spotta acil kapatma: programın bu sembolde aldığı miktar market emriyle satılır.</summary>
    public async Task<List<string>> EmergencyCloseAllAsync(string symbol, CancellationToken ct)
    {
        var pos = await GetPositionAsync(symbol, ct).ConfigureAwait(false);
        if (pos.Amount <= 0) return new() { $"{symbol}: programın tuttuğu satılabilir miktar yok." };
        var r = await PlaceMarketOrderAsync(symbol, buy: false, pos.Amount, reduceOnly: true, ClientOrderIds.Next("x"), ct).ConfigureAwait(false);
        return new() { $"{symbol}: {r.ExecutedQty.ToString(CultureInfo.InvariantCulture)} satıldı (emir #{r.OrderId}, {r.Status})" };
    }
}

public class OkxApiException : Exception
{
    public string Code { get; }
    public OkxApiException(string code, string message) : base(message) { Code = code; }
}

/// <summary>
/// OKX v5 REST istemcisi: spot (cash) ya da USDT sürekli vadeli (SWAP, çapraz teminat, net pozisyon modu).
/// Miktarlar dışarıya temel varlık cinsinden verilir; vadelide kontrat sayısına (ctVal) çevrilir.
/// Demo modunda "x-simulated-trading: 1" başlığı eklenir (OKX demo hesabı, gerçek para yok).
/// </summary>
public sealed class OkxClient : ILiveExchangeApi, ISpotHoldingTracker, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _apiKey, _passphrase;
    private readonly byte[] _secret;
    private readonly Dictionary<string, (TestnetSymbolRules Rules, decimal CtVal, decimal LotSz)> _rules = new();
    private TimeSpan _offset;
    private bool _timeSynced;

    public bool Demo { get; }
    public bool Swap { get; }
    public string Name => (Swap ? "OKX Vadeli" : "OKX Spot") + (Demo ? " (demo)" : "");
    public bool IsSpot => !Swap;
    public decimal Held { get; private set; }
    public decimal HeldEntryPrice { get; private set; }
    public event Action<decimal, decimal>? HeldChanged;

    public OkxClient(string apiKey, string apiSecret, string passphrase, LiveMarket market, bool demo,
        decimal held = 0, decimal heldEntry = 0, HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret) || string.IsNullOrWhiteSpace(passphrase))
            throw new ArgumentException("OKX için API anahtarı, gizli anahtar ve parola (passphrase) gerekli.");
        _apiKey = apiKey.Trim();
        _passphrase = passphrase.Trim();
        _secret = Encoding.UTF8.GetBytes(apiSecret.Trim());
        Swap = market == LiveMarket.Futures;
        Demo = demo;
        Held = Math.Max(0, held);
        HeldEntryPrice = heldEntry;
        _http = new HttpClient(new HostAllowListHandler(handler ?? new HttpClientHandler(), new[] { LiveHosts.Okx },
            "Güvenlik: yalnızca OKX adresine istek gönderilebilir."))
        {
            BaseAddress = new Uri("https://" + LiveHosts.Okx),
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>OKX imzası: Base64(HMAC-SHA256(zaman + METOT + istek yolu + gövde)).</summary>
    public static string Sign(string timestamp, string method, string requestPath, string body, byte[] secret)
    {
        using var h = new HMACSHA256(secret);
        return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(timestamp + method.ToUpperInvariant() + requestPath + body)));
    }

    private static string Inv(decimal d) => d.ToString(CultureInfo.InvariantCulture);
    private static decimal D(JsonElement e, string n) => BinanceFuturesClient.Dec(e, n);
    private static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) ? v.ToString() : "";

    private string InstId(string symbol) => LiveSymbols.OkxInstId(symbol, Swap);

    private async Task SyncTimeAsync(CancellationToken ct)
    {
        var data = await SendAsync(HttpMethod.Get, "/api/v5/public/time", null, signed: false, ct).ConfigureAwait(false);
        long ms = long.Parse(S(data[0], "ts"), CultureInfo.InvariantCulture);
        _offset = DateTimeOffset.FromUnixTimeMilliseconds(ms) - DateTimeOffset.UtcNow;
        _timeSynced = true;
    }

    /// <summary>İsteği gönderir, "data" dizisini döndürür. Hata mesajına imza ya da anahtar eklenmez.</summary>
    private async Task<List<JsonElement>> SendAsync(HttpMethod method, string pathAndQuery, object? body, bool signed, CancellationToken ct)
    {
        if (signed && !_timeSynced) await SyncTimeAsync(ct).ConfigureAwait(false);
        string json = body == null ? "" : JsonSerializer.Serialize(body);
        using var req = new HttpRequestMessage(method, pathAndQuery);
        if (body != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (signed)
        {
            string ts = (DateTimeOffset.UtcNow + _offset).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            req.Headers.Add("OK-ACCESS-KEY", _apiKey);
            req.Headers.Add("OK-ACCESS-SIGN", Sign(ts, method.Method, pathAndQuery, json, _secret));
            req.Headers.Add("OK-ACCESS-TIMESTAMP", ts);
            req.Headers.Add("OK-ACCESS-PASSPHRASE", _passphrase);
        }
        if (Demo) req.Headers.Add("x-simulated-trading", "1");

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string code = "", msg = $"HTTP {(int)resp.StatusCode}";
        JsonDocument? doc = null;
        try { doc = JsonDocument.Parse(text); } catch (JsonException) { }
        if (doc == null) throw new OkxApiException("", "OKX hatası: " + msg);
        using (doc)
        {
            var root = doc.RootElement;
            code = S(root, "code");
            if (root.TryGetProperty("msg", out var m) && !string.IsNullOrEmpty(m.GetString())) msg = m.GetString()!;
            var list = new List<JsonElement>();
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var e in data.EnumerateArray()) list.Add(e.Clone());
            if (code != "0" || !resp.IsSuccessStatusCode)
            {
                // emir hatalarında ayrıntı data[0].sMsg içindedir
                if (list.Count > 0 && !string.IsNullOrEmpty(S(list[0], "sMsg"))) msg = S(list[0], "sCode") + " " + S(list[0], "sMsg");
                if (code == "50102") _timeSynced = false;   // zaman damgası süresi geçti
                throw new OkxApiException(code, $"OKX hatası {code}: {msg}");
            }
            return list;
        }
    }

    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        var cfg = await SendAsync(HttpMethod.Get, "/api/v5/account/config", null, true, ct).ConfigureAwait(false);
        if (cfg.Count == 0) throw new InvalidOperationException("OKX hesap ayarları okunamadı.");
        if (Swap)
        {
            if (S(cfg[0], "acctLv") == "1")
                throw new InvalidOperationException("OKX hesabı 'Spot' (basit) modda; vadeli işlem için hesap modunu 'Futures' ya da üstüne çevir.");
            if (S(cfg[0], "posMode") != "net_mode")
                throw new InvalidOperationException("OKX hesabı 'Long/Short' pozisyon modunda. Ayarlardan 'Tek yönlü (net)' moda geç.");
        }
    }

    private async Task<(TestnetSymbolRules Rules, decimal CtVal, decimal LotSz)> RulesAsync(string symbol, CancellationToken ct)
    {
        if (_rules.TryGetValue(symbol, out var c)) return c;
        string inst = InstId(symbol);
        var data = await SendAsync(HttpMethod.Get, $"/api/v5/public/instruments?instType={(Swap ? "SWAP" : "SPOT")}&instId={inst}", null, false, ct).ConfigureAwait(false);
        if (data.Count == 0) throw new InvalidOperationException($"{inst} OKX'te bulunamadı.");
        var e = data[0];
        decimal ctVal = Swap ? D(e, "ctVal") : 1m;
        if (ctVal <= 0) ctVal = 1m;
        decimal lot = D(e, "lotSz"), minSz = D(e, "minSz"), maxMkt = D(e, "maxMktSz");
        var rules = new TestnetSymbolRules(symbol, lot * ctVal, minSz * ctVal, maxMkt > 0 ? maxMkt * ctVal : decimal.MaxValue, 0, D(e, "tickSz"));
        return _rules[symbol] = (rules, ctVal, lot);
    }

    public async Task<TestnetSymbolRules> GetSymbolRulesAsync(string symbol, CancellationToken ct) => (await RulesAsync(symbol, ct).ConfigureAwait(false)).Rules;

    public async Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct)
    {
        if (!Swap)
        {
            if (leverage != 1) throw new InvalidOperationException("Spotta kaldıraç kullanılamaz (1x olmalı).");
            return;
        }
        await SendAsync(HttpMethod.Post, "/api/v5/account/set-leverage",
            new Dictionary<string, string> { ["instId"] = InstId(symbol), ["lever"] = leverage.ToString(CultureInfo.InvariantCulture), ["mgnMode"] = "cross" },
            true, ct).ConfigureAwait(false);
    }

    private async Task<decimal> LastPriceAsync(string inst, CancellationToken ct)
    {
        var data = await SendAsync(HttpMethod.Get, $"/api/v5/market/ticker?instId={inst}", null, false, ct).ConfigureAwait(false);
        return data.Count > 0 ? D(data[0], "last") : 0;
    }

    public async Task<TestnetPosition> GetPositionAsync(string symbol, CancellationToken ct)
    {
        var (rules, ctVal, _) = await RulesAsync(symbol, ct).ConfigureAwait(false);
        string inst = InstId(symbol);
        if (Swap)
        {
            var data = await SendAsync(HttpMethod.Get, $"/api/v5/account/positions?instType=SWAP&instId={inst}", null, true, ct).ConfigureAwait(false);
            foreach (var p in data)
            {
                if (S(p, "instId") != inst || S(p, "posSide") != "net") continue;
                decimal pos = D(p, "pos");
                if (pos == 0) continue;
                return new TestnetPosition(symbol, pos * ctVal, D(p, "avgPx"), D(p, "markPx"), D(p, "upl"), (int)D(p, "lever"));
            }
            return new TestnetPosition(symbol, 0, 0, await LastPriceAsync(inst, ct).ConfigureAwait(false), 0, 0);
        }

        decimal price = await LastPriceAsync(inst, ct).ConfigureAwait(false);
        decimal amount = 0;
        if (Held > 0)
        {
            var bal = await SendAsync(HttpMethod.Get, $"/api/v5/account/balance?ccy={LiveSymbols.BaseAsset(symbol)}", null, true, ct).ConfigureAwait(false);
            decimal free = 0;
            if (bal.Count > 0 && bal[0].TryGetProperty("details", out var det))
                foreach (var d in det.EnumerateArray()) free = D(d, "availBal");
            amount = TestnetExecutor.RoundDown(Math.Min(Held, free), rules.StepSize);
            if (amount < rules.MinQty) amount = 0;
            if (amount == 0) SetHeld(0, 0);
        }
        decimal upl = amount > 0 && HeldEntryPrice > 0 ? (price - HeldEntryPrice) * amount : 0;
        return new TestnetPosition(symbol, amount, HeldEntryPrice, price, upl, 1);
    }

    public async Task<TestnetBalance> GetBalanceAsync(CancellationToken ct)
    {
        var data = await SendAsync(HttpMethod.Get, "/api/v5/account/balance?ccy=USDT", null, true, ct).ConfigureAwait(false);
        if (data.Count > 0 && data[0].TryGetProperty("details", out var det))
            foreach (var d in det.EnumerateArray())
                if (S(d, "ccy") == "USDT")
                    return new TestnetBalance(D(d, "eq"), D(d, "availBal") > 0 ? D(d, "availBal") : D(d, "availEq"), D(d, "upl"));
        return new TestnetBalance(0, 0, 0);
    }

    /// <summary>clOrdId: OKX yalnızca harf ve rakam kabul eder, en fazla 32 karakter.</summary>
    private static string CleanId(string id)
    {
        var s = new string(id.Where(char.IsAsciiLetterOrDigit).ToArray());
        return s.Length > 32 ? s[^32..] : s;
    }

    public async Task<TestnetOrderResult> PlaceMarketOrderAsync(string symbol, bool buy, decimal quantity, bool reduceOnly, string clientId, CancellationToken ct)
    {
        var (rules, ctVal, lot) = await RulesAsync(symbol, ct).ConfigureAwait(false);
        string inst = InstId(symbol);
        if (!Swap)
        {
            if (!buy && !reduceOnly) throw new InvalidOperationException("Spotta açığa satış (short) yapılamaz.");
            if (buy && reduceOnly) throw new InvalidOperationException("Spotta kapatılacak short pozisyon yok.");
            if (!buy) quantity = Math.Min(quantity, Held);
        }
        decimal sz = TestnetExecutor.RoundDown(quantity / ctVal, lot);
        if (sz <= 0 || sz * ctVal < rules.MinQty) throw new InvalidOperationException("Emir miktarı borsanın en küçük miktarının altında.");

        var body = new Dictionary<string, string>
        {
            ["instId"] = inst, ["tdMode"] = Swap ? "cross" : "cash", ["side"] = buy ? "buy" : "sell",
            ["ordType"] = "market", ["sz"] = Inv(sz), ["clOrdId"] = CleanId(clientId)
        };
        if (Swap && reduceOnly) body["reduceOnly"] = "true";
        if (!Swap) body["tgtCcy"] = "base_ccy";   // spot market alışta miktar temel varlık cinsinden
        var placed = await SendAsync(HttpMethod.Post, "/api/v5/trade/order", body, true, ct).ConfigureAwait(false);
        string ordId = placed.Count > 0 ? S(placed[0], "ordId") : "";

        // Market emri hemen dolar; dolum bilgisi ayrı sorgulanır
        JsonElement info = default;
        for (int i = 0; i < 5; i++)
        {
            var q = await SendAsync(HttpMethod.Get, $"/api/v5/trade/order?instId={inst}&ordId={ordId}", null, true, ct).ConfigureAwait(false);
            if (q.Count > 0) { info = q[0]; if (S(info, "state") is "filled" or "canceled" or "mmp_canceled") break; }
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        decimal filled = info.ValueKind == JsonValueKind.Object ? D(info, "accFillSz") : 0;
        decimal avg = info.ValueKind == JsonValueKind.Object ? D(info, "avgPx") : 0;
        string state = info.ValueKind == JsonValueKind.Object ? S(info, "state") : "";
        decimal qtyBase = filled * ctVal;

        if (!Swap)
        {
            if (buy)
            {
                // komisyon temel varlıktan kesildiyse (fee negatif) alınan miktardan düşülür
                decimal fee = S(info, "feeCcy") == LiveSymbols.BaseAsset(symbol) ? Math.Abs(D(info, "fee")) : 0;
                decimal got = Math.Max(0, qtyBase - fee);
                decimal newHeld = Held + got;
                SetHeld(newHeld, newHeld > 0 ? (Held * HeldEntryPrice + got * avg) / newHeld : 0);
            }
            else
            {
                decimal left = Math.Max(0, Held - qtyBase);
                SetHeld(left, left > 0 ? HeldEntryPrice : 0);
            }
        }
        long.TryParse(ordId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id);
        return new TestnetOrderResult(id, CleanId(clientId), state.ToUpperInvariant(), buy ? "BUY" : "SELL", qtyBase, avg);
    }

    private void SetHeld(decimal held, decimal entry)
    {
        if (held == Held && entry == HeldEntryPrice) return;
        Held = held; HeldEntryPrice = entry;
        HeldChanged?.Invoke(held, entry);
    }

    public async Task<TestnetAlgoOrder> PlaceClosePositionTriggerAsync(string symbol, bool buy, string type, decimal triggerPrice, string clientAlgoId, CancellationToken ct)
    {
        if (!Swap) throw new NotSupportedException("Spotta borsaya stop/hedef emri konmaz.");
        if (type != "STOP_MARKET" && type != "TAKE_PROFIT_MARKET") throw new ArgumentException("Geçersiz koşullu emir türü.", nameof(type));
        var (_, ctVal, lot) = await RulesAsync(symbol, ct).ConfigureAwait(false);
        var pos = await GetPositionAsync(symbol, ct).ConfigureAwait(false);
        decimal sz = TestnetExecutor.RoundDown(Math.Abs(pos.Amount) / ctVal, lot);
        if (sz <= 0) throw new InvalidOperationException("Korunacak açık pozisyon yok.");
        bool stop = type == "STOP_MARKET";
        var body = new Dictionary<string, string>
        {
            ["instId"] = InstId(symbol), ["tdMode"] = "cross", ["side"] = buy ? "buy" : "sell", ["ordType"] = "conditional",
            ["sz"] = Inv(sz), ["reduceOnly"] = "true", ["algoClOrdId"] = CleanId(clientAlgoId),
            [stop ? "slTriggerPx" : "tpTriggerPx"] = Inv(triggerPrice),
            [stop ? "slOrdPx" : "tpOrdPx"] = "-1",   // tetiklenince market
            [stop ? "slTriggerPxType" : "tpTriggerPxType"] = "last"
        };
        var data = await SendAsync(HttpMethod.Post, "/api/v5/trade/order-algo", body, true, ct).ConfigureAwait(false);
        long.TryParse(data.Count > 0 ? S(data[0], "algoId") : "", NumberStyles.Integer, CultureInfo.InvariantCulture, out long algoId);
        return new TestnetAlgoOrder(algoId, CleanId(clientAlgoId), type, buy ? "BUY" : "SELL", triggerPrice, "live");
    }

    public async Task<List<TestnetAlgoOrder>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct)
    {
        if (!Swap) return new();
        var data = await SendAsync(HttpMethod.Get, $"/api/v5/trade/orders-algo-pending?ordType=conditional&instId={InstId(symbol)}", null, true, ct).ConfigureAwait(false);
        return data.Select(e =>
        {
            bool stop = D(e, "slTriggerPx") > 0;
            long.TryParse(S(e, "algoId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id);
            return new TestnetAlgoOrder(id, S(e, "algoClOrdId"), stop ? "STOP_MARKET" : "TAKE_PROFIT_MARKET",
                S(e, "side").ToUpperInvariant(), stop ? D(e, "slTriggerPx") : D(e, "tpTriggerPx"), S(e, "state"));
        }).ToList();
    }

    public async Task CancelAllAlgoOrdersAsync(string symbol, CancellationToken ct)
    {
        if (!Swap) return;
        var open = await GetOpenAlgoOrdersAsync(symbol, ct).ConfigureAwait(false);
        string inst = InstId(symbol);
        foreach (var chunk in open.Chunk(10))
        {
            var body = chunk.Select(o => new Dictionary<string, string> { ["algoId"] = o.AlgoId.ToString(CultureInfo.InvariantCulture), ["instId"] = inst }).ToList();
            await SendAsync(HttpMethod.Post, "/api/v5/trade/cancel-algos", body, true, ct).ConfigureAwait(false);
        }
    }

    public async Task<List<string>> EmergencyCloseAllAsync(string symbol, CancellationToken ct)
    {
        if (!Swap) return await EmergencySellAsync(symbol, ct).ConfigureAwait(false);
        var report = new List<string>();
        var data = await SendAsync(HttpMethod.Get, "/api/v5/account/positions?instType=SWAP", null, true, ct).ConfigureAwait(false);
        foreach (var p in data.Where(p => D(p, "pos") != 0))
        {
            string inst = S(p, "instId");
            try
            {
                try
                {
                    var algos = await SendAsync(HttpMethod.Get, $"/api/v5/trade/orders-algo-pending?ordType=conditional&instId={inst}", null, true, ct).ConfigureAwait(false);
                    foreach (var chunk in algos.Chunk(10))
                        await SendAsync(HttpMethod.Post, "/api/v5/trade/cancel-algos",
                            chunk.Select(a => new Dictionary<string, string> { ["algoId"] = S(a, "algoId"), ["instId"] = inst }).ToList(), true, ct).ConfigureAwait(false);
                }
                catch (OkxApiException) { }
                var body = new Dictionary<string, string> { ["instId"] = inst, ["mgnMode"] = S(p, "mgnMode") is { Length: > 0 } mm ? mm : "cross" };
                string side = S(p, "posSide");
                if (side is "long" or "short") body["posSide"] = side;
                await SendAsync(HttpMethod.Post, "/api/v5/trade/close-position", body, true, ct).ConfigureAwait(false);
                report.Add($"{inst}: {S(p, "pos")} kontrat kapatıldı");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Add($"{inst}: KAPATILAMADI: {ex.Message}");
            }
        }
        if (report.Count == 0) report.Add("Açık vadeli pozisyon yok.");
        return report;
    }

    private async Task<List<string>> EmergencySellAsync(string symbol, CancellationToken ct)
    {
        var pos = await GetPositionAsync(symbol, ct).ConfigureAwait(false);
        if (pos.Amount <= 0) return new() { $"{symbol}: programın tuttuğu satılabilir miktar yok." };
        var r = await PlaceMarketOrderAsync(symbol, buy: false, pos.Amount, reduceOnly: true, ClientOrderIds.Next("x"), ct).ConfigureAwait(false);
        return new() { $"{symbol}: {r.ExecutedQty.ToString(CultureInfo.InvariantCulture)} satıldı (emir #{r.OrderId}, {r.Status})" };
    }
}
