namespace StratejiSearche.Core;

// ===================================================================== Kırılım botu (Donchian + ATR iz süren stop)

public class BreakoutSettings
{
    /// <summary>Giriş kanalı: kapanış önceki N mumun en yükseğini geçerse long, en düşüğünün altına inerse short.</summary>
    public int EntryPeriod { get; set; } = 20;
    /// <summary>Çıkış kanalı: long'da kapanış önceki M mumun en düşüğünün altına inerse çık (0 = kullanma).</summary>
    public int ExitPeriod { get; set; } = 10;
    public int AtrPeriod { get; set; } = 14;
    /// <summary>İz süren stop mesafesi: ATR × çarpan.</summary>
    public double AtrMultiplier { get; set; } = 3;
    public bool AllowLong { get; set; } = true;
    public bool AllowShort { get; set; }
    public double FeeRate { get; set; } = 0.001;
    public double Capital { get; set; } = 1000;

    public BreakoutSettings Clone() => (BreakoutSettings)MemberwiseClone();

    public void Validate()
    {
        if (EntryPeriod < 2 || EntryPeriod > 1000) throw new ArgumentException("Giriş kanalı periyodu 2 ile 1000 arasında olmalı.");
        if (ExitPeriod < 0 || ExitPeriod > 1000) throw new ArgumentException("Çıkış kanalı periyodu 0 ile 1000 arasında olmalı.");
        if (AtrPeriod < 1 || AtrPeriod > 500) throw new ArgumentException("ATR periyodu 1 ile 500 arasında olmalı.");
        if (!(AtrMultiplier > 0)) throw new ArgumentException("ATR çarpanı sıfırdan büyük olmalı.");
        if (!AllowLong && !AllowShort) throw new ArgumentException("En az bir yön seçilmeli.");
        if (!(Capital > 0)) throw new ArgumentException("Sermaye sıfırdan büyük olmalı.");
    }
}

/// <summary>Kırılım botu için önceden hesaplanmış göstergeler.</summary>
public sealed class BreakoutData
{
    public double[] Upper = Array.Empty<double>(), Lower = Array.Empty<double>();
    public double[] ExitUpper = Array.Empty<double>(), ExitLower = Array.Empty<double>();
    public double[] Atr = Array.Empty<double>();

    public static BreakoutData Compute(IReadOnlyList<Candle> c, BreakoutSettings s)
    {
        var d = new BreakoutData
        {
            Upper = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Donchian, s.EntryPeriod, output: 0), c),
            Lower = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Donchian, s.EntryPeriod, output: 2), c),
            Atr = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Atr, s.AtrPeriod), c)
        };
        if (s.ExitPeriod > 0)
        {
            d.ExitUpper = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Donchian, s.ExitPeriod, output: 0), c);
            d.ExitLower = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Donchian, s.ExitPeriod, output: 2), c);
        }
        return d;
    }
}

/// <summary>
/// Kırılım botunun mum mum işletilmesi. Sinyaller mum kapanışında verilir, emir sonraki mumun açılışında gerçekleşir.
/// İz süren stop mum içinde (fiyat stopa değerse) çalışır; boşlukla açılırsa açılış fiyatından çıkılır.
/// Short, 1x teminatlı açığa satış olarak hesaplanır (funding yok).
/// </summary>
public sealed class BreakoutEngine
{
    private readonly BreakoutSettings _s;
    private readonly BreakoutData _d;
    private int _pendingDir;       // sonraki açılışta açılacak yön
    private bool _pendingExit;     // sonraki açılışta kapat
    private string _pendingReason = "";
    private double _entryEquity;
    private DateTime _entryTime;

    public double Cash { get; private set; }
    public int Direction { get; private set; }
    public double Qty { get; private set; }
    public double EntryPrice { get; private set; }
    public double Stop { get; private set; }
    public double Fees { get; private set; }
    public List<Trade> Trades { get; } = new();
    /// <summary>Her işlemin stop seviyeleri (grafik için): zaman, stop.</summary>
    public List<(DateTime Time, double Stop)> StopTrail { get; } = new();

    public BreakoutEngine(BreakoutSettings s, BreakoutData d, double cash)
    {
        _s = s; _d = d; Cash = cash;
    }

