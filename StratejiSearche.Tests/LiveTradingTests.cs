using System.Net;
using System.Text;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class LiveTradingTests
{
    private sealed class FakeLive : ILiveExchangeApi
    {
        public decimal Amount, Mark = 100m;
        public int Orders, LeverageSet;
        public string Name => "Sahte";
        public bool IsSpot => false;
        public Task EnsureReadyAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<List<string>> EmergencyCloseAllAsync(string symbol, CancellationToken ct) => Task.FromResult(new List<string> { "ok" });
        public Task<TestnetSymbolRules> GetSymbolRulesAsync(string symbol, CancellationToken ct) => Task.FromResult(new TestnetSymbolRules(symbol, 0.001m, 0.001m, 1000m, 5m, 0.1m));
        public Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct) { LeverageSet = leverage; return Task.CompletedTask; }
        public Task<TestnetPosition> GetPositionAsync(string symbol, CancellationToken ct) => Task.FromResult(new TestnetPosition(symbol, Amount, Mark, Mark, 0, 1));
        public Task<TestnetBalance> GetBalanceAsync(CancellationToken ct) => Task.FromResult(new TestnetBalance(1000, 1000, 0));
        public Task<TestnetOrderResult> PlaceMarketOrderAsync(string symbol, bool buy, decimal quantity, bool reduceOnly, string clientId, CancellationToken ct)
        {
            Orders++;
            Amount += buy ? quantity : -quantity;
            return Task.FromResult(new TestnetOrderResult(Orders, clientId, "FILLED", buy ? "BUY" : "SELL", quantity, Mark));
        }
        public Task<TestnetAlgoOrder> PlaceClosePositionTriggerAsync(string symbol, bool buy, string type, decimal triggerPrice, string clientAlgoId, CancellationToken ct) =>
            Task.FromResult(new TestnetAlgoOrder(1, clientAlgoId, type, buy ? "BUY" : "SELL", triggerPrice, "NEW"));
        public Task<List<TestnetAlgoOrder>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct) => Task.FromResult(new List<TestnetAlgoOrder>());
        public Task CancelAllAlgoOrdersAsync(string symbol, CancellationToken ct) => Task.CompletedTask;
    }

    [Theory]
    [InlineData("BTCUSDT", true, "BTC-USDT-SWAP")]
    [InlineData("ethusdt", false, "ETH-USDT")]
    [InlineData("SOLUSDC", true, "SOL-USDC-SWAP")]
    public void Okx_instrument_ids(string symbol, bool swap, string expected) =>
        Assert.Equal(expected, LiveSymbols.OkxInstId(symbol, swap));

    [Fact]
    public void Base_and_quote_assets()
    {
        Assert.Equal("BTC", LiveSymbols.BaseAsset("BTCUSDT"));
        Assert.Equal("USDT", LiveSymbols.QuoteAsset("BTCUSDT"));
        Assert.Throws<ArgumentException>(() => LiveSymbols.OkxInstId("ETHBTC", true));
    }

    [Fact]
    public async Task Guard_refuses_leverage_above_limit()
    {
        var g = new GuardedLiveApi(new FakeLive(), new LiveLimits(1000, 3, 10));
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.SetLeverageAsync("BTCUSDT", 5, default));
        await g.SetLeverageAsync("BTCUSDT", 3, default);
    }

    [Fact]
    public async Task Guard_refuses_position_above_max_notional_but_allows_closing()
    {
        var fake = new FakeLive();
        var g = new GuardedLiveApi(fake, new LiveLimits(100, 3, 10));
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.PlaceMarketOrderAsync("BTCUSDT", true, 2m, false, "a", default));   // 200 USDT
        Assert.Equal(0, fake.Orders);
        await g.PlaceMarketOrderAsync("BTCUSDT", true, 0.9m, false, "b", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.PlaceMarketOrderAsync("BTCUSDT", true, 0.5m, false, "c", default));
        await g.PlaceMarketOrderAsync("BTCUSDT", false, 0.9m, true, "d", default);   // kapatma serbest
        Assert.Equal(2, fake.Orders);
    }

    [Fact]
    public async Task Guard_daily_order_limit_resets_next_day_and_spares_closes()
    {
        var now = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var fake = new FakeLive();
        var g = new GuardedLiveApi(fake, new LiveLimits(10_000, 3, 2), () => now);
        await g.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "1", default);
        await g.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "2", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "3", default));
        await g.PlaceMarketOrderAsync("BTCUSDT", false, 0.02m, true, "4", default);
        now = now.AddDays(1);
        await g.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "5", default);
        Assert.Equal(4, fake.Orders);
    }

    [Fact]
    public async Task Kill_switch_blocks_new_positions_only()
    {
        var fake = new FakeLive { Amount = 0.5m };
        var g = new GuardedLiveApi(fake, new LiveLimits(10_000, 3, 100));
        try
        {
            LiveKillSwitch.Engage();
            await Assert.ThrowsAsync<InvalidOperationException>(() => g.PlaceMarketOrderAsync("BTCUSDT", true, 0.1m, false, "x", default));
            await g.PlaceMarketOrderAsync("BTCUSDT", false, 0.5m, true, "y", default);
            Assert.Equal(1, fake.Orders);
        }
        finally { LiveKillSwitch.Reset(); }
    }

    [Fact]
    public async Task Executor_caps_notional_and_long_only_turns_short_into_flat()
    {
        var fake = new FakeLive();
        var ex = new TestnetExecutor(fake, "BTCUSDT", marginUsdt: 100m, leverage: 5, label: "CANLI", longOnly: true, maxNotionalUsdt: 50m);
        await ex.StartAsync(default);
        Assert.Equal(0.5m, ex.QuantityFor(100m));   // 500 değil 50 USDT
        ex.OnTarget(1, 100m, 100m);
        ex.OnTarget(-1, 100m, 100m);                 // spot: short = düz
        await ex.DisposeAsync();                     // kuyruk biter
        Assert.Equal(0m, fake.Amount);
        Assert.Equal(2, fake.Orders);
        Assert.Equal("BUY", ex.Fills[0].Side);
        Assert.Equal(0.5m, ex.Fills[0].Quantity);
    }

    [Fact]
    public void Live_clients_only_talk_to_their_own_hosts()
    {
        using var b = BinanceFuturesClient.Live("k", "s");
        Assert.Equal(LiveHosts.BinanceFutures, b.Host);
        Assert.Throws<ArgumentException>(() => new BinanceTestnetClient("k", "s", LiveHosts.BinanceFutures));
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("https://evil.example.com/steal");
            return Task.FromResult(r);
        }
    }

    [Fact]
    public async Task Redirects_are_refused_so_keys_never_reach_another_host()
    {
        var inner = new HttpClientHandler();
        using var http = new HttpClient(new HostAllowListHandler(inner, new[] { LiveHosts.Okx }, "Güvenlik"));
        Assert.False(inner.AllowAutoRedirect);

        using var c = new OkxClient("KEY", "SECRET", "PASS", LiveMarket.Futures, demo: true, handler: new RedirectHandler());
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => c.GetSymbolRulesAsync("BTCUSDT", default));
        Assert.Contains("yönlendir", e.Message);
    }

    [Fact]
    public async Task Daily_limit_is_shared_across_sessions_and_closes_do_not_count()
    {
        var now = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var counter = new InMemoryLiveOrderCounter();
        var fake = new FakeLive();
        var first = new GuardedLiveApi(fake, new LiveLimits(10_000, 3, 2), () => now, counter);
        await first.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "1", default);
        await first.PlaceMarketOrderAsync("BTCUSDT", false, 0.01m, true, "2", default);   // kapatma sayılmaz
        Assert.Equal(1, first.OrdersToday);

        // oturum yeniden başlatıldı: yeni istemci aynı sayacı kullanır, sınır sıfırlanmaz
        var second = new GuardedLiveApi(fake, new LiveLimits(10_000, 3, 2), () => now, counter);
        await second.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "3", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "4", default));
        Assert.Equal(3, fake.Orders);
    }

    [Fact]
    public async Task Guard_refuses_order_that_exceeds_total_of_all_deals_but_allows_closing()
    {
        decimal others = 80m;
        var fake = new FakeLive();
        var g = new GuardedLiveApi(fake, new LiveLimits(100, 3, 10, MaxTotalUsdt: 120), othersNotional: () => others);
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.PlaceMarketOrderAsync("BTCUSDT", true, 0.6m, false, "a", default));   // 60 + 80 > 120
        Assert.Equal(0, fake.Orders);
        others = 50m;
        await g.PlaceMarketOrderAsync("BTCUSDT", true, 0.6m, false, "b", default);
        others = 500m;
        await g.PlaceMarketOrderAsync("BTCUSDT", false, 0.6m, true, "c", default);   // kapatma serbest
        Assert.Equal(2, fake.Orders);
    }

    [Fact]
    public async Task Drained_executor_takes_no_new_orders_but_position_is_readable()
    {
        var fake = new FakeLive();
        var ex = new TestnetExecutor(fake, "BTCUSDT", 50m, 1);
        await ex.StartAsync(default);
        ex.OnTarget(1, 100m, 100m);
        await ex.DrainAsync();
        ex.OnTarget(0, 100m, 100m);
        Assert.Equal(0.5m, (await ex.GetPositionAsync(default)).Amount);
        Assert.Equal(1, fake.Orders);
        await ex.DisposeAsync();
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public readonly List<(HttpRequestMessage Req, string Body)> Requests = new();
        public Func<HttpRequestMessage, string> Respond = _ => "{\"code\":\"0\",\"data\":[]}";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Respond(request), Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public void Okx_signature_is_base64_hmac_of_prehash()
    {
        string sig = OkxClient.Sign("2020-12-08T09:08:57.715Z", "GET", "/api/v5/account/balance?ccy=BTC", "", Encoding.UTF8.GetBytes("secret"));
        using var h = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes("secret"));
        string expected = Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes("2020-12-08T09:08:57.715ZGET/api/v5/account/balance?ccy=BTC")));
        Assert.Equal(expected, sig);
    }

    [Fact]
    public async Task Okx_swap_converts_contracts_and_signs_requests()
    {
        var h = new RecordingHandler();
        h.Respond = r =>
        {
            string p = r.RequestUri!.PathAndQuery;
            if (p.StartsWith("/api/v5/public/time")) return "{\"code\":\"0\",\"data\":[{\"ts\":\"" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "\"}]}";
            if (p.StartsWith("/api/v5/public/instruments")) return "{\"code\":\"0\",\"data\":[{\"instId\":\"BTC-USDT-SWAP\",\"ctVal\":\"0.01\",\"lotSz\":\"0.1\",\"minSz\":\"0.1\",\"maxMktSz\":\"10000\",\"tickSz\":\"0.1\"}]}";
            if (p.StartsWith("/api/v5/account/positions")) return "{\"code\":\"0\",\"data\":[{\"instId\":\"BTC-USDT-SWAP\",\"posSide\":\"net\",\"pos\":\"-3\",\"avgPx\":\"100\",\"markPx\":\"101\",\"upl\":\"-0.03\",\"lever\":\"3\"}]}";
            if (p.StartsWith("/api/v5/trade/order?")) return "{\"code\":\"0\",\"data\":[{\"ordId\":\"555\",\"state\":\"filled\",\"accFillSz\":\"2.5\",\"avgPx\":\"100.5\"}]}";
            if (p.StartsWith("/api/v5/trade/order")) return "{\"code\":\"0\",\"data\":[{\"ordId\":\"555\",\"sCode\":\"0\"}]}";
            return "{\"code\":\"0\",\"data\":[]}";
        };
        using var c = new OkxClient("KEY", "SECRET", "PASS", LiveMarket.Futures, demo: true, handler: h);

        var rules = await c.GetSymbolRulesAsync("BTCUSDT", default);
        Assert.Equal(0.001m, rules.StepSize);   // 0.1 kontrat × 0.01 BTC

        var pos = await c.GetPositionAsync("BTCUSDT", default);
        Assert.Equal(-0.03m, pos.Amount);

        var r = await c.PlaceMarketOrderAsync("BTCUSDT", true, 0.025m, false, "ss-o-1", default);
        Assert.Equal(0.025m, r.ExecutedQty);
        Assert.Equal(555, r.OrderId);

        var post = h.Requests.First(x => x.Req.Method == HttpMethod.Post && x.Req.RequestUri!.AbsolutePath == "/api/v5/trade/order");
        Assert.Contains("\"sz\":\"2.5\"", post.Body);
        Assert.Contains("\"clOrdId\":\"sso1\"", post.Body);
        Assert.Contains("\"tdMode\":\"cross\"", post.Body);
        Assert.True(post.Req.Headers.Contains("OK-ACCESS-SIGN"));
        Assert.Equal("1", post.Req.Headers.GetValues("x-simulated-trading").Single());
        Assert.All(h.Requests, x => Assert.Equal(LiveHosts.Okx, x.Req.RequestUri!.Host));
    }

    [Fact]
    public async Task Okx_error_code_is_reported()
    {
        var h = new RecordingHandler { Respond = _ => "{\"code\":\"1\",\"msg\":\"\",\"data\":[{\"sCode\":\"51008\",\"sMsg\":\"Insufficient balance\"}]}" };
        using var c = new OkxClient("KEY", "SECRET", "PASS", LiveMarket.Spot, demo: false, handler: h);
        var e = await Assert.ThrowsAsync<OkxApiException>(() => c.GetSymbolRulesAsync("BTCUSDT", default));
        Assert.Contains("Insufficient balance", e.Message);
    }

    [Fact]
    public async Task Binance_spot_tracks_only_what_it_bought()
    {
        var h = new RecordingHandler();
        decimal free = 5m;   // kullanıcının hesabında zaten 5 BTC var
        h.Respond = r =>
        {
            string p = r.RequestUri!.AbsolutePath;
            return p switch
            {
                "/api/v3/time" => "{\"serverTime\":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "}",
                "/api/v3/exchangeInfo" => "{\"symbols\":[{\"symbol\":\"BTCUSDT\",\"filters\":[{\"filterType\":\"LOT_SIZE\",\"stepSize\":\"0.00001\",\"minQty\":\"0.00001\",\"maxQty\":\"9000\"},{\"filterType\":\"NOTIONAL\",\"minNotional\":\"5\"},{\"filterType\":\"PRICE_FILTER\",\"tickSize\":\"0.01\"}]}]}",
                "/api/v3/ticker/price" => "{\"symbol\":\"BTCUSDT\",\"price\":\"100000\"}",
                "/api/v3/account" => "{\"canTrade\":true,\"balances\":[{\"asset\":\"BTC\",\"free\":\"" + free.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\",\"locked\":\"0\"},{\"asset\":\"USDT\",\"free\":\"500\",\"locked\":\"0\"}]}",
                "/api/v3/order" when r.RequestUri.Query.Contains("side=BUY") =>
                    "{\"orderId\":7,\"clientOrderId\":\"x\",\"status\":\"FILLED\",\"executedQty\":\"0.001\",\"cummulativeQuoteQty\":\"100\",\"fills\":[{\"commission\":\"0.000001\",\"commissionAsset\":\"BTC\"}]}",
                "/api/v3/order" => "{\"orderId\":8,\"clientOrderId\":\"y\",\"status\":\"FILLED\",\"executedQty\":\"0.00099\",\"cummulativeQuoteQty\":\"99\"}",
                _ => "{}"
            };
        };
        using var c = new BinanceSpotClient("k", "s", handler: h);
        Assert.Equal(0m, (await c.GetPositionAsync("BTCUSDT", default)).Amount);   // 5 BTC kullanıcının: dokunulmaz

        await c.PlaceMarketOrderAsync("BTCUSDT", true, 0.001m, false, "o", default);
        Assert.Equal(0.000999m, c.Held);
        var pos = await c.GetPositionAsync("BTCUSDT", default);
        Assert.Equal(0.00099m, pos.Amount);   // adıma aşağı yuvarlanır

        await Assert.ThrowsAsync<InvalidOperationException>(() => c.PlaceMarketOrderAsync("BTCUSDT", false, 1m, false, "s", default));   // short yok
        await c.PlaceMarketOrderAsync("BTCUSDT", false, 5m, true, "c", default);   // en fazla tuttuğu kadar satar
        var sell = h.Requests.Last(x => x.Req.RequestUri!.AbsolutePath == "/api/v3/order");
        Assert.Contains("quantity=0.00099", sell.Req.RequestUri!.Query);
        Assert.All(h.Requests, x => Assert.Equal(LiveHosts.BinanceSpot, x.Req.RequestUri!.Host));
    }
}
