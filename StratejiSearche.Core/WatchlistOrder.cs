namespace StratejiSearche.Core;

/// <summary>
/// İzleme listesinde grupların ve grup içindeki sembollerin sırasını değiştiren saf yardımcılar
/// (arayüzden bağımsız, birim testlenebilir). Sıra, listelerin kendi sırasıyla kaydedilir.
/// </summary>
public static class WatchlistOrder
{
    /// <summary>
    /// <paramref name="from"/> konumundaki öğeyi, son konumu <paramref name="to"/> olacak şekilde taşır.
    /// Geçersiz konumda ya da değişiklik yoksa false döner.
    /// </summary>
    public static bool Move<T>(IList<T> list, int from, int to)
    {
        if (from < 0 || from >= list.Count || to < 0 || to >= list.Count || from == to) return false;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        return true;
    }

    /// <summary>
    /// Sürükle-bırak için: öğeyi, özgün listedeki <paramref name="insertBefore"/> konumunun önüne bırakır
    /// (0..Count; Count = en sona). Öğenin yeni konumunu döndürür; değişiklik yoksa -1.
    /// </summary>
    public static int MoveBefore<T>(IList<T> list, int from, int insertBefore)
    {
        if (from < 0 || from >= list.Count || insertBefore < 0 || insertBefore > list.Count) return -1;
        int to = insertBefore > from ? insertBefore - 1 : insertBefore;
        return Move(list, from, to) ? to : -1;
    }

    /// <summary>Öğeyi bir adım yukarı (delta &lt; 0) ya da aşağı (delta &gt; 0) kaydırır; yeni konumu ya da -1 döner.</summary>
    public static int Shift<T>(IList<T> list, int index, int delta)
    {
        int to = index + delta;
        return Move(list, index, to) ? to : -1;
    }

    /// <summary>Grubu listede kaydırır (yukarı/aşağı taşı).</summary>
    public static bool MoveGroup(MarketWatchSettings s, MarketWatchSettings.Group g, int delta)
        => Shift(s.Groups, s.Groups.IndexOf(g), delta) >= 0;

    /// <summary>Sembolü kendi grubunda kaydırır (yukarı/aşağı taşı).</summary>
    public static bool MoveSymbol(MarketWatchSettings.Group g, string symbol, int delta)
        => Shift(g.Symbols, g.Symbols.IndexOf(symbol), delta) >= 0;
}
