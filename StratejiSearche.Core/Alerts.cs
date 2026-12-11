using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StratejiSearche.Core;

public enum AlertKind
{
    /// <summary>Anlık fiyat bir seviyeyi geçti / üstünde / altında (izleme listesi fiyatıyla, ~10 sn).</summary>
    Price,
    /// <summary>Kapanan mumda fiyat son N mumda en az %X değişti.</summary>
    PercentMove,
    /// <summary>Kapanan mumda strateji editöründeki gibi bir koşul (ör. RSI 70'i yukarı kesti).</summary>
    Indicator
}

public enum AlertFrequency
{
    /// <summary>Bir kez çalar, sonra kapanır.</summary>
    Once,
    /// <summary>Koşul sağlandıkça çalar, ama aynı mum içinde en fazla bir kez.</summary>
    OncePerBar
}

public class PriceAlert
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Symbol { get; set; } = "BTCUSDT";
    public string Interval { get; set; } = "1h";
    public AlertKind Kind { get; set; } = AlertKind.Price;

    // Price
    public Comparator Op { get; set; } = Comparator.CrossesAbove;
    public double Level { get; set; }

    // PercentMove
    public double MovePct { get; set; } = 3;
    public int LookbackBars { get; set; } = 1;

    // Indicator
    public Condition? Condition { get; set; }

    public AlertFrequency Frequency { get; set; } = AlertFrequency.Once;
    public bool Enabled { get; set; } = true;
    public string Note { get; set; } = "";
    /// <summary>Çalınca Telegram'a da gönderilsin (Telegram ayarları açık ve yapılandırılmışsa).</summary>
    public bool SendTelegram { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastTriggeredUtc { get; set; }
    /// <summary>Son çaldığı mumun açılış zamanı (aynı mumda tekrar çalmaması için).</summary>
    public DateTime? LastTriggeredBar { get; set; }
    public int TriggerCount { get; set; }

    public string Describe()
    {
        var inv = CultureInfo.CurrentCulture;
        string body = Kind switch
        {
            AlertKind.Price => $"Fiyat {OpText(Op)} {Level.ToString("0.########", inv)}",
            AlertKind.PercentMove => $"Son {LookbackBars} mumda %{MovePct.ToString("0.##", inv)} hareket",
            _ => Condition?.Describe() ?? "(koşul yok)"
        };
        return $"{Symbol} {Interval}: {body}";
    }

    public static string OpText(Comparator op) => op switch
    {
        Comparator.CrossesAbove => "yukarı keserse",
        Comparator.CrossesBelow => "aşağı keserse",
        Comparator.Above => "üstündeyse",
        Comparator.Below => "altındaysa",
        _ => "≈"
    };
}

public record AlertHit(PriceAlert Alert, DateTime TimeUtc, decimal Price, string Message);

/// <summary>Alarmları %AppData%\StratejiSearche\alerts.json dosyasında saklar.</summary>
public static class AlertStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "alerts.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static List<PriceAlert> Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path)) return new();
            return JsonSerializer.Deserialize<List<PriceAlert>>(File.ReadAllText(path), Options) ?? new();
        }
        catch { return new(); }
    }

    public static void Save(IEnumerable<PriceAlert> alerts, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(alerts.ToList(), Options));
        File.Move(tmp, path, overwrite: true);
    }

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "alerts-log.txt");
}

