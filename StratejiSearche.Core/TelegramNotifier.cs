using System.Text.Json;
using System.Threading.Channels;

namespace StratejiSearche.Core;

/// <summary>Hangi paper trading olaylarının Telegram'a gönderileceği.</summary>
public class TelegramOptions
{
    public bool Enabled { get; set; }
    public string BotToken { get; set; } = "";
    public string ChatId { get; set; } = "";
    public bool SendSignals { get; set; } = true;
    public bool SendOpens { get; set; } = true;
    public bool SendCloses { get; set; } = true;
    public bool SendWarnings { get; set; } = true;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(BotToken) && !string.IsNullOrWhiteSpace(ChatId);

    public bool Wants(PaperEventKind kind) => kind switch
    {
        PaperEventKind.Signal => SendSignals,
        PaperEventKind.Open => SendOpens,
        PaperEventKind.Close => SendCloses,
        PaperEventKind.Warning => SendWarnings,
        _ => true   // başlangıç / durdurma bilgileri
    };
}

/// <summary>
/// Telegram Bot API ile mesaj gönderir (sadece bildirim; borsaya emir göndermez).
/// Mesajlar sıraya alınır ve arka planda tek tek gönderilir, böylece paper trading hiç beklemez.
/// Hata mesajlarında bot token'ı asla görünmez.
/// </summary>
public sealed class TelegramNotifier : IAsyncDisposable
{
    public const int MaxLength = 4000;   // Telegram sınırı 4096 karakter

    private readonly HttpClient _http;
    private readonly string _token;
    private readonly string _chatId;
    private readonly Channel<string> _queue = Channel.CreateBounded<string>(
        new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;

    /// <summary>Mesajlar arasında bekleme (aynı sohbete saniyede ~1 mesaj sınırı için).</summary>
    public TimeSpan MinInterval { get; set; } = TimeSpan.FromSeconds(1.1);

    /// <summary>Gönderilemeyen mesaj için hata açıklaması (token gizlenmiş).</summary>
    public event Action<string>? Error;

    public TelegramNotifier(string botToken, string chatId, HttpMessageHandler? handler = null)
    {
        _token = botToken.Trim();
        _chatId = chatId.Trim();
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri("https://api.telegram.org");
        _http.Timeout = TimeSpan.FromSeconds(20);
        _worker = Task.Run(WorkAsync);
    }

    /// <summary>Mesajı sıraya ekler, hemen döner.</summary>
    public void Enqueue(string text) => _queue.Writer.TryWrite(Truncate(text));

    /// <summary>Mesajı hemen gönderir ve sonucu bekler (ör. "Test mesajı gönder" düğmesi).</summary>
    public async Task<(bool Ok, string Error)> SendNowAsync(string text, CancellationToken ct = default)
    {
        try
        {
            await PostAsync(Truncate(text), ct).ConfigureAwait(false);
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, Redact(ex.Message));
        }
    }