    public double EquityAt(double price) => Cash + Direction * Qty * price;

    private void Open(int dir, double price, DateTime t, double atr)
    {
        double equity = Cash;
        _entryEquity = equity;
        _entryTime = t;
        double qty = equity / (price * (1 + _s.FeeRate));
        double notional = qty * price;
        Fees += notional * _s.FeeRate;
        Cash += dir == 1 ? -notional * (1 + _s.FeeRate) : notional * (1 - _s.FeeRate);
        Direction = dir;
        Qty = qty;
        EntryPrice = price;
        Stop = dir == 1 ? price - _s.AtrMultiplier * atr : price + _s.AtrMultiplier * atr;
        StopTrail.Add((t, Stop));
    }

    /// <summary>Açık pozisyonu verilen fiyattan kapatır.</summary>
    public void Close(double price, DateTime t, string reason)
    {
        if (Direction == 0) return;
        double notional = Qty * price;
        Fees += notional * _s.FeeRate;
        Cash += Direction == 1 ? notional * (1 - _s.FeeRate) : -notional * (1 + _s.FeeRate);
        Trades.Add(new Trade(_entryTime, t, Direction, (decimal)EntryPrice, (decimal)price, (decimal)(Cash - _entryEquity), reason));
        Direction = 0;
        Qty = 0;
        _pendingExit = false;
    }

    public void CancelPending() { _pendingDir = 0; _pendingExit = false; }

    /// <param name="allowEntries">false ise yeni pozisyon açılmaz (rejim botunda yatay piyasa).</param>
    public void Step(int i, Candle c, bool allowEntries = true)
    {
        double open = (double)c.Open, high = (double)c.High, low = (double)c.Low, close = (double)c.Close;

        // 1) açılışta bekleyen emirler
        if (_pendingExit && Direction != 0) Close(open, c.OpenTime, _pendingReason);
        if (_pendingDir != 0 && Direction == 0 && allowEntries)
        {
            double atr = i > 0 ? _d.Atr[i - 1] : double.NaN;
            if (double.IsFinite(atr) && atr > 0) Open(_pendingDir, open, c.OpenTime, atr);
        }
        _pendingDir = 0;
        _pendingExit = false;

        // 2) mum içinde iz süren stop
        if (Direction == 1 && low <= Stop) Close(Math.Min(open, Stop), c.OpenTime, "İz süren stop");
        else if (Direction == -1 && high >= Stop) Close(Math.Max(open, Stop), c.OpenTime, "İz süren stop");

        // 3) kapanışta stop güncelle ve sinyalleri değerlendir
        double a = _d.Atr[i];
        if (Direction != 0 && double.IsFinite(a))
        {
            Stop = Direction == 1 ? Math.Max(Stop, close - _s.AtrMultiplier * a) : Math.Min(Stop, close + _s.AtrMultiplier * a);
            StopTrail.Add((c.OpenTime, Stop));
        }
        if (Direction == 1)
        {
            if (_s.ExitPeriod > 0 && close < _d.ExitLower[i]) Exit("Çıkış kanalı");
            if (_s.AllowShort && close < _d.Lower[i]) { Exit("Ters kırılım"); _pendingDir = -1; }
        }
        else if (Direction == -1)
        {
            if (_s.ExitPeriod > 0 && close > _d.ExitUpper[i]) Exit("Çıkış kanalı");
            if (_s.AllowLong && close > _d.Upper[i]) { Exit("Ters kırılım"); _pendingDir = 1; }
        }
        else if (allowEntries)
        {
            if (_s.AllowLong && close > _d.Upper[i]) _pendingDir = 1;
            else if (_s.AllowShort && close < _d.Lower[i]) _pendingDir = -1;
        }
    }

    private void Exit(string reason)
    {
        if (_pendingExit) return;
        _pendingExit = true;
        _pendingReason = reason;
    }
}

