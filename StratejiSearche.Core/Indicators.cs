namespace StratejiSearche.Core;

public static class Indicators
{
    public static double[] Ema(IReadOnlyList<Candle> candles, int period)
    {
        var result = new double[candles.Count];
        double k = 2.0 / (period + 1);
        for (int i = 0; i < candles.Count; i++)
        {
            double price = (double)candles[i].Close;
            result[i] = i == 0 ? price : price * k + result[i - 1] * (1 - k);
        }
        return result;
    }

    /// <summary>Wilder RSI. İlk 'period' eleman 0 kalır (ısınma).</summary>
    public static double[] Rsi(IReadOnlyList<Candle> candles, int period)
    {
        var rsi = new double[candles.Count];
        if (candles.Count <= period) return rsi;

        double avgGain = 0, avgLoss = 0;
        for (int i = 1; i <= period; i++)
        {
            double ch = (double)(candles[i].Close - candles[i - 1].Close);
            if (ch > 0) avgGain += ch; else avgLoss -= ch;
        }
        avgGain /= period;
        avgLoss /= period;
        rsi[period] = avgLoss == 0 ? 100 : 100 - 100 / (1 + avgGain / avgLoss);

        for (int i = period + 1; i < candles.Count; i++)
        {
            double ch = (double)(candles[i].Close - candles[i - 1].Close);
            double gain = ch > 0 ? ch : 0;
            double loss = ch < 0 ? -ch : 0;
            avgGain = (avgGain * (period - 1) + gain) / period;
            avgLoss = (avgLoss * (period - 1) + loss) / period;
            rsi[i] = avgLoss == 0 ? 100 : 100 - 100 / (1 + avgGain / avgLoss);
        }
        return rsi;
    }
}