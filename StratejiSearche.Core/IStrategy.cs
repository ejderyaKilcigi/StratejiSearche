namespace StratejiSearche.Core;

public interface IStrategy
{
    string Name { get; }

    /// <summary>
    /// Her mum için hedef pozisyon: 1 = long, -1 = short, 0 = nakit.
    /// i. eleman sadece 0..i. mumların kapanış bilgisini kullanmalı.
    /// </summary>
    int[] GenerateTargets(IReadOnlyList<Candle> candles);
}

public class EmaCrossStrategy : IStrategy
{
    private readonly int _fast, _slow;

    public EmaCrossStrategy(int fast, int slow)
    {
        _fast = fast;
        _slow = slow;
    }

    public string Name => $"EMA Kesişim ({_fast}/{_slow})";

    public int[] GenerateTargets(IReadOnlyList<Candle> candles)
    {
        var fast = Indicators.Ema(candles, _fast);
        var slow = Indicators.Ema(candles, _slow);
        var targets = new int[candles.Count];

        for (int i = _slow; i < candles.Count; i++)   // ilk _slow mum ısınma
            targets[i] = fast[i] > slow[i] ? 1 : -1;

        return targets;
    }
}
public class RsiStrategy : IStrategy
{
    private readonly int _period;
    private readonly double _oversold;

    public RsiStrategy(int period, double oversold)
    {
        _period = period;
        _oversold = oversold;
    }

    public string Name => $"RSI Ortalamaya Dönüş ({_period}, {_oversold})";

    public int[] GenerateTargets(IReadOnlyList<Candle> candles)
    {
        var rsi = Indicators.Rsi(candles, _period);
        var targets = new int[candles.Count];
        int pos = 0;

        for (int i = _period + 1; i < candles.Count; i++)
        {
            if (pos == 0)
            {
                if (rsi[i] < _oversold) pos = 1;                // aşırı satım: long
                else if (rsi[i] > 100 - _oversold) pos = -1;    // aşırı alım: short
            }
            else if (pos == 1 && rsi[i] > 50) pos = 0;          // 50'ye dönünce çık
            else if (pos == -1 && rsi[i] < 50) pos = 0;

            targets[i] = pos;
        }
        return targets;
    }
}