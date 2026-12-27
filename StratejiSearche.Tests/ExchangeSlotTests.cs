using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class ExchangeSlotTests
{
    private const string Acc = "Binance:Futures:real";

    [Fact]
    public void Same_coin_on_same_account_is_refused_until_released()
    {
        var b = new ExchangeSlotBook();
        var first = b.Take(Acc, "BTCUSDT", "real", 50m);
        Assert.Contains("BTCUSDT", Assert.Throws<InvalidOperationException>(() => b.Take(Acc, "btcusdt", "real", 10m)).Message);
        b.Take(Acc, "ETHUSDT", "real", 50m);                       // başka coin serbest
        b.Take("Okx:Futures:real", "BTCUSDT", "real", 50m);        // başka hesap serbest
        b.Release(first, positionLeftOpen: false);
        Assert.False(b.Take(Acc, "BTCUSDT", "real", 10m).ReplacesLeftOpen);
    }

    [Fact]
    public void Total_limit_covers_all_deals_in_the_same_pool()
    {
        var b = new ExchangeSlotBook();
        var a = b.Take(Acc, "BTCUSDT", "real", 60m, 100m);
        Assert.Throws<InvalidOperationException>(() => b.Take(Acc, "ETHUSDT", "real", 60m, 100m));
        b.Take("Okx:Futures:demo", "ETHUSDT", "demo", 60m, 100m);  // demo para gerçek toplama girmez
        var c = b.Take(Acc, "ETHUSDT", "real", 40m, 100m);
        Assert.Equal(40m, b.OthersNotional(a));
        Assert.Equal(60m, b.OthersNotional(c));
    }

    [Fact]
    public void Position_left_open_still_counts_and_is_replaced_by_a_new_deal_on_the_same_coin()
    {
        var b = new ExchangeSlotBook();
        b.Release(b.Take(Acc, "BTCUSDT", "real", 60m, 100m), positionLeftOpen: true);
        Assert.Throws<InvalidOperationException>(() => b.Take(Acc, "ETHUSDT", "real", 60m, 100m));

        var again = b.Take(Acc, "BTCUSDT", "real", 60m, 100m);     // aynı coin iki kez sayılmaz
        Assert.True(again.ReplacesLeftOpen);
        Assert.Empty(b.LeftOpen);

        b.Release(again, positionLeftOpen: true);
        b.ForgetLeftOpen(b.LeftOpen.Single());
        b.Take(Acc, "ETHUSDT", "real", 60m, 100m);
    }

    [Fact]
    public void Order_ids_never_repeat_across_deals()
    {
        var ids = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 500, _ => ids.Add(ClientOrderIds.Next("o")));
        Assert.Equal(500, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(id.Length <= 32));
    }
}
