namespace StratejiSearche.Core;

/// <summary>
/// İzleme listesindeki CÜZDAN grubu: içeriği her zaman cüzdandaki varlıklarla aynıdır
/// (saf fonksiyonlar, test edilebilir). Diğer gruplara dokunmaz.
/// </summary>
public static class WalletGroup
{
    public const string Name = "CÜZDAN";

    public static bool Is(MarketWatchSettings.Group g) => g.Name == Name;

    /// <summary>
    /// Grubu cüzdana eşitler; değişiklik olduysa true döner. Cüzdandan çıkan sembol silinir, yeni sembol sona eklenir,
    /// kalanların kullanıcının verdiği sırası korunur. Grup yoksa ve cüzdan doluysa listenin sonunda açılır;
    /// cüzdan boşalırsa grup (yerini kaybetmesin diye) boş olarak kalır.
    /// </summary>
    public static bool Sync(MarketWatchSettings s, IEnumerable<WalletHolding> wallet)
    {
        var wanted = wallet.Select(h => h.Symbol).Distinct().ToList();
        var group = s.Groups.FirstOrDefault(Is);
        if (group == null)
        {
            if (wanted.Count == 0) return false;
            s.Groups.Add(new MarketWatchSettings.Group { Name = Name, Symbols = wanted });
            return true;
        }
        var next = group.Symbols.Where(wanted.Contains).Union(wanted).ToList();
        if (next.SequenceEqual(group.Symbols)) return false;
        group.Symbols = next;
        return true;
    }
}
