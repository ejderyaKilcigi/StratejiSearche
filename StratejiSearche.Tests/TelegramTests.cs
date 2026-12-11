using System.Net;
using System.Text;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class TelegramTests
{
    private const string Token = "123456:TEST-token_abc";

    private class FakeHandler : HttpMessageHandler
    {
        public readonly List<(string Url, string Body)> Requests = new();
        public Func<int, HttpResponseMessage> Respond = _ => Json(HttpStatusCode.OK, "{\"ok\":true,\"result\":{}}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Requests) Requests.Add((request.RequestUri!.ToString(), body));
            return Respond(Requests.Count);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Sends_message_to_bot_api_with_chat_id_and_text()
    {
        var h = new FakeHandler();
        await using var n = new TelegramNotifier(Token, "987", h);

        var (ok, err) = await n.SendNowAsync("Merhaba ✅");

        Assert.True(ok, err);
        var (url, body) = Assert.Single(h.Requests);
        Assert.Equal($"https://api.telegram.org/bot{Token}/sendMessage", url);
        var form = body.Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
        Assert.Equal("987", form["chat_id"]);
        Assert.Equal("Merhaba ✅", form["text"]);
    }

    [Fact]
    public async Task Errors_are_explained_and_never_contain_the_token()
    {
        var h = new FakeHandler { Respond = _ => Json(HttpStatusCode.BadRequest, "{\"ok\":false,\"description\":\"Bad Request: chat not found\"}") };
        await using var n = new TelegramNotifier(Token, "1", h);

        var (ok, err) = await n.SendNowAsync("x");

        Assert.False(ok);
        Assert.Contains("Chat ID", err);
        Assert.DoesNotContain(Token, err);
    }

    [Fact]
    public async Task Invalid_token_is_reported()
    {
        var h = new FakeHandler { Respond = _ => Json(HttpStatusCode.Unauthorized, "{\"ok\":false,\"description\":\"Unauthorized\"}") };
        await using var n = new TelegramNotifier(Token, "1", h);

        var (ok, err) = await n.SendNowAsync("x");

        Assert.False(ok);
        Assert.Contains("token geçersiz", err);
    }

    [Fact]
    public async Task Queued_messages_are_sent_in_order_and_rate_limit_is_retried()
    {
        var h = new FakeHandler
        {
            Respond = i => i == 2
                ? Json((HttpStatusCode)429, "{\"ok\":false,\"description\":\"Too Many Requests\",\"parameters\":{\"retry_after\":1}}")
                : Json(HttpStatusCode.OK, "{\"ok\":true}")
        };
        var n = new TelegramNotifier(Token, "1", h) { MinInterval = TimeSpan.Zero };
        var errors = new List<string>();
        n.Error += errors.Add;

        n.Enqueue("bir");
        n.Enqueue("iki");
        n.Enqueue("üç");
        await n.DisposeAsync();   // kuyruk boşalana kadar bekler

        var texts = h.Requests.Select(r => Uri.UnescapeDataString(r.Body.Split("text=")[1].Split('&')[0].Replace('+', ' '))).ToList();
        Assert.Equal(new[] { "bir", "iki", "iki", "üç" }, texts);   // "iki" hız sınırından sonra tekrar denendi
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Long_messages_are_truncated()
    {
        var h = new FakeHandler();
        await using var n = new TelegramNotifier(Token, "1", h);
        await n.SendNowAsync(new string('a', 10_000));

        var text = Uri.UnescapeDataString(h.Requests[0].Body.Split("text=")[1].Split('&')[0]);
        Assert.True(text.Length <= TelegramNotifier.MaxLength + 1);
    }

    [Fact]
    public async Task Finds_chat_ids_from_updates()
    {
        var h = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK,
                "{\"ok\":true,\"result\":[" +
                "{\"update_id\":1,\"message\":{\"chat\":{\"id\":555,\"first_name\":\"Ali\",\"username\":\"ali\",\"type\":\"private\"},\"text\":\"/start\"}}," +
                "{\"update_id\":2,\"message\":{\"chat\":{\"id\":555,\"first_name\":\"Ali\",\"type\":\"private\"},\"text\":\"tekrar\"}}," +
                "{\"update_id\":3,\"message\":{\"chat\":{\"id\":-100777,\"title\":\"Sinyaller\",\"type\":\"group\"},\"text\":\"x\"}}]}")
        };

        var chats = await TelegramNotifier.FindChatsAsync(Token, h);

        Assert.Equal(2, chats.Count);
        Assert.Equal(("555", "Ali (@ali)"), chats[0]);
        Assert.Equal(("-100777", "Sinyaller"), chats[1]);
    }

    [Fact]
    public void Format_includes_symbol_strategy_and_paper_note()
    {
        var e = new PaperEvent(new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc), PaperEventKind.Signal, "Sinyal: LONG");
        string text = TelegramNotifier.Format(e, "BTCUSDT", "1h", "EMA 20/50");

        Assert.Contains("SİNYAL", text);
        Assert.Contains("BTCUSDT 1h", text);
        Assert.Contains("EMA 20/50", text);
        Assert.Contains("gerçek emir yok", text);
    }

    [Theory]
    [InlineData(PaperEventKind.Signal, false)]
    [InlineData(PaperEventKind.Open, true)]
    [InlineData(PaperEventKind.Info, true)]
    public void Options_filter_event_kinds(PaperEventKind kind, bool expected)
    {
        var o = new TelegramOptions { SendSignals = false };
        Assert.Equal(expected, o.Wants(kind));
    }
}