/// <summary>Alarm koşullarının değerlendirilmesi (saf fonksiyonlar, test edilebilir).</summary>
public static class AlertEvaluator
{
    public static TimeSpan IntervalSpan(string interval)
    {
        if (string.IsNullOrEmpty(interval) || interval.Length < 2) return TimeSpan.FromHours(1);
        if (!int.TryParse(interval[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n <= 0) n = 1;
        return interval[^1] switch
        {
            'm' => TimeSpan.FromMinutes(n),
            'h' => TimeSpan.FromHours(n),
            'd' => TimeSpan.FromDays(n),
            'w' => TimeSpan.FromDays(7 * n),
            _ => TimeSpan.FromHours(1)
        };
    }

    /// <summary>Zamanın içinde bulunduğu mumun açılışı (UTC, Binance mumlarıyla hizalı; haftalık hariç).</summary>
    public static DateTime BarOpen(DateTime utc, TimeSpan span) =>
        new(utc.Ticks - utc.Ticks % span.Ticks, DateTimeKind.Utc);

    /// <summary>Anlık fiyat alarmı: geçiş için bir önceki kontrol fiyatı gerekir.</summary>
    public static bool PriceHit(Comparator op, double level, double? previous, double current) => op switch
    {
        Comparator.CrossesAbove => previous is { } p && p < level && current >= level,
        Comparator.CrossesBelow => previous is { } p && p > level && current <= level,
        Comparator.Above => current > level,
        Comparator.Below => current < level,
        _ => false
    };

    /// <summary>Son kapanan mumda yüzde hareket (işaretli, %). Yeterli mum yoksa null.</summary>
    public static double? PercentMove(IReadOnlyList<Candle> closed, int lookback)
    {
        lookback = Math.Max(1, lookback);
        if (closed.Count <= lookback) return null;
        double now = (double)closed[^1].Close, then = (double)closed[^(lookback + 1)].Close;
        return then == 0 ? null : (now / then - 1) * 100;
    }

    /// <summary>Gösterge koşulu son kapanan mumda sağlanıyor mu?</summary>
    public static bool ConditionAtLast(Condition c, IReadOnlyList<Candle> closed)
    {
        if (closed.Count < 2) return false;
        var r = RuleEvaluator.EvaluateCondition(c, closed, new Dictionary<string, double[]>());
        return r[^1];
    }
}

/// <summary>
/// Alarmları arka planda izler: fiyat alarmları için tüm alarm sembollerinin fiyatını ~10 sn'de bir,
/// mum alarmları için her (sembol, zaman dilimi) çiftinin mumlarını yeni mum kapandıkça alır.
/// Açık grafikten bağımsızdır.
/// </summary>
public class AlertMonitor
{
    private readonly Func<IReadOnlyCollection<string>, CancellationToken, Task<Dictionary<string, decimal>>> _prices;
    private readonly Func<string, string, CancellationToken, Task<List<Candle>>> _candles;
    private readonly Func<List<PriceAlert>> _snapshot;
    private readonly Dictionary<string, double> _lastPrice = new();
    private readonly Dictionary<string, DateTime> _lastClosedBar = new();

    public static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(15);

    /// <summary>Alarm çaldı (alarm nesnesi güncellendi; kaydetmek dinleyenin işi).</summary>
    public event Action<AlertHit>? Triggered;
    public event Action<string>? Error;

    /// <param name="snapshot">Güncel alarm listesi (değerlendirme bu nesneler üzerinde yapılır, durumları güncellenir).</param>
    /// <param name="prices">Semboller için son fiyat.</param>
    /// <param name="candles">Sembol ve zaman dilimi için son mumlar (devam eden mum da olabilir).</param>
    public AlertMonitor(Func<List<PriceAlert>> snapshot,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<Dictionary<string, decimal>>> prices,
        Func<string, string, CancellationToken, Task<List<Candle>>> candles)
    {
        _snapshot = snapshot;
        _prices = prices;
        _candles = candles;
    }

    private void Fire(PriceAlert a, DateTime now, DateTime bar, decimal price, string detail)
    {
        a.LastTriggeredUtc = now;
        a.LastTriggeredBar = bar;
        a.TriggerCount++;
        if (a.Frequency == AlertFrequency.Once) a.Enabled = false;
        string msg = $"{a.Describe()}{(string.IsNullOrWhiteSpace(a.Note) ? "" : " — " + a.Note)} | fiyat {price.ToString("0.########", CultureInfo.CurrentCulture)}{detail}";
        Triggered?.Invoke(new AlertHit(a, now, price, msg));
    }

    private static bool CanFire(PriceAlert a, DateTime bar) =>
        a.Enabled && (a.Frequency == AlertFrequency.Once || a.LastTriggeredBar != bar);

    /// <summary>Fiyat alarmlarını değerlendirir.</summary>
    public async Task TickPricesAsync(DateTime nowUtc, CancellationToken ct)
    {
        var alerts = _snapshot().Where(a => a.Enabled && a.Kind == AlertKind.Price).ToList();
        if (alerts.Count == 0) return;
        var symbols = alerts.Select(a => a.Symbol).Distinct().ToList();
        Dictionary<string, decimal> prices;
        try { prices = await _prices(symbols, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Error?.Invoke("Alarm fiyatları alınamadı: " + ex.Message); return; }

        foreach (var a in alerts)
        {
            if (!prices.TryGetValue(a.Symbol, out var p)) continue;
            double prev = _lastPrice.TryGetValue(a.Symbol, out var pv) ? pv : double.NaN;
            var bar = AlertEvaluator.BarOpen(nowUtc, AlertEvaluator.IntervalSpan(a.Interval));
            if (CanFire(a, bar) && AlertEvaluator.PriceHit(a.Op, a.Level, double.IsNaN(prev) ? null : prev, (double)p))
                Fire(a, nowUtc, bar, p, "");
        }
        foreach (var (s, p) in prices) _lastPrice[s] = (double)p;
    }

    /// <summary>Mum alarmlarını, yalnızca yeni mum kapanmış (sembol, zaman dilimi) çiftleri için değerlendirir.</summary>
    public async Task TickCandlesAsync(DateTime nowUtc, CancellationToken ct)
    {
        var alerts = _snapshot().Where(a => a.Enabled && a.Kind != AlertKind.Price).ToList();
        foreach (var group in alerts.GroupBy(a => (a.Symbol, a.Interval)))
        {
            var span = AlertEvaluator.IntervalSpan(group.Key.Interval);
            // en son kapanmış olması gereken mum
            var expectedClosed = AlertEvaluator.BarOpen(nowUtc - CloseGrace, span) - span;
            string key = group.Key.Symbol + "|" + group.Key.Interval;
            if (_lastClosedBar.TryGetValue(key, out var done) && done >= expectedClosed) continue;

            List<Candle> candles;
            try { candles = await _candles(group.Key.Symbol, group.Key.Interval, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Error?.Invoke($"{group.Key.Symbol} {group.Key.Interval} mumları alınamadı: {ex.Message}");
                continue;
            }
            var closed = candles.Where(c => c.OpenTime + span <= nowUtc - TimeSpan.FromSeconds(1)).OrderBy(c => c.OpenTime).ToList();
            if (closed.Count == 0) continue;
            var lastBar = closed[^1].OpenTime;
            bool firstLook = !_lastClosedBar.ContainsKey(key);
            _lastClosedBar[key] = lastBar;

            foreach (var a in group)
            {
                // ilk bakışta eski bir mumda çalmasın: yalnızca az önce kapanan mum değerlendirilir
                if (firstLook && lastBar < expectedClosed) continue;
                if (!CanFire(a, lastBar)) continue;
                if (a.Kind == AlertKind.PercentMove)
                {
                    var mv = AlertEvaluator.PercentMove(closed, a.LookbackBars);
                    if (mv is { } m && Math.Abs(m) >= a.MovePct)
                        Fire(a, nowUtc, lastBar, closed[^1].Close, $" ({(m >= 0 ? "+" : "")}{m.ToString("0.00", CultureInfo.CurrentCulture)}%)");
                }
                else if (a.Condition != null && AlertEvaluator.ConditionAtLast(a.Condition, closed))
                {
                    Fire(a, nowUtc, lastBar, closed[^1].Close, " (mum kapanışı)");
                }
            }
        }
    }

    /// <summary>Arka plan döngüsü: fiyatlar her 10 sn, mumlar her 20 sn kontrol edilir.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        int tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await TickPricesAsync(DateTime.UtcNow, ct);
                if (tick++ % 2 == 0) await TickCandlesAsync(DateTime.UtcNow, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Error?.Invoke("Alarm kontrolü: " + ex.Message); }
            try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}
