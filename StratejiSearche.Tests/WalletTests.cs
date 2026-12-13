using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class WalletTests
{
    private static WalletHolding H(string sym, decimal qty, decimal buy) => new() { Symbol = sym, Quantity = qty, BuyPrice = buy };

    [Fact]
    public void Profit_is_value_minus_cost()
    {
        var r = WalletCalculator.Evaluate(H("BTCUSDT", 0.5m, 40000m), 44000m);
        Assert.Equal(20000m, r.Cost);
        Assert.Equal(22000m, r.Value);
        Assert.Equal(2000m, r.Pnl);
        Assert.Equal(10.0, r.PnlPct!.Value, 9);
    }

    [Fact]
    public void Loss_is_negative()
    {
        var r = WalletCalculator.Evaluate(H("ETHUSDT", 2m, 3000m), 2400m);
        Assert.Equal(-1200m, r.Pnl);
        Assert.Equal(-20.0, r.PnlPct!.Value, 9);
    }

    [Fact]
    public void Unknown_price_gives_no_value_or_pnl()
    {
        var r = WalletCalculator.Evaluate(H("XYZUSDT", 10m, 1m), null);
        Assert.Equal(10m, r.Cost);
        Assert.Null(r.Value);
        Assert.Null(r.Pnl);
        Assert.Null(r.PnlPct);
    }

    [Fact]
    public void Zero_buy_price_has_pnl_but_no_percent()
    {
        var r = WalletCalculator.Evaluate(H("BNBUSDT", 1m, 0m), 600m);
        Assert.Equal(600m, r.Pnl);
        Assert.Null(r.PnlPct);
    }

    [Fact]
    public void Totals_are_weighted_by_cost_and_skip_missing_prices()
    {
        var holdings = new[]
        {
            H("BTCUSDT", 0.5m, 40000m),   // maliyet 20000, değer 22000, +2000
            H("ETHUSDT", 2m, 3000m),      // maliyet 6000,  değer 4800,  -1200
            H("NOPEUSDT", 5m, 10m),       // fiyat yok: toplama girmez
        };
        var prices = new Dictionary<string, decimal> { ["BTCUSDT"] = 44000m, ["ETHUSDT"] = 2400m };
        var totals = WalletCalculator.Totals(WalletCalculator.Evaluate(holdings, prices));

        var t = Assert.Single(totals);
        Assert.Equal("USDT", t.Quote);
        Assert.Equal(26000m, t.Cost);
        Assert.Equal(26800m, t.Value);
        Assert.Equal(800m, t.Pnl);
        Assert.Equal(800.0 / 26000 * 100, t.PnlPct!.Value, 9);
        Assert.Equal(3, t.Count);
        Assert.Equal(1, t.Missing);
    }

    [Fact]
    public void Totals_are_split_by_quote_asset()
    {
        var holdings = new[] { H("BTCUSDT", 1m, 100m), H("BTCTRY", 1m, 1000m), H("SOLUSDT", 1m, 10m) };
        var prices = new Dictionary<string, decimal> { ["BTCUSDT"] = 110m, ["BTCTRY"] = 900m, ["SOLUSDT"] = 20m };
        var totals = WalletCalculator.Totals(WalletCalculator.Evaluate(holdings, prices));

        Assert.Equal(2, totals.Count);
        var usdt = totals.Single(x => x.Quote == "USDT");
        var tl = totals.Single(x => x.Quote == "TRY");
        Assert.Equal(20m, usdt.Pnl);
        Assert.Equal(-100m, tl.Pnl);
    }

    [Fact]
    public void Same_coin_bought_twice_sums_both_lots()
    {
        var holdings = new[] { H("BTCUSDT", 1m, 100m), H("BTCUSDT", 1m, 200m) };
        var prices = new Dictionary<string, decimal> { ["BTCUSDT"] = 150m };
        var t = Assert.Single(WalletCalculator.Totals(WalletCalculator.Evaluate(holdings, prices)));
        Assert.Equal(300m, t.Cost);
        Assert.Equal(0m, t.Pnl);
    }

    [Theory]
    [InlineData("btc", "BTCUSDT")]
    [InlineData(" eth ", "ETHUSDT")]
    [InlineData("BTCUSDT", "BTCUSDT")]
    [InlineData("sol/usdt", "SOLUSDT")]
    [InlineData("ETHTRY", "ETHTRY")]
    [InlineData("ETHBTC", "ETHBTC")]
    [InlineData("usdt", "USDTUSDT")]
    public void Symbol_is_normalized_to_a_pair(string input, string expected) =>
        Assert.Equal(expected, WalletCalculator.NormalizeSymbol(input));

    [Fact]
    public void Base_and_quote_are_split()
    {
        Assert.Equal("BTC", WalletCalculator.BaseOf("BTCUSDT"));
        Assert.Equal("USDT", WalletCalculator.QuoteOf("BTCUSDT"));
        Assert.Equal("FDUSD", WalletCalculator.QuoteOf("BTCFDUSD"));
        Assert.Null(WalletCalculator.NormalizeSymbol("  "));
    }

    [Theory]
    [InlineData("1234,56", 1234.56)]
    [InlineData("1234.56", 1234.56)]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("1.234.567", 1234567)]
    [InlineData("0,00012231", 0.00012231)]
    [InlineData("42", 42)]
    public void Numbers_parse_in_both_styles(string text, double expected)
    {
        Assert.True(WalletCalculator.TryParseNumber(text, out var v));
        Assert.Equal((decimal)expected, v);
    }

    [Fact]
    public void Bad_numbers_are_rejected()
    {
        Assert.False(WalletCalculator.TryParseNumber("", out _));
        Assert.False(WalletCalculator.TryParseNumber("abc", out _));
    }

    [Fact]
    public void Store_round_trips_and_tolerates_missing_or_bad_file()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wallet-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "wallet.json");
        try
        {
            Assert.Empty(WalletStore.Load(path));
            WalletStore.Save(new[] { H("BTCUSDT", 0.123456789m, 43210.5m) }, path);
            var back = Assert.Single(WalletStore.Load(path));
            Assert.Equal("BTCUSDT", back.Symbol);
            Assert.Equal(0.123456789m, back.Quantity);
            Assert.Equal(43210.5m, back.BuyPrice);

            File.WriteAllText(path, "{bozuk");
            Assert.Empty(WalletStore.Load(path));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
