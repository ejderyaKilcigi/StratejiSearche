using System.Globalization;
using System.Text;

namespace StratejiSearche.Core;

public enum PaperEventKind { Info, Signal, Open, Close, Warning }

public record PaperEvent(DateTime TimeUtc, PaperEventKind Kind, string Message);

/// <summary>Paper trading oturumunun anlık durumu (arayüz için kopya).</summary>
public record PaperStatus(
    DateTime TimeUtc, decimal LastPrice, DateTime LastClosedBar,
    decimal Cash, decimal Equity, int Direction, decimal EntryPrice, decimal Quantity,
    decimal StopPrice, decimal TakeProfitPrice, decimal LiquidationPrice,
    int PendingTarget, int TradeCount, decimal InitialCapital, bool Busted);

/// <summary>
/// Kaydedilmiş bir stratejiyi canlı mumlarla, sanal bakiyeyle çalıştırır. Gerçek emir göndermez.
///
/// Backtest ile birebir aynı kurallar uygulanır (<see cref="TradeSimulator"/>):
/// sinyal mum kapanışında üretilir, sonraki mumun açılış fiyatından işlenir; stop, hedef,
/// likidasyon ve funding mum kapanınca kontrol edilir.
///
/// Oturum başladığında elindeki geçmiş mumlar sadece göstergeleri ısıtmak içindir:
/// ilk işlem kararı, başlangıçtan sonra kapanan ilk mumda verilir.
/// </summary>
public class PaperTradingSession
{
    private readonly StrategyDefinition _def;
    private readonly BacktestSettings _settings;
    private readonly TimeSpan _span;
    private readonly List<Candle> _candles;
    private readonly TradeSimulator _sim;
    private readonly int _maxHistory;
    private readonly object _lock = new();

    private bool _hasTarget;
    private int _target;
    private DateTime? _executedOpen;     // açılışında karar uygulanan son mumun açılış zamanı
    private decimal _lastPrice;
    private Candle? _live;              // devam eden (kapanmamış) mum, grafik için
    private DateTime _lastUpdate;

    public string Symbol { get; }
    public string Interval { get; }
    public string StrategyName => _def.Name;

    /// <summary>Bir mumun kapandığını saymak için, saat farkına karşı bekleme payı.</summary>
    public static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(60);

    public event Action<PaperEvent>? EventRaised;

    public PaperTradingSession(StrategyDefinition def, string symbol, string interval, TimeSpan span,
        BacktestSettings settings, IEnumerable<Candle> history, int maxHistory = 50_000)
    {
        _def = ParameterSweep.Clone(def);
        _settings = settings.ForStrategy(_def);   // stratejinin iz süren stopu dahil
        _span = span;
        Symbol = symbol;
        Interval = interval;
        _maxHistory = maxHistory;
        _candles = history.OrderBy(c => c.OpenTime).ToList();
        _sim = new TradeSimulator(_settings, span);
        if (_candles.Count > 0) _lastPrice = _candles[^1].Close;
        var atr = TradeSimulator.TrailingAtr(_settings, _candles);
        if (atr is { Length: > 0 }) _sim.SetAtr(atr[^1]);
    }

    public IReadOnlyList<Trade> Trades { get { lock (_lock) return _sim.Trades.ToList(); } }

    /// <summary>Bir sonraki sorguda istenmesi gereken ilk mum açılış zamanı.</summary>
    public DateTime NextFetchFrom
    {
        get { lock (_lock) return _candles.Count > 0 ? _candles[^1].OpenTime + _span : DateTime.UtcNow - _span; }
    }

