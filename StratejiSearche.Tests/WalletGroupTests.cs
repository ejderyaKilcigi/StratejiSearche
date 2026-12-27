using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class WalletGroupTests
{
    private static MarketWatchSettings Settings(params MarketWatchSettings.Group[] groups) => new() { Groups = groups.ToList() };

    private static List<WalletHolding> Wallet(params string[] symbols) =>
        symbols.Select(s => new WalletHolding { Symbol = s, Quantity = 1, BuyPrice = 1 }).ToList();

    [Fact]
    public void Creates_group_at_end_with_distinct_symbols()
    {
        var s = Settings(new MarketWatchSettings.Group { Name = "A", Symbols = { "SOLUSDT" } });
        Assert.True(WalletGroup.Sync(s, Wallet("TRXUSDT", "SOLUSDT", "TRXUSDT")));
        Assert.Equal(new[] { "A", "CÜZDAN" }, s.Groups.Select(g => g.Name));
        Assert.Equal(new[] { "TRXUSDT", "SOLUSDT" }, s.Groups[1].Symbols);
        Assert.False(WalletGroup.Sync(s, Wallet("TRXUSDT", "SOLUSDT")));   // zaten eşit
    }

    [Fact]
    public void Adds_and_removes_but_keeps_user_order_and_other_groups()
    {
        var s = Settings(
            new MarketWatchSettings.Group { Name = "CÜZDAN", Symbols = { "ZKUSDT", "SOLUSDT", "TRXUSDT" } },
            new MarketWatchSettings.Group { Name = "A", Symbols = { "SOLUSDT", "BTCUSDT" } });
        Assert.True(WalletGroup.Sync(s, Wallet("BNBUSDT", "TRXUSDT", "ZKUSDT")));
        Assert.Equal(new[] { "CÜZDAN", "A" }, s.Groups.Select(g => g.Name));
        Assert.Equal(new[] { "ZKUSDT", "TRXUSDT", "BNBUSDT" }, s.Groups[0].Symbols);
        Assert.Equal(new[] { "SOLUSDT", "BTCUSDT" }, s.Groups[1].Symbols);
    }

    [Fact]
    public void Symbol_stays_while_another_purchase_of_it_remains()
    {
        var s = Settings();
        var w = Wallet("SOLUSDT", "SOLUSDT");
        WalletGroup.Sync(s, w);
        w.RemoveAt(0);
        Assert.False(WalletGroup.Sync(s, w));
        w.RemoveAt(0);
        Assert.True(WalletGroup.Sync(s, w));
        Assert.Empty(s.Groups[0].Symbols);
    }

    [Fact]
    public void Empty_wallet_does_not_create_group()
    {
        var s = Settings();
        Assert.False(WalletGroup.Sync(s, Wallet()));
        Assert.Empty(s.Groups);
    }
}