public class BreakoutResult
{
    public List<Trade> Trades { get; init; } = new();
    public List<double> Equity { get; } = new();
    public List<DateTime> Times { get; } = new();
    public List<(DateTime Time, double Stop)> StopTrail { get; init; } = new();
    public double[] Upper { get; init; } = Array.Empty<double>();
    public double[] Lower { get; init; } = Array.Empty<double>();
    public double ReturnPct { get; set; }
    public double BuyHoldPct { get; set; }
    public double MaxDrawdownPct { get; set; }
    public double WinRatePct { get; set; }
    public double ProfitFactor { get; set; }
    public double AvgWinPct { get; set; }
    public double AvgLossPct { get; set; }
    public double ExposurePct { get; set; }
    public double Fees { get; set; }
}

public static class BreakoutBot
{
    public static BreakoutResult Run(IReadOnlyList<Candle> candles, BreakoutSettings s)
    {
        s.Validate();
        if (candles.Count < s.EntryPeriod + 2) throw new ArgumentException("Giriş kanalı için yeterli mum yok.");
        var d = BreakoutData.Compute(candles, s);
        var e = new BreakoutEngine(s, d, s.Capital);
        var r = new BreakoutResult { Trades = e.Trades, StopTrail = e.StopTrail, Upper = d.Upper, Lower = d.Lower };
        int inPos = 0;
        for (int i = 0; i < candles.Count; i++)
        {
            e.Step(i, candles[i]);
            if (e.Direction != 0) inPos++;
            r.Times.Add(candles[i].OpenTime);
            r.Equity.Add(e.EquityAt((double)candles[i].Close));
        }
        if (e.Direction != 0)
        {
            e.Close((double)candles[^1].Close, candles[^1].OpenTime, "Test sonu");
            r.Equity[^1] = e.Cash;
        }
        Finish(r, candles, s.Capital, e.Fees, inPos);
        return r;
    }

    internal static void Finish(BreakoutResult r, IReadOnlyList<Candle> candles, double capital, double fees, int inPos)
    {
        r.Fees = fees;
        r.ReturnPct = (r.Equity[^1] / capital - 1) * 100;
        r.BuyHoldPct = ((double)candles[^1].Close / (double)candles[0].Open - 1) * 100;
        r.MaxDrawdownPct = BarPath.MaxDrawdownPct(r.Equity);
        r.ExposurePct = 100.0 * inPos / candles.Count;
        FillTradeStats(r.Trades, out double win, out double pf, out double avgW, out double avgL);
        r.WinRatePct = win; r.ProfitFactor = pf; r.AvgWinPct = avgW; r.AvgLossPct = avgL;
    }

    public static void FillTradeStats(List<Trade> trades, out double winRate, out double pf, out double avgWinPct, out double avgLossPct)
    {
        winRate = pf = avgWinPct = avgLossPct = 0;
        if (trades.Count == 0) return;
        var wins = trades.Where(t => t.Pnl > 0).ToList();
        var losses = trades.Where(t => t.Pnl <= 0).ToList();
        winRate = 100.0 * wins.Count / trades.Count;
        double w = wins.Sum(t => (double)t.Pnl), l = Math.Abs(losses.Sum(t => (double)t.Pnl));
        pf = l == 0 ? (w > 0 ? (double)BacktestEngine.ProfitFactorCap : 0) : Math.Min((double)BacktestEngine.ProfitFactorCap, w / l);
        static double Pct(Trade t) => t.EntryPrice == 0 ? 0 : (double)((t.ExitPrice / t.EntryPrice - 1) * t.Direction) * 100;
        avgWinPct = wins.Count == 0 ? 0 : wins.Average(Pct);
        avgLossPct = losses.Count == 0 ? 0 : losses.Average(Pct);
    }
}

// ===================================================================== Rejim botu (ADX'e göre grid ↔ kırılım)

public enum MarketRegime { Unknown = 0, Range = 1, Trend = 2 }

public class RegimeSettings
{
    public int AdxPeriod { get; set; } = 14;
    /// <summary>ADX bu değerin üstüne çıkınca trend rejimine (kırılım botu) geçilir.</summary>
    public double TrendOn { get; set; } = 25;
    /// <summary>ADX bu değerin altına inince yatay rejime (grid) dönülür. TrendOn'dan küçük olmalı (gidip gelmeyi önler).</summary>
    public double TrendOff { get; set; } = 20;
    /// <summary>Grid aralığı, geçişten önceki bu kadar mumun en düşüğü / en yükseği.</summary>
    public int GridLookback { get; set; } = 100;
    public int Grids { get; set; } = 20;
    public GridSpacing Spacing { get; set; } = GridSpacing.Arithmetic;
    /// <summary>Grid aralığının kenarlarına eklenen pay (%).</summary>
    public double GridMarginPct { get; set; } = 1;
    /// <summary>Kapanış grid aralığının bu kadar % dışına çıkarsa grid kapatılır (0 = kapatma).</summary>
    public double GridExitPct { get; set; } = 3;
    public BreakoutSettings Breakout { get; set; } = new();

