using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StratejiSearche.Core;

/// <summary>
/// TradingView'in grafik sayfasının kullandığı (resmi olmayan, oturum açmadan) veri bağlantısı.
/// Sadece kripto piyasa göstergeleri için kullanılır: CRYPTOCAP:BTC.D, USDT.D, TOTAL...
/// Resmi bir API değildir; TradingView değiştirirse çalışmayı bırakabilir (o zaman CoinGecko'ya düşülür).
/// </summary>
public class TradingViewService
{
    private const string Url = "wss://data.tradingview.com/socket.io/websocket?from=chart%2F&type=chart";
    /// <summary>Tek WebSocket mesajının en büyük boyutu (bayt).</summary>
    private const int MaxMessageBytes = 32 * 1024 * 1024;
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private static readonly Dictionary<string, (DateTime At, List<Candle> Candles)> Cache = new();
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Aynı sembol / zaman dilimi bu süre içinde tekrar istenirse önbellekten verilir.</summary>
    public static TimeSpan CacheFor { get; set; } = TimeSpan.FromSeconds(20);

    public static string TvSymbol(string symbol) => "CRYPTOCAP:" + symbol.Trim().ToUpperInvariant();

    public static string TvInterval(string interval) => interval switch
    {
        "1m" => "1", "5m" => "5", "15m" => "15", "30m" => "30",
        "1h" => "60", "4h" => "240", "1d" => "1D", "1w" => "1W",
        _ => "60"
    };

    /// <summary>startUtc'den bugüne mumlar (en sondaki devam eden mum dahil).</summary>
    public async Task<List<Candle>> GetCandlesAsync(string symbol, string interval, DateTime startUtc, CancellationToken ct = default)
    {
        var span = AlertEvaluator.IntervalSpan(interval);
        var now = DateTime.UtcNow;
        int bars = (int)Math.Clamp(Math.Ceiling((now - startUtc).TotalMinutes / Math.Max(1, span.TotalMinutes)) + 2, 10, 5000);
        string key = symbol.ToUpperInvariant() + "|" + interval;

        lock (Cache)
            if (Cache.TryGetValue(key, out var c) && now - c.At < CacheFor && c.Candles.Count > 0 &&
                (c.Candles[0].OpenTime <= startUtc || c.Candles.Count >= bars))
                return c.Candles.Where(x => x.OpenTime >= startUtc - span).ToList();

        await Gate.WaitAsync(ct);
        try
        {
            var list = await FetchAsync(TvSymbol(symbol), TvInterval(interval), bars, ct);
            lock (Cache)
            {
                // önbellekte daha uzun geçmiş varsa birleştir (canlı yenilemeler kısa istekler yapar)
                if (Cache.TryGetValue(key, out var old) && old.Candles.Count > 0 && list.Count > 0 && old.Candles[0].OpenTime < list[0].OpenTime)
                    list = old.Candles.Where(x => x.OpenTime < list[0].OpenTime).Concat(list).ToList();
                Cache[key] = (DateTime.UtcNow, list);
            }
            return list.Where(x => x.OpenTime >= startUtc - span).ToList();
        }
        finally { Gate.Release(); }
    }

    /// <summary>Günlük mumlardan son değer ve 24 saatlik (bir önceki günlük kapanışa göre) değişim.</summary>
    public async Task<MarketTicker?> GetTickerAsync(string symbol, CancellationToken ct = default)
    {
        var d = await GetCandlesAsync(symbol, "1d", DateTime.UtcNow.AddDays(-5), ct);
        if (d.Count == 0) return null;
        var last = d[^1];
        decimal prev = d.Count > 1 ? d[^2].Close : last.Open;
        decimal chg = last.Close - prev;
        return new MarketTicker(symbol.ToUpperInvariant(), last.Close, chg, prev != 0 ? Math.Round(chg / prev * 100, 4) : 0,
            last.High, last.Low, 0, 0);
    }

    private static async Task<List<Candle>> FetchAsync(string tvSymbol, string tvInterval, int bars, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", "https://www.tradingview.com");
        ws.Options.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        await ws.ConnectAsync(new Uri(Url), token);

        string session = "cs_" + Guid.NewGuid().ToString("N")[..12];
        async Task Send(string method, params object[] p)
        {
            var bytes = Encoding.UTF8.GetBytes(Frame(JsonSerializer.Serialize(new { m = method, p }, Json)));
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, token);
        }

