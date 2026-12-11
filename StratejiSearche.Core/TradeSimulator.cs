namespace StratejiSearche.Core;

/// <summary>
/// Mum mum çalışan işlem simülatörü. Hem backtest motoru hem de paper trading aynı sınıfı kullanır,
/// böylece komisyon, kayma, funding, stop-loss, take-profit ve likidasyon kuralları her yerde aynıdır.
///
/// Her mum iki adımda işlenir:
///   1) <see cref="ExecuteAtOpen"/>: önceki mumun kapanışında verilen hedef pozisyon, bu mumun açılışında uygulanır.
///   2) <see cref="ProcessBar"/>: mum kapanınca funding, likidasyon, stop-loss ve take-profit kontrol edilir.
/// Canlıda 1. adım yeni mum başlar başlamaz, 2. adım mum kapanınca çağrılır.
/// </summary>
public class TradeSimulator
{
    private readonly BacktestSettings _s;
    private readonly decimal _leverage;
    private readonly TimeSpan _barSpan;
    private int _blocked;
    private decimal _liqPrice, _cashAtOpen, _funding, _stop, _tp;
    private decimal _extreme;
    private bool _trailing;           // bu pozisyonda iz süren stop var
    private bool _stopIsTrailing;     // şu anki stop seviyesi iz süren stoptan geliyor
    private double _lastAtr = double.NaN;

    public TradeSimulator(BacktestSettings settings, TimeSpan barSpan)
    {
        _s = settings;
        _leverage = Math.Clamp(settings.Leverage, 1m, 10m);
        _barSpan = barSpan;
        Cash = settings.InitialCapital;
    }

    public List<Trade> Trades { get; } = new();

    /// <summary>Gerçekleşmiş bakiye (açık pozisyonun kâr/zararı hariç).</summary>
    public decimal Cash { get; private set; }

    /// <summary>1 = long, -1 = short, 0 = pozisyon yok.</summary>
    public int Direction { get; private set; }
    public decimal EntryPrice { get; private set; }
    public decimal Quantity { get; private set; }
    public DateTime EntryTime { get; private set; }
    public decimal StopPrice => _stop;
    public bool StopIsTrailing => _stopIsTrailing;