    private async Task WorkAsync()
    {
        var ct = _cts.Token;
        try
        {
            await foreach (var text in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        await PostAsync(text, ct).ConfigureAwait(false);
                        break;
                    }
                    catch (TelegramRateLimitException rl)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(rl.RetryAfterSeconds, 1, 60)), ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (attempt == 3) Error?.Invoke("Telegram mesajı gönderilemedi: " + Redact(ex.Message));
                        else await Task.Delay(TimeSpan.FromSeconds(3 * attempt), ct).ConfigureAwait(false);
                    }
                }
                await Task.Delay(MinInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task PostAsync(string text, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["chat_id"] = _chatId,
            ["text"] = text,
            ["disable_web_page_preview"] = "true"
        });
        using var resp = await _http.PostAsync($"/bot{_token}/sendMessage", content, ct).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode) return;

        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string description = $"HTTP {(int)resp.StatusCode}";
        int retryAfter = 0;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("description", out var d)) description = d.GetString() ?? description;
            if (doc.RootElement.TryGetProperty("parameters", out var p) && p.TryGetProperty("retry_after", out var ra))
                retryAfter = ra.GetInt32();
        }
        catch (JsonException) { }

        if ((int)resp.StatusCode == 429) throw new TelegramRateLimitException(retryAfter);
        throw new InvalidOperationException(Explain((int)resp.StatusCode, description));
    }

    private static string Explain(int status, string description) => status switch
    {
        401 or 404 => $"Bot token geçersiz ({description}).",
        400 when description.Contains("chat not found", StringComparison.OrdinalIgnoreCase) =>
            "Chat ID bulunamadı. Bota Telegram'dan önce bir mesaj (ör. /start) gönderdiğinden emin ol.",
        403 => $"Bot bu sohbete mesaj gönderemiyor; botu engellemiş olabilirsin ({description}).",
        _ => description
    };

    private string Redact(string message) =>
        string.IsNullOrEmpty(_token) ? message : message.Replace(_token, "***");

    private static string Truncate(string text) => text.Length <= MaxLength ? text : text[..MaxLength] + "…";

    /// <summary>
    /// Bota son mesaj atan sohbetlerin ID'lerini bulur (kullanıcı önce bota /start yazmalı).
    /// </summary>
    public static async Task<List<(string ChatId, string Name)>> FindChatsAsync(string botToken,
        HttpMessageHandler? handler = null, CancellationToken ct = default)
    {
        string token = botToken.Trim();
        using var http = handler == null ? new HttpClient() : new HttpClient(handler);
        http.BaseAddress = new Uri("https://api.telegram.org");
        http.Timeout = TimeSpan.FromSeconds(20);

        using var resp = await http.GetAsync($"/bot{token}/getUpdates", ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(resp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.NotFound
                ? "Bot token geçersiz."
                : $"Telegram hatası: HTTP {(int)resp.StatusCode}");

        var result = new List<(string, string)>();
        var seen = new HashSet<string>();
        using var doc = JsonDocument.Parse(body);
        foreach (var upd in doc.RootElement.GetProperty("result").EnumerateArray())
        {
            JsonElement msg;
            if (!upd.TryGetProperty("message", out msg) && !upd.TryGetProperty("channel_post", out msg)) continue;
            if (!msg.TryGetProperty("chat", out var chat)) continue;
            string id = chat.GetProperty("id").GetRawText();
            if (!seen.Add(id)) continue;
            string name =
                chat.TryGetProperty("title", out var t) ? t.GetString() ?? "" :
                string.Join(" ", new[] { "first_name", "last_name" }
                    .Where(k => chat.TryGetProperty(k, out _)).Select(k => chat.GetProperty(k).GetString()));
            if (chat.TryGetProperty("username", out var u)) name += $" (@{u.GetString()})";
            result.Add((id, name.Trim()));
        }
        return result;
    }

    /// <summary>Paper trading olayını Telegram mesajına çevirir.</summary>
    public static string Format(PaperEvent e, string symbol, string interval, string strategy)
    {
        string icon = e.Kind switch
        {
            PaperEventKind.Signal => "📣",
            PaperEventKind.Open => "🟢",
            PaperEventKind.Close => "🔴",
            PaperEventKind.Warning => "⚠️",
            _ => "ℹ️"
        };
        string title = e.Kind switch
        {
            PaperEventKind.Signal => "SİNYAL",
            PaperEventKind.Open => "POZİSYON AÇILDI",
            PaperEventKind.Close => "POZİSYON KAPANDI",
            PaperEventKind.Warning => "UYARI",
            _ => "BİLGİ"
        };
        return $"{icon} {title} | {symbol} {interval}\n{e.Message}\n\nStrateji: {strategy}\n{e.TimeUtc:yyyy-MM-dd HH:mm} UTC · paper trading (gerçek emir yok)";
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        // Sıradaki mesajların gitmesi için kısa süre tanı
        var done = await Task.WhenAny(_worker, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (done != _worker) _cts.Cancel();
        try { await _worker.ConfigureAwait(false); } catch { }
        _cts.Dispose();
        _http.Dispose();
    }

    private sealed class TelegramRateLimitException(int retryAfter) : Exception("Telegram hız sınırı")
    {
        public int RetryAfterSeconds { get; } = retryAfter;
    }
}