        await Send("set_auth_token", "unauthorized_user_token");
        await Send("chart_create_session", session, "");
        await Send("resolve_symbol", session, "sds_sym_1",
            "=" + JsonSerializer.Serialize(new { symbol = tvSymbol, adjustment = "splits" }, Json));
        await Send("create_series", session, "sds_1", "s1", "sds_sym_1", tvInterval, bars, "");

        var candles = new List<Candle>();
        var buf = new byte[1 << 16];
        using var message = new MemoryStream();
        while (ws.State == WebSocketState.Open)
        {
            message.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buf, token);
                if (r.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("TradingView bağlantıyı kapattı.");
                // Dış kaynaktan gelen tek mesaj sınırsız büyüyüp belleği doldurmasın
                if (message.Length + r.Count > MaxMessageBytes)
                    throw new InvalidOperationException("TradingView: beklenmeyen büyüklükte yanıt, bağlantı kesildi.");
                message.Write(buf, 0, r.Count);
            } while (!r.EndOfMessage);

            // Baytlar mesaj tamamlanınca çözülür: parçalara bölünmüş çok baytlı UTF-8 karakterler bozulmaz
            string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            foreach (var msg in SplitFrames(text))
            {
                if (msg.StartsWith("~h~", StringComparison.Ordinal))
                {
                    // canlı tutma: aynısı geri gönderilir
                    await ws.SendAsync(Encoding.UTF8.GetBytes(Frame(msg)), WebSocketMessageType.Text, true, token);
                    continue;
                }
                if (!msg.StartsWith("{", StringComparison.Ordinal)) continue;
                using var doc = JsonDocument.Parse(msg);
                if (!doc.RootElement.TryGetProperty("m", out var m)) continue;
                switch (m.GetString())
                {
                    case "timescale_update":
                    case "du":
                        MergeSeries(candles, doc.RootElement);
                        break;
                    case "series_completed":
                        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
                        return candles;
                    case "symbol_error":
                    case "critical_error":
                    case "series_error":
                    case "protocol_error":
                        throw new InvalidOperationException($"TradingView: {tvSymbol} verisi alınamadı ({m.GetString()}).");
                }
            }
        }
        return candles;
    }

    /// <summary>TradingView çerçevesi: ~m~uzunluk~m~içerik.</summary>
    public static string Frame(string payload) => $"~m~{payload.Length}~m~{payload}";

    private static readonly Regex FrameHead = new(@"~m~(\d+)~m~", RegexOptions.Compiled);

    /// <summary>Bir pakette birden fazla çerçeve olabilir.</summary>
    public static List<string> SplitFrames(string data)
    {
        var list = new List<string>();
        int pos = 0;
        while (pos < data.Length)
        {
            var mm = FrameHead.Match(data, pos);
            if (!mm.Success || mm.Index != pos) break;
            int len = int.Parse(mm.Groups[1].Value);
            int start = mm.Index + mm.Length;
            if (start + len > data.Length) len = data.Length - start;
            list.Add(data.Substring(start, len));
            pos = start + len;
        }
        return list;
    }

    /// <summary>"timescale_update"/"du" mesajındaki mumları listeye ekler (aynı zamanlı mum güncellenir).</summary>
    public static void MergeSeries(List<Candle> candles, JsonElement root)
    {
        if (!root.TryGetProperty("p", out var p) || p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 2) return;
        var body = p[1];
        if (body.ValueKind != JsonValueKind.Object) return;
        foreach (var prop in body.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object || !prop.Value.TryGetProperty("s", out var s) || s.ValueKind != JsonValueKind.Array) continue;
            foreach (var bar in s.EnumerateArray())
            {
                if (!bar.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() < 5) continue;
                var t = DateTimeOffset.FromUnixTimeSeconds((long)v[0].GetDouble()).UtcDateTime;
                decimal D(int i) => (decimal)v[i].GetDouble();
                var c = new Candle(t, D(1), D(2), D(3), D(4), v.GetArrayLength() > 5 && v[5].ValueKind == JsonValueKind.Number ? D(5) : 0);
                int idx = candles.FindIndex(x => x.OpenTime == t);
                if (idx >= 0) candles[idx] = c;
                else candles.Add(c);
            }
        }
        candles.Sort((a, b) => a.OpenTime.CompareTo(b.OpenTime));
    }
}
