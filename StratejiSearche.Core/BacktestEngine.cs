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

    /// <summary>
    /// Vadeli işlem funding oranı (8 saatlik). 0.0001 = %0.01. Pozitifse long öder, short alır.
    /// 00:00, 08:00, 16:00 UTC'de açık pozisyonun nominal değeri üzerinden işlenir. 0 = spot gibi, funding yok.
    /// </summary>
    public decimal FundingRatePer8h { get; set; } = 0.0001m;

    /// <summary>Stratejiden gelen iz süren stop (yoksa null).</summary>
    public TrailingStopConfig? Trailing { get; set; }

    public BacktestSettings Clone()
    {
        var c = (BacktestSettings)MemberwiseClone();
        c.Trailing = Trailing?.Clone();
        return c;
    }

    /// <summary>Ayarların, stratejinin iz süren stopunu içeren kopyası.</summary>
    public BacktestSettings ForStrategy(StrategyDefinition def)
    {
        var c = Clone();
        c.Trailing = def.Trailing?.Active == true ? def.Trailing.Clone() : null;
        return c;
    }
}

public record Trade(
    DateTime EntryTime, DateTime ExitTime, int Direction,
    decimal EntryPrice, decimal ExitPrice, decimal Pnl, string ExitReason, decimal Funding = 0);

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
    /// <summary>Hiç zararlı işlem yoksa Profit Factor bu değeri alır (sonsuz yerine).</summary>
    public const decimal ProfitFactorCap = 999m;

    private static readonly long FundingIntervalTicks = TimeSpan.FromHours(8).Ticks;

    /// <summary>Mum süresini veriden çıkarır (ardışık mumlar arasındaki en küçük pozitif fark).</summary>
    public static TimeSpan DetectBarSpan(IReadOnlyList<Candle> c)
    {
        long best = long.MaxValue;
        for (int i = 1; i < Math.Min(c.Count, 50); i++)
        {
            long d = (c[i].OpenTime - c[i - 1].OpenTime).Ticks;
            if (d > 0 && d < best) best = d;
        }
        return best == long.MaxValue ? TimeSpan.FromHours(1) : TimeSpan.FromTicks(best);
    }

    /// <summary>[open, open+span) aralığına düşen funding anı sayısı (00/08/16 UTC).</summary>
    public static int FundingEventsInBar(DateTime openTime, TimeSpan span)
    {
        long start = openTime.Ticks, end = start + span.Ticks;
        long first = (start + FundingIntervalTicks - 1) / FundingIntervalTicks * FundingIntervalTicks;
        if (first >= end) return 0;
        return (int)((end - 1 - first) / FundingIntervalTicks) + 1;
    }

    public BacktestResult Run(IReadOnlyList<Candle> c, int[] targets, BacktestSettings s)
    {
        var sim = new TradeSimulator(s, DetectBarSpan(c));
        var equity = new List<decimal>(c.Count) { sim.Cash };
        var atr = TradeSimulator.TrailingAtr(s, c);
        if (atr != null) sim.SetAtr(atr[0]);

        for (int i = 1; i < c.Count; i++)
        {
            var bar = c[i];
            if (sim.IsBusted)   // hesap bitti
            {
                equity.Add(0);
                continue;
            }

            sim.ExecuteAtOpen(targets[i - 1], bar.Open, bar.OpenTime);   // önceki mum kapanışında verilen karar
            equity.Add(sim.ProcessBar(bar, atr?[i] ?? double.NaN));
        }

        if (sim.Direction != 0)
        {
            sim.ForceClose(c[^1].Close, c[^1].OpenTime, "Test sonu");
            equity[^1] = sim.Cash;
        }

        return BuildResult(sim.Trades, equity, s);
    }

    private static BacktestResult BuildResult(List<Trade> trades, List<decimal> equity, BacktestSettings s)
    {
        var r = new BacktestResult { Trades = trades, EquityCurve = equity };
        r.TotalReturnPct = (equity[^1] / s.InitialCapital - 1) * 100;
        r.Liquidations = trades.Count(t => t.ExitReason == "Likidasyon");

        // Oranlar double ile hesaplanır (decimal bölme her mumda çok yavaş)
        var eqD = new double[equity.Count];
        for (int i = 0; i < eqD.Length; i++) eqD[i] = (double)equity[i];

        double peak = eqD[0], maxDd = 0;
        foreach (var e in eqD)
        {
            if (e > peak) peak = e;
            double dd = peak > 0 ? (peak - e) / peak : 0;
            if (dd > maxDd) maxDd = dd;
        }
        r.MaxDrawdownPct = (decimal)(maxDd * 100);

        if (trades.Count > 0)
        {
            r.WinRatePct = (decimal)trades.Count(t => t.Pnl > 0) / trades.Count * 100;
            decimal wins = trades.Where(t => t.Pnl > 0).Sum(t => t.Pnl);
            decimal losses = Math.Abs(trades.Where(t => t.Pnl < 0).Sum(t => t.Pnl));
            r.ProfitFactor = losses == 0
                ? (wins > 0 ? ProfitFactorCap : 0)
                : Math.Min(ProfitFactorCap, wins / losses);
        }

        int m = eqD.Length - 1;
        double mean = 0, sq = 0;
        if (m > 0)
        {
            var rets = new double[m];
            for (int i = 1; i <= m; i++)
                rets[i - 1] = eqD[i - 1] == 0 ? 0 : eqD[i] / eqD[i - 1] - 1;
            mean = rets.Average();
            foreach (var x in rets) sq += (x - mean) * (x - mean);
            sq /= m;
        }
        double std = Math.Sqrt(sq);
        r.Sharpe = std == 0 ? 0 : mean / std * Math.Sqrt(s.PeriodsPerYear);

        return r;
    }
}