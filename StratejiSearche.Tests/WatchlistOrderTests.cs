using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class WatchlistOrderTests
{
    private static MarketWatchSettings ThreeGroups()
    {
        var s = new MarketWatchSettings();
        s.Groups.Clear();
        s.Groups.Add(new() { Name = "A", Symbols = { "BTCUSDT", "ETHUSDT", "SOLUSDT" } });
        s.Groups.Add(new() { Name = "B", Symbols = { "ETHBTC" } });
        s.Groups.Add(new() { Name = "C", Symbols = { "THYAO.IS", "ASELS.IS" } });
        return s;
    }

    private static string Names(MarketWatchSettings s) => string.Join(",", s.Groups.Select(g => g.Name));

    [Fact]
    public void Group_moves_up_and_down_one_step()
    {
        var s = ThreeGroups();
        Assert.True(WatchlistOrder.MoveGroup(s, s.Groups[2], -1));
        Assert.Equal("A,C,B", Names(s));
        Assert.True(WatchlistOrder.MoveGroup(s, s.Groups[0], +1));
        Assert.Equal("C,A,B", Names(s));
        // içerik grupla birlikte taşınır
        Assert.Equal(new[] { "THYAO.IS", "ASELS.IS" }, s.Groups[0].Symbols);
    }

    [Fact]
    public void Group_move_past_edges_does_nothing()
    {
        var s = ThreeGroups();
        Assert.False(WatchlistOrder.MoveGroup(s, s.Groups[0], -1));
        Assert.False(WatchlistOrder.MoveGroup(s, s.Groups[2], +1));
        Assert.False(WatchlistOrder.MoveGroup(s, new MarketWatchSettings.Group { Name = "X" }, +1));
        Assert.Equal("A,B,C", Names(s));
    }

    [Fact]
    public void Symbol_moves_within_its_group()
    {
        var s = ThreeGroups();
        var a = s.Groups[0];
        Assert.True(WatchlistOrder.MoveSymbol(a, "SOLUSDT", -1));
        Assert.Equal(new[] { "BTCUSDT", "SOLUSDT", "ETHUSDT" }, a.Symbols);
        Assert.True(WatchlistOrder.MoveSymbol(a, "BTCUSDT", +1));
        Assert.Equal(new[] { "SOLUSDT", "BTCUSDT", "ETHUSDT" }, a.Symbols);
        Assert.False(WatchlistOrder.MoveSymbol(a, "SOLUSDT", -1));     // en üstte
        Assert.False(WatchlistOrder.MoveSymbol(a, "ETHUSDT", +1));     // en altta
        Assert.False(WatchlistOrder.MoveSymbol(a, "XRPUSDT", +1));     // grupta yok
        Assert.False(WatchlistOrder.MoveSymbol(s.Groups[1], "ETHBTC", +1)); // tek öğe
    }

    [Theory]
    [InlineData(0, 0, "a,b,c,d", -1)]   // kendi önüne: değişmez
    [InlineData(0, 1, "a,b,c,d", -1)]   // kendi arkasına: değişmez
    [InlineData(0, 2, "b,a,c,d", 1)]
    [InlineData(0, 4, "b,c,d,a", 3)]    // en sona
    [InlineData(3, 0, "d,a,b,c", 0)]    // en başa
    [InlineData(3, 2, "a,b,d,c", 2)]
    [InlineData(1, 3, "a,c,b,d", 2)]
    [InlineData(1, 5, "a,b,c,d", -1)]   // geçersiz hedef
    [InlineData(-1, 2, "a,b,c,d", -1)]  // geçersiz kaynak
    public void MoveBefore_drops_item_before_insertion_point(int from, int insertBefore, string expected, int expectedIndex)
    {
        var list = new List<string> { "a", "b", "c", "d" };
        Assert.Equal(expectedIndex, WatchlistOrder.MoveBefore(list, from, insertBefore));
        Assert.Equal(expected, string.Join(",", list));
    }

    [Fact]
    public void Move_rejects_out_of_range_and_noop()
    {
        var list = new List<int> { 1, 2, 3 };
        Assert.False(WatchlistOrder.Move(list, 0, 3));
        Assert.False(WatchlistOrder.Move(list, 3, 0));
        Assert.False(WatchlistOrder.Move(list, 1, 1));
        Assert.True(WatchlistOrder.Move(list, 2, 0));
        Assert.Equal(new[] { 3, 1, 2 }, list);
        Assert.Equal(-1, WatchlistOrder.Shift(new List<int>(), 0, 1));
    }

    [Fact]
    public void New_order_survives_save_and_load()
    {
        var s = ThreeGroups();
        WatchlistOrder.MoveGroup(s, s.Groups[2], -2);
        WatchlistOrder.MoveSymbol(s.Groups[1], "ETHUSDT", -1);
        var back = MarketWatchSettings.FromJson(s.ToJson());
        Assert.Equal("C,A,B", Names(back));
        Assert.Equal(new[] { "THYAO.IS", "ASELS.IS" }, back.Groups[0].Symbols);
        Assert.Equal(new[] { "ETHUSDT", "BTCUSDT", "SOLUSDT" }, back.Groups[1].Symbols);
    }

    [Fact]
    public void Old_save_files_load_with_their_order()
    {
        // eski sürümlerin kaydı: yalnızca Groups listesi, ek sıra alanı yok
        const string json = """
        { "Groups": [ { "Name": "BIST", "Symbols": ["THYAO.IS", "AKBNK.IS"] },
                      { "Name": "KRİPTO", "Symbols": ["SOLUSDT", "BTCUSDT"] } ],
          "Symbol": "BTCUSDT", "Interval": "4h" }
        """;
        var s = MarketWatchSettings.FromJson(json);
        Assert.Equal("BIST,KRİPTO", Names(s));
        Assert.Equal(new[] { "SOLUSDT", "BTCUSDT" }, s.Groups[1].Symbols);
        Assert.Equal("4h", s.Interval);
    }
}
