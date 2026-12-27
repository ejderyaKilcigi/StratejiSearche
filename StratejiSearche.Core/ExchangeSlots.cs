using System.Globalization;

namespace StratejiSearche.Core;

/// <summary>Borsaya emir gönderen bir işlemin hesapta tuttuğu yer: hangi hesap, hangi coin, en fazla ne kadar pozisyon.</summary>
/// <param name="Account">Hesap kimliği (ör. "Binance:Futures:real").</param>
/// <param name="Pool">Toplam sınırın birlikte hesaplandığı grup ("real", "demo", "testnet").</param>
/// <param name="NotionalUsdt">İşlemin açabileceği en büyük pozisyon değeri.</param>
/// <param name="ReplacesLeftOpen">Aynı coin'de önceki işlemden borsada açık kalmış pozisyonun yerini aldı.</param>
public sealed record ExchangeSlot(string Account, string Symbol, string Pool, decimal NotionalUsdt, bool ReplacesLeftOpen);

/// <summary>
/// Aynı anda çalışan işlemlerin borsada birbirine karışmasını önler:
/// aynı hesapta bir coin'i yalnızca bir işlem yönetebilir (borsada coin başına tek pozisyon vardır, iki strateji
/// birbirinin pozisyonunu kapatırdı) ve bütün işlemlerin toplam pozisyon değeri sınırı aşamaz.
/// Durdurulan ama borsada pozisyonu açık kalan işlemler de toplama dahildir.
/// </summary>
public sealed class ExchangeSlotBook
{
    private readonly object _lock = new();
    private readonly List<ExchangeSlot> _running = new();
    private readonly List<ExchangeSlot> _leftOpen = new();

    /// <summary>Yer ayırır. Coin başka işlemdeyse ya da toplam sınır aşılıyorsa açıklayıcı istisna fırlatır.</summary>
    /// <param name="totalLimitUsdt">Aynı gruptaki toplam pozisyon değeri sınırı. 0 = sınır yok.</param>
    public ExchangeSlot Take(string account, string symbol, string pool, decimal notionalUsdt, decimal totalLimitUsdt = 0)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        lock (_lock)
        {
            if (_running.Any(s => Same(s, account, symbol)))
                throw new InvalidOperationException(
                    $"{symbol} için bu hesapta zaten emir gönderen bir işlem var. Borsada coin başına tek pozisyon olduğundan iki strateji " +
                    "birbirinin pozisyonunu kapatır. Önce diğer işlemi durdur ya da bunu yalnızca sanal olarak başlat.");

            int left = _leftOpen.FindIndex(s => Same(s, account, symbol));
            decimal others = _running.Where(s => s.Pool == pool).Sum(s => s.NotionalUsdt)
                             + _leftOpen.Where((s, i) => i != left && s.Pool == pool).Sum(s => s.NotionalUsdt);
            if (totalLimitUsdt > 0 && others + notionalUsdt > totalLimitUsdt)
                throw new InvalidOperationException(
                    $"Toplam pozisyon sınırı aşılıyor: diğer işlemler {N(others)} USDT + bu işlem {N(notionalUsdt)} USDT, " +
                    $"sınır {N(totalLimitUsdt)} USDT. Sınırı 'Canlı hesap...' penceresindeki 'Bütün işlemlerin toplam sınırı' alanından değiştirebilirsin.");

            if (left >= 0) _leftOpen.RemoveAt(left);
            var slot = new ExchangeSlot(account, symbol, pool, notionalUsdt, left >= 0);
            _running.Add(slot);
            return slot;
        }
    }

    /// <summary>İşlem bitti. positionLeftOpen: borsada pozisyon açık kaldı (ya da öğrenilemedi), toplamda sayılmaya devam eder.</summary>
    public void Release(ExchangeSlot slot, bool positionLeftOpen)
    {
        lock (_lock)
        {
            int i = _running.FindIndex(s => ReferenceEquals(s, slot));
            if (i < 0) return;
            _running.RemoveAt(i);
            if (positionLeftOpen) _leftOpen.Add(slot);
        }
    }

    /// <summary>Açık kalan pozisyonun kapandığı anlaşıldı.</summary>
    public void ForgetLeftOpen(ExchangeSlot slot)
    {
        lock (_lock) _leftOpen.RemoveAll(s => ReferenceEquals(s, slot));
    }

    public IReadOnlyList<ExchangeSlot> LeftOpen { get { lock (_lock) return _leftOpen.ToList(); } }

    /// <summary>Aynı gruptaki, verilen işlem dışındaki işlemlerin toplam pozisyon değeri.</summary>
    public decimal OthersNotional(ExchangeSlot slot)
    {
        lock (_lock)
            return _running.Concat(_leftOpen).Where(s => !ReferenceEquals(s, slot) && s.Pool == slot.Pool).Sum(s => s.NotionalUsdt);
    }

    private static bool Same(ExchangeSlot s, string account, string symbol) => s.Account == account && s.Symbol == symbol;
    private static string N(decimal d) => d.ToString("N2", CultureInfo.CurrentCulture);
}

/// <summary>
/// Emir kimlikleri. Sayaç bütün işlemlerde ortaktır: aynı saniyede emir gönderen iki işlem aynı kimliği üretmez
/// (borsa tekrarlanan kimliği reddeder, OKX'te kimlik hesap genelinde tekildir).
/// </summary>
public static class ClientOrderIds
{
    private static int _seq;
    public static string Next(string kind) => $"ss{kind}{DateTime.UtcNow:yyMMddHHmmss}{Interlocked.Increment(ref _seq)}";
}