    /// <summary>
    /// Borsadan gelen mumları işler. Liste kapanmış mumları ve en sonda devam eden (kapanmamış) mumu içerebilir.
    /// Aynı mum birden fazla kez gelebilir; daha önce işlenenler atlanır.
    /// </summary>
    public void OnCandles(IReadOnlyList<Candle> incoming, DateTime nowUtc)
    {
        var events = new List<PaperEvent>();
        lock (_lock)
        {
            var fresh = incoming
                .Where(c => _candles.Count == 0 || c.OpenTime > _candles[^1].OpenTime)
                .OrderBy(c => c.OpenTime).ToList();

            for (int k = 0; k < fresh.Count; k++)
            {
                var bar = fresh[k];
                bool hasNext = k + 1 < fresh.Count;
                bool closed = hasNext || bar.OpenTime + _span + CloseGrace <= nowUtc;
                _lastPrice = bar.Close;

                if (!closed)
                {
                    _live = bar;
                    // Devam eden mum: açılışında bekleyen kararı uygula (bir kez)
                    ExecuteOpen(bar, events);
                    break;
                }

                if (_live != null && _live.OpenTime <= bar.OpenTime) _live = null;

                // Kapanmış mum: açılışı kaçırıldıysa (ör. bilgisayar uykudaydı) şimdi uygula, sonra mum içini işle
                ExecuteOpen(bar, events);
                int tradesBefore = _sim.Trades.Count;
                double barAtr = double.NaN;
                if (_settings.Trailing is { Active: true, Mode: TrailingMode.Atr })
                {
                    var withBar = new List<Candle>(_candles) { bar };
                    var atrArr = TradeSimulator.TrailingAtr(_settings, withBar);
                    if (atrArr != null) barAtr = atrArr[^1];
                }
                _sim.ProcessBar(bar, barAtr);
                ReportNewTrades(tradesBefore, events);

                _candles.Add(bar);
                if (_candles.Count > _maxHistory) _candles.RemoveRange(0, _candles.Count - _maxHistory);

                // Yeni karar: kapanan mumla hedef pozisyon
                var targets = new RuleBasedStrategy(_def).GenerateTargets(_candles);
                int t = Filter(targets[^1]);
                if (!_hasTarget || t != _target)
                {
                    events.Add(new PaperEvent(bar.OpenTime + _span, PaperEventKind.Signal,
                        $"Sinyal: {DirText(t)} (mum kapanışı {Price(bar.Close)}). Sonraki mum açılışında uygulanacak."));
                }
                _target = t;
                _hasTarget = true;

                if (_sim.IsBusted && tradesBefore != _sim.Trades.Count)
                    events.Add(new PaperEvent(bar.OpenTime, PaperEventKind.Warning, "Sanal bakiye sıfırlandı. Oturum artık işlem açmayacak."));
            }
            _lastUpdate = nowUtc;
        }
        foreach (var e in events) EventRaised?.Invoke(e);
    }

    /// <summary>Açık pozisyonu son fiyattan kapatır (oturumu durdururken).</summary>
    public void Stop(DateTime nowUtc)
    {
        var events = new List<PaperEvent>();
        lock (_lock)
        {
            int before = _sim.Trades.Count;
            _sim.ForceClose(_lastPrice, nowUtc, "Oturum durduruldu");
            ReportNewTrades(before, events);
        }
        foreach (var e in events) EventRaised?.Invoke(e);
    }

    /// <summary>Açık pozisyonun giriş zamanı (pozisyon yoksa null).</summary>
    public DateTime? OpenEntryTime { get { lock (_lock) return _sim.Direction != 0 ? _sim.EntryTime : null; } }

    /// <summary>Grafik için son 'count' kapanmış mum ve varsa devam eden mum.</summary>
    public (List<Candle> Closed, Candle? Live) GetChartCandles(int count)
    {
        lock (_lock)
        {
            int from = Math.Max(0, _candles.Count - count);
            return (_candles.GetRange(from, _candles.Count - from), _live);
        }
    }

    public PaperStatus GetStatus()
    {
        lock (_lock)
        {
            return new PaperStatus(_lastUpdate, _lastPrice,
                _candles.Count > 0 ? _candles[^1].OpenTime : default,
                _sim.Cash, _sim.Equity(_lastPrice), _sim.Direction, _sim.EntryPrice, _sim.Quantity,
                _sim.Direction != 0 ? _sim.StopPrice : 0, _sim.Direction != 0 ? _sim.TakeProfitPrice : 0,
                _sim.Direction != 0 ? _sim.LiquidationPrice : 0,
                _hasTarget ? _target : 0, _sim.Trades.Count, _settings.InitialCapital, _sim.IsBusted);
        }
    }

    // ------------------------------------------------------------ yardımcılar

