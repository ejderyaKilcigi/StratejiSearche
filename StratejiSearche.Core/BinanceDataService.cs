using System.Globalization;
using System.Text.Json;

namespace StratejiSearche.Core;

public class BinanceDataService
{
    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("https://api.binance.com")
    };

    /// <summary>
    /// interval: 1m, 5m, 15m, 1h, 4h, 1d vb.
    /// </summary>
    public async Task<List<Candle>> GetCandlesAsync(
        string symbol, string interval, DateTime startUtc, DateTime endUtc,
        CancellationToken ct = default)
    {
        var result = new List<Candle>();
        long start = new DateTimeOffset(startUtc).ToUnixTimeMilliseconds();
        long end = new DateTimeOffset(endUtc).ToUnixTimeMilliseconds();

        while (start < end)
        {
            var url = $"/api/v3/klines?symbol={Uri.EscapeDataString(symbol)}&interval={Uri.EscapeDataString(interval)}" +
                      $"&startTime={start}&endTime={end}&limit=1000";

            using var response = await Http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var rows = doc.RootElement;
            if (rows.GetArrayLength() == 0) break;

            long lastOpenTime = start;
            foreach (var k in rows.EnumerateArray())
            {
                lastOpenTime = k[0].GetInt64();
                result.Add(new Candle(
                    DateTimeOffset.FromUnixTimeMilliseconds(lastOpenTime).UtcDateTime,
                    ParseDec(k[1]), ParseDec(k[2]), ParseDec(k[3]),
                    ParseDec(k[4]), ParseDec(k[5])));
            }

            start = lastOpenTime + 1;
            await Task.Delay(150, ct); // rate limit'e takılmamak için
        }
        return result;
    }

    private static decimal ParseDec(JsonElement e) =>
        decimal.Parse(e.GetString()!, CultureInfo.InvariantCulture);
}