    public void Validate()
    {
        Breakout.Validate();
        if (AdxPeriod < 2 || AdxPeriod > 200) throw new ArgumentException("ADX periyodu 2 ile 200 arasında olmalı.");
        if (!(TrendOff < TrendOn)) throw new ArgumentException("Yatay eşiği trend eşiğinden küçük olmalı.");
        if (GridLookback < 10) throw new ArgumentException("Grid aralığı için en az 10 mum gerekir.");
        if (Grids < 2 || Grids > 500) throw new ArgumentException("Izgara sayısı 2 ile 500 arasında olmalı.");
    }
}

public record RegimeSwitch(DateTime Time, MarketRegime To, double Adx, double Price);

public class RegimeResult : BreakoutResult
{
    public List<GridFill> GridFills { get; } = new();
    /// <summary>Her grid oturumu: başlangıç, bitiş, alt, üst.</summary>
    public List<(DateTime From, DateTime To, double Lower, double Upper)> GridSessions { get; } = new();
    public List<RegimeSwitch> Switches { get; } = new();
    public MarketRegime[] Regimes { get; init; } = Array.Empty<MarketRegime>();
    public double[] Adx { get; init; } = Array.Empty<double>();
    public double GridProfit { get; set; }
    public int GridRoundTrips { get; set; }
    /// <summary>Grid oturumlarının toplam sonucu (döngü kârı + kapanıştaki fiyat farkı).</summary>
    public double GridPnl { get; set; }
    public double BreakoutPnl { get; set; }
    public double TrendTimePct { get; set; }
    public double RangeTimePct { get; set; }
}

