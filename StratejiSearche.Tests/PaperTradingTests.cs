using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class PaperTradingTests
{
    private static readonly TimeSpan H = TimeSpan.FromHours(1);

    private static BacktestSettings Settings() => new()
    {
        Leverage = 3, StopLossPct = 0.02m, TakeProfitPct = 0.04m, FundingRatePer8h = 0.0001m
    };

    /// <summary>
    /// Canlı akışı taklit eder: her adımda kapanan mum ve yeni başlayan mum (sadece açılışı belli) gelir.
    /// </summary>
    private static PaperTradingSession Replay(List<Candle> c, int warmup, StrategyDefinition def, BacktestSettings s)
    {
        var session = new PaperTradingSession(def, "TEST", "1h", H, s, c.Take(warmup));
        for (int k = warmup; k < c.Count; k++)
        {
            var batch = new List<Candle> { c[k] };
            if (k + 1 < c.Count)
            {
                var n = c[k + 1];
                batch.Add(new Candle(n.OpenTime, n.Open, n.Open, n.Open, n.Open, 0));   // devam eden mum: sadece açılış
            }
            DateTime now = c[k].OpenTime + H + TimeSpan.FromSeconds(5);
            session.OnCandles(batch, now);
        }
        return session;
    }

    [Fact]
    public void Live_replay_produces_same_trades_as_backtest()
    {
        var c = TestData.RandomWalk(3000, seed: 11);
        var def = SampleStrategies.EmaCross(10, 30);
        var s = Settings();
        const int warmup = 500;

        var session = Replay(c, warmup, def, s);

        // Backtest karşılığı: kararlar uyarı bölgesinden sonra başlar
        var targets = new RuleBasedStrategy(def).GenerateTargets(c);
        var bt = new BacktestEngine().Run(c.Skip(warmup).ToList(), targets[warmup..], s);
        var btClosed = bt.Trades.Where(t => t.ExitReason != "Test sonu").ToList();

        Assert.True(btClosed.Count > 20);
        Assert.Equal(btClosed, session.Trades);
    }

    [Fact]
    public void Repeated_and_batched_updates_give_same_result()
    {
        var c = TestData.RandomWalk(1500, seed: 3);
        var def = SampleStrategies.BollingerStoch();
        var s = Settings();
        const int warmup = 300;

        var stepwise = Replay(c, warmup, def, s);

        // Aynı veri: bazen bilgisayar uyumuş gibi toplu, bazen aynı mum iki kez gelir
        var batched = new PaperTradingSession(def, "TEST", "1h", H, s, c.Take(warmup));
        int k = warmup;
        var rng = new Random(5);
        while (k < c.Count)
        {
            int size = rng.Next(1, 6);
            var chunk = c.Skip(k).Take(size).ToList();
            int last = k + chunk.Count - 1;
            if (last + 1 < c.Count)
            {
                var n = c[last + 1];
                chunk.Add(new Candle(n.OpenTime, n.Open, n.Open, n.Open, n.Open, 0));
            }
            var now = c[last].OpenTime + H + TimeSpan.FromSeconds(5);
            batched.OnCandles(chunk, now);
            batched.OnCandles(chunk, now);   // tekrar gelen veri yok sayılmalı
            k = last + 1;
        }

        Assert.Equal(stepwise.Trades, batched.Trades);
    }

    [Fact]
    public void No_trade_is_taken_before_first_new_closed_candle()
    {
        var c = TestData.RandomWalk(400, seed: 9);
        var session = new PaperTradingSession(SampleStrategies.EmaCross(5, 20), "TEST", "1h", H, Settings(), c.Take(399));

        // Sadece devam eden mum geldi: henüz karar yok
        var live = c[399];
        session.OnCandles(new[] { new Candle(live.OpenTime, live.Open, live.Open, live.Open, live.Open, 0) },
            live.OpenTime + TimeSpan.FromMinutes(5));

        var st = session.GetStatus();
        Assert.Equal(0, st.Direction);
        Assert.Equal(0, st.TradeCount);
        Assert.Equal(st.InitialCapital, st.Equity);
    }

    [Fact]
    public void In_progress_candle_is_not_treated_as_closed_within_grace()
    {
        var c = TestData.RandomWalk(400, seed: 2);
        var session = new PaperTradingSession(SampleStrategies.EmaCross(5, 20), "TEST", "1h", H, Settings(), c.Take(399));
        var last = c[399];

        // Saat aralığı yeni bitti ama sonraki mum henüz yok: bekleme payı içinde kapanmış sayılmaz
        session.OnCandles(new[] { last }, last.OpenTime + H + TimeSpan.FromSeconds(10));
        Assert.Equal(c[398].OpenTime, session.GetStatus().LastClosedBar);

        // Bekleme payı geçince kapanmış sayılır
        session.OnCandles(new[] { last }, last.OpenTime + H + PaperTradingSession.CloseGrace + TimeSpan.FromSeconds(1));
        Assert.Equal(last.OpenTime, session.GetStatus().LastClosedBar);
    }

    [Fact]
    public void Stop_closes_open_position_at_last_price()
    {
        var c = TestData.RandomWalk(3000, seed: 11);
        var s = Settings();
        s.StopLossPct = 0; s.TakeProfitPct = 0;
        var session = Replay(c, 500, SampleStrategies.EmaCross(10, 30), s);
        Assert.NotEqual(0, session.GetStatus().Direction);   // EMA kesişimi hep pozisyonda

        var events = new List<PaperEvent>();
        session.EventRaised += events.Add;
        session.Stop(DateTime.UtcNow);

        Assert.Equal(0, session.GetStatus().Direction);
        Assert.Equal("Oturum durduruldu", session.Trades[^1].ExitReason);
        Assert.Contains(events, e => e.Kind == PaperEventKind.Close);
    }

    private class FakeSource : ILiveCandleSource
    {
        public int Calls;
        public required List<Candle> Data;
        public Task<List<Candle>> GetSinceAsync(string symbol, string interval, TimeSpan span, DateTime from, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Data.Where(x => x.OpenTime >= from).ToList());
        }
    }

    [Fact]
    public async Task Runner_polls_source_and_reports_status()
    {
        var c = TestData.RandomWalk(600, seed: 4);
        // Mumları "geçmişte" konumlandır ki hepsi kapanmış sayılsın
        var shift = DateTime.UtcNow.AddHours(-700) - c[0].OpenTime;
        c = c.Select(x => x with { OpenTime = x.OpenTime + shift }).ToList();

        var session = new PaperTradingSession(SampleStrategies.EmaCross(5, 20), "TEST", "1h", H, Settings(), c.Take(300));
        var source = new FakeSource { Data = c };
        var runner = new PaperTradingRunner(session, source, H, writeLog: false) { PollInterval = TimeSpan.FromMilliseconds(20) };
        PaperStatus? last = null;
        runner.StatusChanged += st => last = st;

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await runner.RunAsync(cts.Token);

        Assert.True(source.Calls >= 2);
        Assert.NotNull(last);
        Assert.Equal(c[^1].OpenTime, last!.LastClosedBar);
        Assert.True(session.Trades.Count > 0);
    }
}