    /// <summary>İz süren stop ATR ile çalışıyorsa her mum için ATR dizisi; değilse null.</summary>
    public static double[]? TrailingAtr(BacktestSettings s, IReadOnlyList<Candle> candles) =>
        s.Trailing is { Active: true, Mode: TrailingMode.Atr } t
            ? IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Atr, Math.Max(1, t.AtrPeriod)), candles)
            : null;

    /// <summary>Son kapanmış mumun ATR değeri (pozisyon açılırken ilk stop mesafesi için).</summary>
    public void SetAtr(double atr) => _lastAtr = atr;
    public decimal TakeProfitPrice => _tp;
    public decimal LiquidationPrice => _liqPrice;

    /// <summary>Hesap sıfırlandı ve pozisyon yok: artık işlem açılamaz.</summary>
    public bool IsBusted => Cash <= 0 && Direction == 0;

    /// <summary>Verilen fiyattan açık pozisyon dahil sermaye.</summary>
    public decimal Equity(decimal price) => Direction == 0 ? Cash : Cash + Direction * (price - EntryPrice) * Quantity;

    /// <summary>Önceki mumun kapanışında verilen hedefi bu mumun açılış fiyatıyla uygular.</summary>
    public void ExecuteAtOpen(int target, decimal open, DateTime time)
    {
        if (IsBusted) return;

        if (target == 1 && !_s.AllowLong) target = 0;
        if (target == -1 && !_s.AllowShort) target = 0;

        // Stop/TP/likidasyondan sonra aynı yöne, sinyal değişene kadar yeniden girilmez
        if (target != _blocked) _blocked = 0;

        if (Direction != 0 && target != Direction)
            Close(open, time, "Sinyal");

        if (Direction == 0 && target != 0 && target != _blocked)
            Open(target, open, time);
    }

    /// <summary>Kapanmış mumun yüksek/düşük değerleriyle funding, likidasyon, stop ve hedefi kontrol eder. Kapanış sermayesini döndürür.</summary>
    /// <param name="atr">Bu mumun (kapanışındaki) ATR değeri; iz süren stop ATR modundaysa kullanılır.</param>
    public decimal ProcessBar(Candle bar, double atr = double.NaN)
    {
        if (Direction != 0 && _s.FundingRatePer8h != 0)
        {
            int events = BacktestEngine.FundingEventsInBar(bar.OpenTime, _barSpan);
            if (events > 0)
            {
                decimal f = events * _s.FundingRatePer8h * Quantity * bar.Open * Direction;
                Cash -= f;
                _funding += f;
            }
        }

        if (Direction != 0)
        {
            int dir = Direction;
            bool liqHit = dir == 1 ? bar.Low <= _liqPrice : bar.High >= _liqPrice;
            bool gapLiq = dir == 1 ? bar.Open <= _liqPrice : bar.Open >= _liqPrice;   // mum zaten likidasyonun ötesinde açıldı
            bool stopHit = _stop > 0 && (dir == 1 ? bar.Low <= _stop : bar.High >= _stop);
            bool stopFirst = stopHit && !gapLiq && (dir == 1 ? _stop > _liqPrice : _stop < _liqPrice);

            if (liqHit && !stopFirst)
            {
                _blocked = dir;
                Liquidate(bar.OpenTime);
            }
            else if (stopHit)
            {
                _blocked = dir;
                // Fiyat stop'un ötesinde açıldıysa (gap) dolum açılış fiyatından olur
                decimal stopFill = dir == 1 ? Math.Min(bar.Open, _stop) : Math.Max(bar.Open, _stop);
                Close(stopFill, bar.OpenTime, _stopIsTrailing ? "İz süren stop" : "Stop-Loss");
            }

            if (Direction != 0 && _tp > 0)
            {
                bool hit = dir == 1 ? bar.High >= _tp : bar.Low <= _tp;
                if (hit)
                {
                    decimal tpFill = dir == 1 ? Math.Max(bar.Open, _tp) : Math.Min(bar.Open, _tp);
                    _blocked = dir;
                    Close(tpFill, bar.OpenTime, "Take-Profit");
                }
            }
        }

        if (!double.IsNaN(atr)) _lastAtr = atr;
        if (Direction != 0 && _trailing) UpdateTrailing(bar);
        return Equity(bar.Close);
    }

    private decimal TrailDistance(decimal reference)
    {
        var t = _s.Trailing!;
        if (t.Mode == TrailingMode.Percent) return reference * (decimal)(t.Value / 100.0);
        return double.IsFinite(_lastAtr) && _lastAtr > 0 ? (decimal)(_lastAtr * t.Value) : 0;
    }

    /// <summary>Mum kapanınca en iyi fiyatı güncelleyip stopu yalnızca kâr yönünde ilerletir (sonraki mumdan itibaren geçerli).</summary>
    private void UpdateTrailing(Candle bar)
    {
        if (Direction == 1) _extreme = Math.Max(_extreme, bar.High);
        else _extreme = Math.Min(_extreme, bar.Low);
        decimal dist = TrailDistance(_extreme);
        if (dist <= 0) return;
        decimal trail = Direction == 1 ? _extreme - dist : _extreme + dist;
        if (trail <= 0) return;
        bool better = _stop == 0 || (Direction == 1 ? trail > _stop : trail < _stop);
        if (better)
        {
            _stop = trail;
            _stopIsTrailing = true;
        }
    }

    /// <summary>Açık pozisyonu verilen fiyattan kapatır (test sonu, oturumu durdurma vb.).</summary>
    public void ForceClose(decimal price, DateTime time, string reason)
    {
        if (Direction != 0) Close(price, time, reason);
    }

    private void Open(int d, decimal price, DateTime time)
    {
        decimal fill = d == 1 ? price * (1 + _s.SlippageRate) : price * (1 - _s.SlippageRate);
        _cashAtOpen = Cash;
        _funding = 0;
        Quantity = Cash * _leverage / fill;
        Cash -= Quantity * fill * _s.FeeRate;
        EntryPrice = fill;
        EntryTime = time;
        Direction = d;

        decimal dist = 1m / _leverage - _s.MaintenanceMarginRate;
        _liqPrice = d == 1 ? fill * (1 - dist) : fill * (1 + dist);

        // Stop ve hedef fiyatları pozisyon açılırken bir kez hesaplanır (0 = kapalı)
        _stop = _s.StopLossPct > 0 ? (d == 1 ? fill * (1 - _s.StopLossPct) : fill * (1 + _s.StopLossPct)) : 0;
        _stopIsTrailing = false;
        _trailing = _s.Trailing?.AppliesTo(d) == true;
        _extreme = fill;
        if (_trailing)
        {
            decimal tdist = TrailDistance(fill);
            if (tdist > 0)
            {
                decimal trail = d == 1 ? fill - tdist : fill + tdist;
                if (trail > 0 && (_stop == 0 || (d == 1 ? trail > _stop : trail < _stop))) { _stop = trail; _stopIsTrailing = true; }
            }
        }
        _tp = _s.TakeProfitPct > 0 ? (d == 1 ? fill * (1 + _s.TakeProfitPct) : fill * (1 - _s.TakeProfitPct)) : 0;
    }

    private void Close(decimal price, DateTime time, string reason)
    {
        int dir = Direction;
        decimal fill = dir == 1 ? price * (1 - _s.SlippageRate) : price * (1 + _s.SlippageRate);
        decimal gross = dir * (fill - EntryPrice) * Quantity;
        decimal exitFee = Quantity * fill * _s.FeeRate;
        Cash += gross - exitFee;
        if (Cash < 0) Cash = 0;
        Trades.Add(new Trade(EntryTime, time, dir, EntryPrice, fill, Cash - _cashAtOpen, reason, _funding));
        Direction = 0;
    }

    private void Liquidate(DateTime time)
    {
        // Marjın tamamı kaybedilir
        Cash = 0;
        Trades.Add(new Trade(EntryTime, time, Direction, EntryPrice, _liqPrice, -_cashAtOpen, "Likidasyon", _funding));
        Direction = 0;
    }
}