    private void ExecuteOpen(Candle bar, List<PaperEvent> events)
    {
        if (!_hasTarget || _executedOpen == bar.OpenTime) return;
        _executedOpen = bar.OpenTime;

        int tradesBefore = _sim.Trades.Count;
        int dirBefore = _sim.Direction;
        _sim.ExecuteAtOpen(_target, bar.Open, bar.OpenTime);
        ReportNewTrades(tradesBefore, events);

        if (_sim.Direction != 0 && (_sim.Direction != dirBefore || _sim.Trades.Count != tradesBefore))
        {
            string extra = "";
            if (_sim.StopPrice > 0) extra += $", stop {Price(_sim.StopPrice)}";
            if (_sim.TakeProfitPrice > 0) extra += $", hedef {Price(_sim.TakeProfitPrice)}";
            events.Add(new PaperEvent(bar.OpenTime, PaperEventKind.Open,
                $"{DirText(_sim.Direction)} açıldı: {Price(_sim.EntryPrice)}, miktar {_sim.Quantity.ToString("0.######", CultureInfo.InvariantCulture)}{extra}"));
        }
    }

    private void ReportNewTrades(int fromIndex, List<PaperEvent> events)
    {
        for (int i = fromIndex; i < _sim.Trades.Count; i++)
        {
            var t = _sim.Trades[i];
            events.Add(new PaperEvent(t.ExitTime, PaperEventKind.Close,
                $"{DirText(t.Direction)} kapandı ({t.ExitReason}): {Price(t.EntryPrice)} → {Price(t.ExitPrice)}, " +
                $"kâr/zarar {t.Pnl:0.00}, bakiye {_sim.Cash:0.00}"));
        }
    }

    private int Filter(int t)
    {
        if (t == 1 && !_settings.AllowLong) return 0;
        if (t == -1 && !_settings.AllowShort) return 0;
        return t;
    }

    public static string DirText(int d) => d == 1 ? "LONG" : d == -1 ? "SHORT" : "NAKİT (pozisyon yok)";

    private static string Price(decimal p) => p.ToString(p >= 100 ? "0.00" : "0.######", CultureInfo.InvariantCulture);
}

/// <summary>Borsadan mum çeken kaynak. Test için sahte kaynak verilebilir.</summary>
public interface ILiveCandleSource
{
    /// <summary>fromOpenUtc'den itibaren mumlar; en sonda devam eden (kapanmamış) mum da olabilir.</summary>
    Task<List<Candle>> GetSinceAsync(string symbol, string interval, TimeSpan span, DateTime fromOpenUtc, CancellationToken ct);
}

/// <summary>Binance'in herkese açık mum verisi (API anahtarı gerekmez, emir gönderilmez).</summary>
public class BinanceLiveCandleSource : ILiveCandleSource
{
    private readonly BinanceDataService _binance = new();

    public Task<List<Candle>> GetSinceAsync(string symbol, string interval, TimeSpan span, DateTime fromOpenUtc, CancellationToken ct) =>
        _binance.GetCandlesAsync(symbol, interval, fromOpenUtc, DateTime.UtcNow + span, ct);
}

/// <summary>Oturumu belirli aralıklarla borsadan beslenen arka plan döngüsü. Olayları CSV günlüğüne de yazar.</summary>
public class PaperTradingRunner
{
    private readonly PaperTradingSession _session;
    private readonly ILiveCandleSource _source;
    private readonly TimeSpan _span;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);
    public string? LogPath { get; }

    public event Action<PaperStatus>? StatusChanged;

    public PaperTradingRunner(PaperTradingSession session, ILiveCandleSource source, TimeSpan span, bool writeLog = true)
    {
        _session = session;
        _source = source;
        _span = span;
        if (writeLog)
        {
            LogPath = Path.Combine(LogFolder,
                $"{DateTime.Now:yyyyMMdd_HHmmss}_{session.Symbol}_{session.Interval}_{Safe(session.StrategyName)}.csv");
            Directory.CreateDirectory(LogFolder);
            File.AppendAllText(LogPath, "zaman_utc;tur;mesaj" + Environment.NewLine, Encoding.UTF8);
            _session.EventRaised += WriteLog;
        }
    }

    public static string LogFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "paper");

    public async Task RunAsync(CancellationToken ct)
    {
        var delay = PollInterval;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var candles = await _source.GetSinceAsync(_session.Symbol, _session.Interval, _span, _session.NextFetchFrom, ct);
                _session.OnCandles(candles, DateTime.UtcNow);
                StatusChanged?.Invoke(_session.GetStatus());
                delay = PollInterval;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                RaiseWarning($"Veri alınamadı, tekrar denenecek: {ex.Message}");
                delay = TimeSpan.FromSeconds(Math.Min(120, Math.Max(15, delay.TotalSeconds * 2)));
            }

            try { await Task.Delay(delay, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void RaiseWarning(string message)
    {
        var e = new PaperEvent(DateTime.UtcNow, PaperEventKind.Warning, message);
        WriteLog(e);
        Warning?.Invoke(e);
    }

    public event Action<PaperEvent>? Warning;

    private void WriteLog(PaperEvent e)
    {
        if (LogPath == null) return;
        try
        {
            File.AppendAllText(LogPath,
                $"{e.TimeUtc:yyyy-MM-dd HH:mm:ss};{e.Kind};{e.Message.Replace(';', ',')}{Environment.NewLine}", Encoding.UTF8);
        }
        catch { /* günlük yazılamazsa oturum durmasın */ }
    }

    private static string Safe(string name)
    {
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return name.Length > 40 ? name[..40] : name;
    }
}