/// <summary>
/// Rejime göre bot: ADX düşükken (yatay piyasa) son mumların aralığında grid bot çalışır, ADX yükselince (trend)
/// grid kapatılıp kırılım botuna geçilir; ADX tekrar düşünce kırılım pozisyonu kapatılıp yeni aralıkta grid kurulur.
/// Sermaye iki bot arasında aktarılır.
/// </summary>
public static class RegimeBot
{
    public static RegimeResult Run(IReadOnlyList<Candle> candles, RegimeSettings s)
    {
        s.Validate();
        var b = s.Breakout;
        if (candles.Count < Math.Max(s.GridLookback, b.EntryPeriod) + 10) throw new ArgumentException("Yeterli mum yok.");
        var d = BreakoutData.Compute(candles, b);
        var adx = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Adx, s.AdxPeriod), candles);
        double fee = b.FeeRate;

        var regimes = new MarketRegime[candles.Count];
        var r = new RegimeResult { Regimes = regimes, Adx = adx, Upper = d.Upper, Lower = d.Lower };
        double cash = b.Capital;
        var mode = MarketRegime.Unknown;
        GridEngine? grid = null;
        BreakoutEngine? brk = null;
        bool pendingGrid = false;
        DateTime gridFrom = default;
        double gridLo = 0, gridHi = 0, gridStartEquity = 0, brkStartEquity = 0;
        int inPos = 0, trendBars = 0, rangeBars = 0;
        double fees = 0;

        void EndGrid(DateTime t, double price, string reason)
        {
            if (grid == null) return;
            grid.Liquidate(t, price, reason);
            cash = grid.Cash;
            fees += grid.Fees;
            r.GridFills.AddRange(grid.Fills);
            r.GridProfit += grid.GridProfit;
            r.GridRoundTrips += grid.RoundTrips;
            r.GridPnl += cash - gridStartEquity;
            r.GridSessions.Add((gridFrom, t, gridLo, gridHi));
            grid = null;
        }

        void EndBreakout(DateTime t, double price, string reason)
        {
            if (brk == null) return;
            brk.Close(price, t, reason);
            cash = brk.Cash;
            fees += brk.Fees;
            r.Trades.AddRange(brk.Trades);
            r.StopTrail.AddRange(brk.StopTrail);
            r.BreakoutPnl += cash - brkStartEquity;
            brk = null;
        }

        void StartBreakout()
        {
            brk = new BreakoutEngine(b, d, cash);
            brkStartEquity = cash;
        }

        for (int i = 0; i < candles.Count; i++)
        {
            var c = candles[i];
            double close = (double)c.Close;

            // grid, rejim değişiminden sonraki mumun açılışında kurulur
            if (pendingGrid && i >= s.GridLookback)
            {
                pendingGrid = false;
                double lo = double.MaxValue, hi = double.MinValue;
                for (int k = i - s.GridLookback; k < i; k++) { lo = Math.Min(lo, (double)candles[k].Low); hi = Math.Max(hi, (double)candles[k].High); }
                gridLo = lo * (1 - s.GridMarginPct / 100);
                gridHi = hi * (1 + s.GridMarginPct / 100);
                var gs = new GridBotSettings { Lower = gridLo, Upper = gridHi, Grids = s.Grids, Spacing = s.Spacing, Investment = cash, FeeRate = fee };
                grid = new GridEngine(GridBot.Levels(gs), cash, fee, (double)c.Open, c.OpenTime);
                gridFrom = c.OpenTime;
                gridStartEquity = cash;
            }

            if (grid != null) grid.Step(c);
            if (brk != null) { brk.Step(i, c); if (brk.Direction != 0) inPos++; }

            // kapanışta rejim kontrolü
            double a = adx[i];
            if (double.IsFinite(a))
            {
                if (mode != MarketRegime.Trend && a >= s.TrendOn)
                {
                    EndGrid(c.OpenTime, close, "Trend başladı");
                    pendingGrid = false;
                    mode = MarketRegime.Trend;
                    r.Switches.Add(new RegimeSwitch(c.OpenTime, mode, a, close));
                    StartBreakout();
                    brk!.Step(i, c);   // bu kapanışta kırılım varsa sonraki açılışta girilir
                }
                else if (mode != MarketRegime.Range && a < s.TrendOff)
                {
                    EndBreakout(c.OpenTime, close, "Trend bitti");
                    mode = MarketRegime.Range;
                    r.Switches.Add(new RegimeSwitch(c.OpenTime, mode, a, close));
                    pendingGrid = true;
                }
                else if (mode == MarketRegime.Unknown && a >= s.TrendOff)
                {
                    // ilk değer iki eşik arasında: kararsız bölge, trend varsayılmaz, grid kurulur
                    mode = MarketRegime.Range;
                    r.Switches.Add(new RegimeSwitch(c.OpenTime, mode, a, close));
                    pendingGrid = true;
                }
            }
            // grid aralıktan çok çıkarsa kapatılır (yeni grid, rejim tekrar yatay olunca kurulur)
            if (grid != null && s.GridExitPct > 0 &&
                (close > gridHi * (1 + s.GridExitPct / 100) || close < gridLo * (1 - s.GridExitPct / 100)))
            {
                EndGrid(c.OpenTime, close, "Aralık dışı");
                if (mode == MarketRegime.Range) pendingGrid = true;   // hâlâ yataysa yeni aralıkta yeniden kurulur
            }

            regimes[i] = mode;
            if (mode == MarketRegime.Trend) trendBars++;
            else if (mode == MarketRegime.Range) rangeBars++;

            double eq = grid != null ? grid.EquityAt(close) : brk != null ? brk.EquityAt(close) : cash;
            r.Times.Add(c.OpenTime);
            r.Equity.Add(eq);
        }

        var last = candles[^1];
        EndGrid(last.OpenTime, (double)last.Close, "Test sonu");
        EndBreakout(last.OpenTime, (double)last.Close, "Test sonu");
        r.Equity[^1] = cash;

        BreakoutBot.Finish(r, candles, b.Capital, fees, inPos);
        r.TrendTimePct = 100.0 * trendBars / candles.Count;
        r.RangeTimePct = 100.0 * rangeBars / candles.Count;
        return r;
    }
}
