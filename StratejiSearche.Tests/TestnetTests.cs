using System.Net;
using System.Text;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class TestnetTests
{
    private sealed class FakeApi : ITestnetApi
    {
        public decimal Amount, Entry;
        public decimal Price = 100m;
        public readonly List<(bool Buy, decimal Qty, bool Reduce)> Orders = new();
        public int Leverage;

        public Task<TestnetSymbolRules> GetSymbolRulesAsync(string symbol, CancellationToken ct) =>
            Task.FromResult(new TestnetSymbolRules(symbol, 0.001m, 0.001m, 1000m, 5m, 0.1m));
        public Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct) { Leverage = leverage; return Task.CompletedTask; }
        public Task<TestnetPosition> GetPositionAsync(string symbol, CancellationToken ct) =>
            Task.FromResult(new TestnetPosition(symbol, Amount, Entry, Price, 0, Leverage));
        public Task<TestnetBalance> GetBalanceAsync(CancellationToken ct) => Task.FromResult(new TestnetBalance(1000, 1000, 0));
        public readonly List<TestnetAlgoOrder> Algo = new();
        public int CancelAllCalls;
        /// <summary>İptal çağrısı sırasında borsadaki emrin tetiklendiğini taklit eder.</summary>
        public bool TriggerOnCancel;

        public Task<TestnetAlgoOrder> PlaceClosePositionTriggerAsync(string symbol, bool buy, string type, decimal triggerPrice, string clientAlgoId, CancellationToken ct)
        {
            var o = new TestnetAlgoOrder(Algo.Count + 100, clientAlgoId, type, buy ? "BUY" : "SELL", triggerPrice, "NEW");
            Algo.Add(o);
            return Task.FromResult(o);
        }
        public Task<List<TestnetAlgoOrder>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct) => Task.FromResult(Algo.ToList());
        public Task CancelAllAlgoOrdersAsync(string symbol, CancellationToken ct)
        {
            CancelAllCalls++;
            Algo.Clear();
            if (TriggerOnCancel) { Amount = 0; TriggerOnCancel = false; }
            return Task.CompletedTask;
        }

        public Task<TestnetOrderResult> PlaceMarketOrderAsync(string symbol, bool buy, decimal quantity, bool reduceOnly, string clientId, CancellationToken ct)
        {
            Orders.Add((buy, quantity, reduceOnly));
            decimal signed = buy ? quantity : -quantity;
            if (Amount == 0 || Math.Sign(Amount) == Math.Sign(signed)) Entry = Price;
            Amount += signed;
            return Task.FromResult(new TestnetOrderResult(Orders.Count, clientId, "FILLED", buy ? "BUY" : "SELL", quantity, Price));
        }
    }

    [Fact]
    public async Task Executor_opens_reverses_and_flattens_with_reduce_only_closes()
    {
        var api = new FakeApi();
        var ex = new TestnetExecutor(api, "BTCUSDT", marginUsdt: 100m, leverage: 3);
        await ex.StartAsync(CancellationToken.None);
        Assert.Equal(3, api.Leverage);

        await ex.SyncAsync(1, 100m, 100m, CancellationToken.None);          // long aç: 100×3/100 = 3
        Assert.Equal((true, 3m, false), api.Orders[^1]);
        Assert.Equal(3m, api.Amount);

        await ex.SyncAsync(1, 100m, 100m, CancellationToken.None);          // aynı yön: emir yok
        Assert.Single(api.Orders);

        api.Price = 120m;
        await ex.SyncAsync(-1, 120m, 120m, CancellationToken.None);         // ters çevir: önce reduce-only kapat, sonra short
        Assert.Equal((false, 3m, true), api.Orders[1]);
        Assert.Equal((false, 2.5m, false), api.Orders[2]);
        Assert.Equal(-2.5m, api.Amount);

        await ex.SyncAsync(0, 120m, 120m, CancellationToken.None);          // düz
        Assert.Equal((true, 2.5m, true), api.Orders[^1]);
        Assert.Equal(0m, api.Amount);
        Assert.Equal(4, ex.Fills.Count);
        await ex.DisposeAsync();
    }

    [Fact]
    public async Task Quantity_respects_step_and_minimum_notional()
    {
        var ex = new TestnetExecutor(new FakeApi(), "BTCUSDT", 10m, 1);
        await ex.StartAsync(CancellationToken.None);
        Assert.Equal(0.003m, ex.QuantityFor(3000m));   // 10/3000 = 0.00333 → 0.003
        Assert.Equal(0m, ex.QuantityFor(20000m));       // 0.0005 < en küçük miktar (0.001)
        await ex.DisposeAsync();

        var small = new TestnetExecutor(new FakeApi(), "BTCUSDT", 4.5m, 1);
        await small.StartAsync(CancellationToken.None);
        Assert.Equal(0m, small.QuantityFor(1m));        // 4.5 USDT < en küçük tutar (5)
        await small.DisposeAsync();
    }

    [Fact]
    public void Slippage_sign_depends_on_side()
    {
        var buyWorse = new TestnetFill(DateTime.UtcNow, "Aç", "BUY", 1, 101, 100, 1, "FILLED");
        var sellWorse = new TestnetFill(DateTime.UtcNow, "Aç", "SELL", 1, 99, 100, 1, "FILLED");
        Assert.Equal(1m, buyWorse.SlippagePct);
        Assert.Equal(1m, sellWorse.SlippagePct);
    }

    [Fact]
    public void Only_testnet_hosts_are_accepted()
    {
        Assert.Throws<ArgumentException>(() => new BinanceTestnetClient("k", "s", "fapi.binance.com"));
        Assert.Throws<ArgumentException>(() => new BinanceTestnetClient("k", "s", "api.binance.com"));
        using var ok = new BinanceTestnetClient("k", "s", TestnetHosts.Demo);
        Assert.Equal("demo-fapi.binance.com", ok.Host);
    }

    [Fact]
    public void Signature_matches_binance_documentation_example()
    {
        const string secret = "NhqPtmdSJYdKjVHjA7PZj4Mge3R5YNiP1e3UZjInClVN65XAbvqqM6A7H5fATj0j";
        const string query = "symbol=LTCBTC&side=BUY&type=LIMIT&timeInForce=GTC&quantity=1&price=0.1&recvWindow=5000&timestamp=1499827319559";
        Assert.Equal("c8db56825ae71d6d79447849e617115f4a920fa2acdcab2b053c4b2838bd6b71",
            BinanceTestnetClient.Sign(query, Encoding.UTF8.GetBytes(secret)));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            string path = request.RequestUri!.AbsolutePath;
            string body = path switch
            {
                "/fapi/v1/time" => "{\"serverTime\":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "}",
                "/fapi/v2/balance" => "[{\"asset\":\"USDT\",\"balance\":\"15000.5\",\"availableBalance\":\"14000\",\"crossUnPnl\":\"1.5\"}]",
                "/fapi/v1/order" => "{\"orderId\":42,\"clientOrderId\":\"x\",\"status\":\"FILLED\",\"executedQty\":\"0.010\",\"avgPrice\":\"0.00\",\"cumQuote\":\"600.0\"}",
                _ => "{\"code\":-1121,\"msg\":\"Invalid symbol.\"}"
            };
            var code = body.Contains("\"code\"") ? HttpStatusCode.BadRequest : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Client_signs_requests_and_never_leaks_secret_in_errors()
    {
        var h = new RecordingHandler();
        using var c = new BinanceTestnetClient("KEY123", "SECRET456", TestnetHosts.Demo, h);

        var bal = await c.GetBalanceAsync(CancellationToken.None);
        Assert.Equal(15000.5m, bal.WalletBalance);
        var req = h.Requests.Last();
        Assert.Equal("demo-fapi.binance.com", req.RequestUri!.Host);
        Assert.Equal("KEY123", req.Headers.GetValues("X-MBX-APIKEY").Single());
        Assert.Contains("timestamp=", req.RequestUri.Query);
        Assert.Contains("&signature=", req.RequestUri.Query);
        Assert.DoesNotContain("SECRET456", req.RequestUri.ToString());

        var r = await c.PlaceMarketOrderAsync("BTCUSDT", true, 0.01m, false, "cid1", CancellationToken.None);
        Assert.Equal(60000m, r.AvgPrice);   // avgPrice yoksa cumQuote / miktar
        Assert.Contains("type=MARKET", h.Requests.Last().RequestUri!.Query);
        Assert.DoesNotContain("reduceOnly", h.Requests.Last().RequestUri!.Query);

        var err = await Assert.ThrowsAsync<BinanceApiException>(() => c.GetPositionAsync("XXX", CancellationToken.None));
        Assert.Equal(-1121, err.Code);
        Assert.DoesNotContain("SECRET456", err.Message);
        Assert.DoesNotContain("KEY123", err.Message);
        Assert.DoesNotContain("signature", err.Message);
    }

    [Fact]
    public async Task Opening_places_exchange_stop_and_take_profit_with_close_position()
    {
        var api = new FakeApi();
        var ex = new TestnetExecutor(api, "BTCUSDT", 100m, 2, stopLossPct: 0.03m, takeProfitPct: 0.06m);
        await ex.StartAsync(CancellationToken.None);

        await ex.SyncAsync(1, 100m, 100m, CancellationToken.None);   // long @100
        Assert.Equal(2, api.Algo.Count);
        var stop = api.Algo.Single(a => a.Type == "STOP_MARKET");
        var tp = api.Algo.Single(a => a.Type == "TAKE_PROFIT_MARKET");
        Assert.Equal(97m, stop.TriggerPrice);
        Assert.Equal(106m, tp.TriggerPrice);
        Assert.Equal("SELL", stop.Side);                              // long'u kapatmak için satış
        Assert.Equal(97m, ex.ActiveStop);

        api.Price = 110m;
        await ex.SyncAsync(-1, 110m, 110m, CancellationToken.None);  // ters çevir: eski koruma iptal, yenisi short için
        Assert.True(api.CancelAllCalls >= 1);
        Assert.Equal(2, api.Algo.Count);
        Assert.Equal(113.3m, api.Algo.Single(a => a.Type == "STOP_MARKET").TriggerPrice);
        Assert.Equal("BUY", api.Algo[0].Side);
        await ex.DisposeAsync();
    }

    [Fact]
    public async Task No_double_close_when_exchange_stop_fires_during_app_exit()
    {
        var api = new FakeApi();
        var ex = new TestnetExecutor(api, "BTCUSDT", 100m, 1, stopLossPct: 0.02m);
        await ex.StartAsync(CancellationToken.None);
        await ex.SyncAsync(1, 100m, 100m, CancellationToken.None);
        int ordersBefore = api.Orders.Count;

        api.TriggerOnCancel = true;                                    // iptal ederken borsadaki stop tetikleniyor
        await ex.SyncAsync(0, 99m, 99m, CancellationToken.None);
        Assert.Equal(ordersBefore, api.Orders.Count);                  // ikinci (reduce-only) kapatma gönderilmedi
        Assert.Equal(0m, api.Amount);
        await ex.DisposeAsync();
    }

    [Fact]
    public async Task Exchange_side_exit_is_detected_and_leftover_orders_cancelled()
    {
        var api = new FakeApi();
        var ex = new TestnetExecutor(api, "BTCUSDT", 100m, 1, 0.02m, 0.04m);
        var events = new List<PaperEvent>();
        ex.EventRaised += e => { lock (events) events.Add(e); };
        await ex.StartAsync(CancellationToken.None);
        ex.OnTarget(1, 100m, 100m);                                    // gerçek akış: paper long'a geçti
        for (int i = 0; i < 100 && api.Algo.Count < 2; i++) await Task.Delay(10);
        Assert.Equal(2, api.Algo.Count);

        api.Amount = 0;                                                // stop borsada tetiklendi, TP hâlâ duruyor
        api.Algo.RemoveAll(a => a.Type == "STOP_MARKET");
        await ex.CheckExchangeExitAsync(CancellationToken.None);
        Assert.Empty(api.Algo);
        Assert.Contains(events, e => e.Kind == PaperEventKind.Close && e.Message.Contains("borsada kapandı"));

        // paper hâlâ long olsa da yeniden açılmaz (aynı hedef tekrar gelirse emir yok)
        int n = api.Orders.Count;
        ex.OnTarget(1, 100m, 100m);
        await Task.Delay(50);
        Assert.Equal(n, api.Orders.Count);
        await ex.DisposeAsync();
    }

    [Fact]
    public async Task Restart_reconciles_existing_position_and_orphan_orders()
    {
        // pozisyon var, koruma yok: eksik emirler konur
        var api = new FakeApi { Amount = -2m, Entry = 50m };
        var ex = new TestnetExecutor(api, "BTCUSDT", 100m, 1, 0.1m, 0.2m);
        await ex.StartAsync(CancellationToken.None);
        Assert.Equal(55m, api.Algo.Single(a => a.Type == "STOP_MARKET").TriggerPrice);
        Assert.Equal(40m, api.Algo.Single(a => a.Type == "TAKE_PROFIT_MARKET").TriggerPrice);
        await ex.DisposeAsync();

        // pozisyon var, stop zaten borsada: yalnızca eksik olan hedef eklenir
        var api2 = new FakeApi { Amount = 1m, Entry = 100m };
        api2.Algo.Add(new TestnetAlgoOrder(1, "old", "STOP_MARKET", "SELL", 95m, "NEW"));
        var ex2 = new TestnetExecutor(api2, "BTCUSDT", 100m, 1, 0.05m, 0.1m);
        await ex2.StartAsync(CancellationToken.None);
        Assert.Single(api2.Algo, a => a.Type == "STOP_MARKET");
        Assert.Single(api2.Algo, a => a.Type == "TAKE_PROFIT_MARKET");
        Assert.Equal(95m, ex2.ActiveStop);
        await ex2.DisposeAsync();

        // pozisyon yok ama geride emir kalmış: iptal edilir
        var api3 = new FakeApi();
        api3.Algo.Add(new TestnetAlgoOrder(1, "old", "TAKE_PROFIT_MARKET", "SELL", 120m, "NEW"));
        var ex3 = new TestnetExecutor(api3, "BTCUSDT", 100m, 1, 0.05m, 0.1m);
        await ex3.StartAsync(CancellationToken.None);
        Assert.Empty(api3.Algo);
        await ex3.DisposeAsync();
    }

    [Fact]
    public void Algo_order_response_is_parsed()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(
            "{\"algoId\":2146760,\"clientAlgoId\":\"abc\",\"algoType\":\"CONDITIONAL\",\"orderType\":\"STOP_MARKET\",\"side\":\"SELL\",\"triggerPrice\":\"97.50\",\"algoStatus\":\"NEW\"}");
        var o = TestnetAlgoParsing.Parse(doc.RootElement);
        Assert.Equal(2146760, o.AlgoId);
        Assert.Equal("STOP_MARKET", o.Type);
        Assert.Equal(97.5m, o.TriggerPrice);
    }
}
