namespace StratejiSearche.Core;

public class BacktestSettings
{
    public decimal InitialCapital { get; set; } = 10_000m;
    public decimal FeeRate { get; set; } = 0.0004m;
    public decimal SlippageRate { get; set; } = 0.0002m;
    public bool AllowLong { get; set; } = true;
    public bool AllowShort { get; set; } = true;
    public decimal StopLossPct { get; set; } = 0m;          // fiyat hareketi yüzdesi (0.03 = %3)
    public decimal TakeProfitPct { get; set; } = 0m;
    public decimal Leverage { get; set; } = 1m;             // 1 - 10 arası
    public decimal MaintenanceMarginRate { get; set; } = 0.005m;
    public double PeriodsPerYear { get; set; } = 8760;
}

public record Trade(
    DateTime EntryTime, DateTime ExitTime, int Direction,
    decimal EntryPrice, decimal ExitPrice, decimal Pnl, string ExitReason);

public class BacktestResult
{
    public List<Trade> Trades { get; init; } = new();
    public List<decimal> EquityCurve { get; init; } = new();
    public decimal TotalReturnPct { get; set; }
    public decimal MaxDrawdownPct { get; set; }
    public decimal WinRatePct { get; set; }
    public decimal ProfitFactor { get; set; }
    public double Sharpe { get; set; }
    public int Liquidations { get; set; }
}

public class BacktestEngine
{
    public BacktestResult Run(IReadOnlyList<Candle> c, int[] targets, BacktestSettings s)
    {
        decimal leverage = Math.Clamp(s.Leverage, 1m, 10m);
        var trades = new List<Trade>();
        var equity = new List<decimal>();

        decimal cash = s.InitialCapital;
        int dir = 0, blocked = 0;
        decimal entry = 0, qty = 0, entryFee = 0, liqPrice = 0;
        DateTime entryTime = default;

        void Open(int d, decimal price, DateTime time)
        {
            decimal fill = d == 1 ? price * (1 + s.SlippageRate) : price * (1 - s.SlippageRate);
            qty = cash * leverage / fill;
            entryFee = qty * fill * s.FeeRate;
            cash -= entryFee;
            entry = fill;
            entryTime = time;
            dir = d;

            decimal dist = 1m / leverage - s.MaintenanceMarginRate;
            liqPrice = d == 1 ? fill * (1 - dist) : fill * (1 + dist);
        }

        void Close(decimal price, DateTime time, string reason)
        {
            decimal fill = dir == 1 ? price * (1 - s.SlippageRate) : price * (1 + s.SlippageRate);
            decimal gross = dir * (fill - entry) * qty;
            decimal exitFee = qty * fill * s.FeeRate;
            decimal net = gross - exitFee;
            cash += net;
            if (cash < 0) cash = 0;
            trades.Add(new Trade(entryTime, time, dir, entry, fill, net - entryFee, reason));
            dir = 0;
        }

        void Liquidate(DateTime time)
        {
            // Marjın tamamı kaybedilir
            decimal lost = cash;
            cash = 0;
            trades.Add(new Trade(entryTime, time, dir, entry, liqPrice, -(lost + entryFee), "Likidasyon"));
            dir = 0;
        }

        equity.Add(cash);

        for (int i = 1; i < c.Count; i++)
        {
            var bar = c[i];

            if (cash <= 0 && dir == 0)   // hesap bitti
            {
                equity.Add(0);
                continue;
            }

            int target = targets[i - 1];   // önceki mum kapanışında verilen karar
            if (target == 1 && !s.AllowLong) target = 0;
            if (target == -1 && !s.AllowShort) target = 0;

            if (target != blocked) blocked = 0;

            if (dir != 0 && target != dir)
                Close(bar.Open, bar.OpenTime, "Sinyal");

            if (dir == 0 && target != 0 && target != blocked)
                Open(target, bar.Open, bar.OpenTime);

            if (dir != 0)
            {
                decimal stop = s.StopLossPct > 0
                    ? (dir == 1 ? entry * (1 - s.StopLossPct) : entry * (1 + s.StopLossPct))
                    : 0;

                bool liqHit = dir == 1 ? bar.Low <= liqPrice : bar.High >= liqPrice;
                bool stopHit = stop > 0 && (dir == 1 ? bar.Low <= stop : bar.High >= stop);
                bool stopFirst = stopHit && (dir == 1 ? stop > liqPrice : stop < liqPrice);

                if (liqHit && !stopFirst)
                {
                    blocked = dir;
                    Liquidate(bar.OpenTime);
                }
                else if (stopHit)
                {
                    blocked = dir;
                    Close(stop, bar.OpenTime, "Stop-Loss");
                }

                if (dir != 0 && s.TakeProfitPct > 0)
                {
                    decimal tp = dir == 1 ? entry * (1 + s.TakeProfitPct) : entry * (1 - s.TakeProfitPct);
                    bool hit = dir == 1 ? bar.High >= tp : bar.Low <= tp;
                    if (hit) { blocked = dir; Close(tp, bar.OpenTime, "Take-Profit"); }
                }
            }

            equity.Add(dir == 0 ? cash : cash + dir * (bar.Close - entry) * qty);
        }

        if (dir != 0)
        {
            Close(c[^1].Close, c[^1].OpenTime, "Test sonu");
            equity[^1] = cash;
        }

        return BuildResult(trades, equity, s);
    }

    private static BacktestResult BuildResult(List<Trade> trades, List<decimal> equity, BacktestSettings s)
    {
        var r = new BacktestResult { Trades = trades, EquityCurve = equity };
        r.TotalReturnPct = (equity[^1] / s.InitialCapital - 1) * 100;
        r.Liquidations = trades.Count(t => t.ExitReason == "Likidasyon");

        decimal peak = equity[0], maxDd = 0;
        foreach (var e in equity)
        {
            if (e > peak) peak = e;
            decimal dd = peak > 0 ? (peak - e) / peak : 0;
            if (dd > maxDd) maxDd = dd;
        }
        r.MaxDrawdownPct = maxDd * 100;

        if (trades.Count > 0)
        {
            r.WinRatePct = (decimal)trades.Count(t => t.Pnl > 0) / trades.Count * 100;
            decimal wins = trades.Where(t => t.Pnl > 0).Sum(t => t.Pnl);
            decimal losses = Math.Abs(trades.Where(t => t.Pnl < 0).Sum(t => t.Pnl));
            r.ProfitFactor = losses == 0 ? 0 : wins / losses;
        }

        var rets = new List<double>();
        for (int i = 1; i < equity.Count; i++)
            rets.Add(equity[i - 1] == 0 ? 0 : (double)(equity[i] / equity[i - 1] - 1));
        double mean = rets.Average();
        double std = Math.Sqrt(rets.Sum(x => (x - mean) * (x - mean)) / rets.Count);
        r.Sharpe = std == 0 ? 0 : mean / std * Math.Sqrt(s.PeriodsPerYear);

        return r;
    }
}