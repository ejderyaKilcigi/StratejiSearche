namespace StratejiSearche.Core;

/// <summary>Mum içindeki varsayılan fiyat yolu: yükselen mumda açılış → düşük → yüksek → kapanış, düşende açılış → yüksek → düşük → kapanış.</summary>
public static class BarPath
{
    public static (double From, double To)[] Segments(Candle c)
    {
        double o = (double)c.Open, h = (double)c.High, l = (double)c.Low, cl = (double)c.Close;
        return cl >= o
            ? new[] { (o, l), (l, h), (h, cl) }
            : new[] { (o, h), (h, l), (l, cl) };
    }

    public static double MaxDrawdownPct(IReadOnlyList<double> equity)
    {
        double peak = double.MinValue, dd = 0;
        foreach (var e in equity)
        {
            if (e > peak) peak = e;
            if (peak > 0) dd = Math.Max(dd, (peak - e) / peak);
        }
        return dd * 100;
    }
}

// ===================================================================== Grid bot

public enum GridSpacing { Arithmetic, Geometric }

public class GridBotSettings
{
    public double Lower { get; set; }
    public double Upper { get; set; }
    public int Grids { get; set; } = 20;
    public GridSpacing Spacing { get; set; } = GridSpacing.Arithmetic;
    /// <summary>Bota ayrılan toplam sermaye (USDT).</summary>
    public double Investment { get; set; } = 1000;
    /// <summary>İşlem başına komisyon (0.001 = %0.1).</summary>
    public double FeeRate { get; set; } = 0.001;
    /// <summary>Bu fiyatın altına inerse tüm coin satılır ve bot durur (0 = yok).</summary>
    public double StopLoss { get; set; }
    /// <summary>Bu fiyatın üstüne çıkarsa tüm coin satılır ve bot durur (0 = yok).</summary>
    public double TakeProfit { get; set; }
}

public record GridFill(DateTime Time, int Side, double Price, double Qty, int Grid, double Profit);

public class GridBotResult
{
    public double[] Levels { get; init; } = Array.Empty<double>();
    public double QtyPerGrid { get; init; }
    public List<GridFill> Fills { get; } = new();
    public List<double> Equity { get; } = new();
    public List<DateTime> Times { get; } = new();
    public double ReturnPct { get; set; }
    /// <summary>Tamamlanan al-sat döngülerinden gelen net kâr (komisyon düşülmüş).</summary>
    public double GridProfit { get; set; }
    public double GridProfitPct { get; set; }
    public double BuyHoldPct { get; set; }
    public double MaxDrawdownPct { get; set; }
    public int RoundTrips { get; set; }
    public double InRangePct { get; set; }
    public double Fees { get; set; }
    /// <summary>Izgara başına bir döngünün net kârı (%, alt seviyeye göre ortalama).</summary>
    public double ProfitPerGridPct { get; set; }
    public string? StopReason { get; set; }
    public DateTime? StopTime { get; set; }
    public double FinalCash { get; set; }
    public double FinalBase { get; set; }
}

/// <summary>
/// Spot grid bot (nötr ızgara) simülasyonu. Aralık eşit (aritmetik) ya da oransal (geometrik) basamaklara bölünür.
/// Başlangıçta fiyatın üstündeki basamaklar için coin alınır (her biri bir üst seviyede satılır), altındakiler için
/// alış emri bekletilir. Her basamak: alt seviyede al, bir üst seviyede sat. Kaldıraç ve funding yoktur.
/// </summary>
public static class GridBot
{
    public static double[] Levels(GridBotSettings s)
    {
        Validate(s);
        var l = new double[s.Grids + 1];
        for (int k = 0; k <= s.Grids; k++)
            l[k] = s.Spacing == GridSpacing.Geometric
                ? s.Lower * Math.Pow(s.Upper / s.Lower, (double)k / s.Grids)
                : s.Lower + (s.Upper - s.Lower) * k / s.Grids;
        return l;
    }

    public static void Validate(GridBotSettings s)
    {
        if (!(s.Lower > 0) || !(s.Upper > s.Lower)) throw new ArgumentException("Üst fiyat alt fiyattan büyük olmalı (ikisi de sıfırdan büyük).");
        if (s.Grids < 2 || s.Grids > 500) throw new ArgumentException("Izgara sayısı 2 ile 500 arasında olmalı.");
        if (!(s.Investment > 0)) throw new ArgumentException("Yatırım tutarı sıfırdan büyük olmalı.");
        if (s.StopLoss > 0 && s.StopLoss >= s.Upper) throw new ArgumentException("Stop fiyatı aralığın üstünde olamaz.");
        if (s.TakeProfit > 0 && s.TakeProfit <= s.Lower) throw new ArgumentException("Kâr al fiyatı aralığın altında olamaz.");
    }

    /// <summary>Bir döngünün (alt seviyede al, üstte sat) komisyon sonrası yaklaşık yüzde kârı.</summary>
    public static double ProfitPerGridPct(GridBotSettings s)
    {
        var l = Levels(s);
        double sum = 0;
        for (int i = 0; i < s.Grids; i++) sum += (l[i + 1] * (1 - s.FeeRate)) / (l[i] * (1 + s.FeeRate)) - 1;
        return sum / s.Grids * 100;
    }

    public static GridBotResult Run(IReadOnlyList<Candle> candles, GridBotSettings s)
    {
        if (candles.Count < 2) throw new ArgumentException("En az 2 mum gerekir.");
        var L = Levels(s);
        double p0 = (double)candles[0].Open;
        var g = new GridEngine(L, s.Investment, s.FeeRate, p0, candles[0].OpenTime, s.StopLoss, s.TakeProfit);
        var r = new GridBotResult { Levels = L, QtyPerGrid = g.Qty, ProfitPerGridPct = ProfitPerGridPct(s) };
        int inRange = 0;
        foreach (var c in candles)
        {
            g.Step(c);
            double close = (double)c.Close;
            if (close >= s.Lower && close <= s.Upper) inRange++;
            r.Times.Add(c.OpenTime);
            r.Equity.Add(g.EquityAt(close));
        }
        r.Fills.AddRange(g.Fills);
        r.GridProfit = g.GridProfit;
        r.RoundTrips = g.RoundTrips;
        r.StopReason = g.StopReason;
        r.StopTime = g.StopTime;
        r.Fees = g.Fees;
        r.FinalCash = g.Cash;
        r.FinalBase = g.Coins;
        r.ReturnPct = (r.Equity[^1] / s.Investment - 1) * 100;
        r.GridProfitPct = r.GridProfit / s.Investment * 100;
        r.BuyHoldPct = ((double)candles[^1].Close / p0 - 1) * 100;
        r.MaxDrawdownPct = BarPath.MaxDrawdownPct(r.Equity);
        r.InRangePct = 100.0 * inRange / candles.Count;
        return r;
    }

    /// <summary>Aralığı verinin en düşük / en yüksek fiyatından önerir (kenarlarda küçük pay bırakır).</summary>
    public static (double Lower, double Upper) SuggestRange(IReadOnlyList<Candle> candles, double marginPct = 2)
    {
        double lo = (double)candles.Min(c => c.Low), hi = (double)candles.Max(c => c.High);
        return (lo * (1 - marginPct / 100), hi * (1 + marginPct / 100));
    }
}

/// <summary>
/// Tek bir grid botun mum mum işletilmesi. Başlangıçta fiyatın üstündeki basamaklar için coin alınır,
/// altındakiler için alış beklenir. Rejim botu da bunu kullanır.
/// </summary>
public sealed class GridEngine
{
    private readonly double[] _l;
    private readonly bool[] _holding;
    private readonly double[] _buyPrice;
    private readonly double _fee, _sl, _tp;
    private readonly List<(double Price, int Kind, int Grid)> _events = new();

    public double Qty { get; }
    public double Cash { get; private set; }
    public double Coins { get; private set; }
    public double Fees { get; private set; }
    public double GridProfit { get; private set; }
    public int RoundTrips { get; private set; }
    public bool Stopped { get; private set; }
    public string? StopReason { get; private set; }
    public DateTime? StopTime { get; private set; }
    public List<GridFill> Fills { get; } = new();

    public GridEngine(double[] levels, double investment, double feeRate, double startPrice, DateTime startTime,
        double stopLoss = 0, double takeProfit = 0)
    {
        _l = levels;
        int n = levels.Length - 1;
        _fee = feeRate; _sl = stopLoss; _tp = takeProfit;
        _holding = new bool[n];
        _buyPrice = new double[n];
        double costSum = 0;
        for (int i = 0; i < n; i++)
        {
            _holding[i] = levels[i] >= startPrice;
            costSum += _holding[i] ? startPrice : levels[i];
        }
        Qty = investment / (1 + feeRate) / costSum;
        Cash = investment;
        int initial = _holding.Count(h => h);
        if (initial > 0)
        {
            double amount = Qty * initial, cost = amount * startPrice;
            Cash -= cost * (1 + feeRate);
            Fees += cost * feeRate;
            Coins += amount;
            for (int i = 0; i < n; i++) if (_holding[i]) _buyPrice[i] = startPrice;
            Fills.Add(new GridFill(startTime, 1, startPrice, amount, -1, 0));
        }
    }

    public double EquityAt(double price) => Cash + Coins * price;

    /// <summary>Elde kalan tüm coinleri verilen fiyattan satar ve botu durdurur.</summary>
    public void Liquidate(DateTime t, double price, string reason)
    {
        if (Coins > 1e-12)
        {
            double value = Coins * price;
            Cash += value * (1 - _fee);
            Fees += value * _fee;
            Fills.Add(new GridFill(t, -1, price, Coins, -1, 0));
        }
        Coins = 0;
        Stopped = true;
        StopReason = reason;
        StopTime = t;
    }

    public void Step(Candle c)
    {
        if (Stopped) return;
        int n = _holding.Length;
        double q = Qty;
        foreach (var (a, b) in BarPath.Segments(c))
        {
            if (Stopped || a == b) continue;
            _events.Clear();
            if (b < a)
            {
                for (int i = 0; i < n; i++)
                    if (!_holding[i] && _l[i] >= b && _l[i] < a) _events.Add((_l[i], 1, i));
                if (_sl > 0 && _sl >= b && _sl < a) _events.Add((_sl, 2, -1));
                _events.Sort((x, y) => y.Price.CompareTo(x.Price));
            }
            else
            {
                for (int i = 0; i < n; i++)
                    if (_holding[i] && _l[i + 1] > a && _l[i + 1] <= b) _events.Add((_l[i + 1], -1, i));
                if (_tp > 0 && _tp > a && _tp <= b) _events.Add((_tp, 3, -1));
                _events.Sort((x, y) => x.Price.CompareTo(y.Price));
            }

            foreach (var (price, kind, i) in _events)
            {
                if (kind == 1)
                {
                    double cost = q * price;
                    Cash -= cost * (1 + _fee);
                    Fees += cost * _fee;
                    Coins += q;
                    _holding[i] = true;
                    _buyPrice[i] = price;
                    Fills.Add(new GridFill(c.OpenTime, 1, price, q, i, 0));
                }
                else if (kind == -1)
                {
                    double value = q * price;
                    Cash += value * (1 - _fee);
                    Fees += value * _fee;
                    Coins -= q;
                    _holding[i] = false;
                    double profit = q * (price * (1 - _fee) - _buyPrice[i] * (1 + _fee));
                    GridProfit += profit;
                    RoundTrips++;
                    Fills.Add(new GridFill(c.OpenTime, -1, price, q, i, profit));
                }
                else
                {
                    Liquidate(c.OpenTime, price, kind == 2 ? "Stop" : "Kâr al");
                    break;
                }
            }
        }
    }
}

// ===================================================================== DCA bot

public enum DcaStart
{
    /// <summary>Bir işlem kapanınca hemen (bekleme süresinden sonra) yenisi açılır.</summary>
    Immediately,
    /// <summary>Seçili stratejinin long giriş sinyali gelince açılır.</summary>
    StrategySignal
}

public class DcaBotSettings
{
    /// <summary>İlk alım tutarı (USDT).</summary>
    public double BaseOrder { get; set; } = 100;
    /// <summary>İlk güvenlik emri tutarı (USDT).</summary>
    public double SafetyOrder { get; set; } = 100;
    public int MaxSafetyOrders { get; set; } = 5;
    /// <summary>İlk güvenlik emri, ilk alım fiyatından yüzde kaç aşağıda.</summary>
    public double DeviationPct { get; set; } = 1.5;
    /// <summary>Sonraki güvenlik emirleri arasındaki mesafe çarpanı.</summary>
    public double StepScale { get; set; } = 1.0;
    /// <summary>Sonraki güvenlik emirlerinin tutar çarpanı.</summary>
    public double VolumeScale { get; set; } = 1.5;
    /// <summary>Ortalama maliyete göre kâr hedefi (%).</summary>
    public double TakeProfitPct { get; set; } = 1.5;
    /// <summary>İlk alım fiyatına göre zarar durdur (%; 0 = yok).</summary>
    public double StopLossPct { get; set; }
    public DcaStart Start { get; set; } = DcaStart.Immediately;
    /// <summary>İşlem kapandıktan sonra yeni işlem için beklenecek mum sayısı.</summary>
    public int CooldownBars { get; set; }
    public double FeeRate { get; set; } = 0.001;
}

public record DcaFill(DateTime Time, int Side, double Price, double Qty, int Deal, int SafetyOrder);

public class DcaDeal
{
    public int No { get; set; }
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public double BasePrice { get; set; }
    public double AvgPrice { get; set; }
    public int SafetyOrders { get; set; }
    public double Invested { get; set; }
    public double Qty { get; set; }
    public double ExitPrice { get; set; }
    public double Profit { get; set; }
    public double ProfitPct => Invested > 0 ? Profit / Invested * 100 : 0;
    /// <summary>"Hedef", "Stop" ya da "Açık".</summary>
    public string Exit { get; set; } = "Açık";
}

public class DcaBotResult
{
    public double RequiredCapital { get; init; }
    public List<DcaDeal> Deals { get; } = new();
    public List<DcaFill> Fills { get; } = new();
    public List<double> Equity { get; } = new();
    public List<DateTime> Times { get; } = new();
    public double ReturnPct { get; set; }
    public double BuyHoldPct { get; set; }
    public double MaxDrawdownPct { get; set; }
    public double Fees { get; set; }
    public int Completed { get; set; }
    public int Stopped { get; set; }
    public double AvgDealHours { get; set; }
    public int MaxSafetyUsed { get; set; }
    /// <summary>Herhangi bir anda işlemde kullanılan en yüksek tutar.</summary>
    public double MaxInvested { get; set; }
    /// <summary>Sermayenin ortalama ne kadarının işlemde olduğu (%).</summary>
    public double CapitalUsePct { get; set; }
}

/// <summary>
/// DCA bot (spot, long) simülasyonu: ilk alımdan sonra fiyat düştükçe büyüyen güvenlik emirleriyle ortalama maliyet düşürülür,
/// fiyat ortalamanın kâr hedefi kadar üstüne çıkınca tüm pozisyon satılır.
/// </summary>
public static class DcaBot
{
    public static void Validate(DcaBotSettings s)
    {
        if (!(s.BaseOrder > 0)) throw new ArgumentException("İlk alım tutarı sıfırdan büyük olmalı.");
        if (s.MaxSafetyOrders < 0 || s.MaxSafetyOrders > 50) throw new ArgumentException("Güvenlik emri sayısı 0 ile 50 arasında olmalı.");
        if (s.MaxSafetyOrders > 0 && (!(s.SafetyOrder > 0) || !(s.DeviationPct > 0))) throw new ArgumentException("Güvenlik emri tutarı ve sapması sıfırdan büyük olmalı.");
        if (!(s.TakeProfitPct > 0)) throw new ArgumentException("Kâr hedefi sıfırdan büyük olmalı.");
        if (s.StepScale <= 0 || s.VolumeScale <= 0) throw new ArgumentException("Çarpanlar sıfırdan büyük olmalı.");
        if (s.MaxSafetyOrders > 0 && TotalDeviationPct(s, s.MaxSafetyOrders) >= 100) throw new ArgumentException("Son güvenlik emri %100'den fazla aşağıda: sapmayı ya da çarpanı küçült.");
    }

    /// <summary>k. güvenlik emrinin (1'den başlar) ilk alım fiyatına göre toplam sapması (%).</summary>
    public static double TotalDeviationPct(DcaBotSettings s, int k)
    {
        double sum = 0, step = s.DeviationPct;
        for (int j = 0; j < k; j++) { sum += step; step *= s.StepScale; }
        return sum;
    }

    public static double SafetyOrderSize(DcaBotSettings s, int k) => s.SafetyOrder * Math.Pow(s.VolumeScale, k - 1);

    public static double RequiredCapital(DcaBotSettings s)
    {
        double sum = s.BaseOrder;
        for (int k = 1; k <= s.MaxSafetyOrders; k++) sum += SafetyOrderSize(s, k);
        return sum;
    }

    /// <param name="targets">Strateji sinyalleri (StrategySignal modunda gerekli): i. mum kapanışında 1 ise sonraki mumda işlem açılır.</param>
    public static DcaBotResult Run(IReadOnlyList<Candle> candles, DcaBotSettings s, int[]? targets = null)
    {
        Validate(s);
        if (s.Start == DcaStart.StrategySignal && (targets == null || targets.Length != candles.Count))
            throw new ArgumentException("Strateji sinyaliyle başlatmak için sinyal listesi gerekir.");

        double capital = RequiredCapital(s), fee = s.FeeRate;
        var r = new DcaBotResult { RequiredCapital = capital };
        double cash = capital, fees = 0;
        DcaDeal? deal = null;
        bool pending = s.Start == DcaStart.Immediately;
        int cooldown = 0;
        double investedBars = 0;
        var soPrices = new double[s.MaxSafetyOrders];
        var events = new List<(double Price, int Kind)>();   // Kind: k>0 güvenlik emri, -1 hedef, -2 stop

        void Buy(DateTime t, double price, double quote, int so)
        {
            double qty = quote / price;
            cash -= quote * (1 + fee);
            fees += quote * fee;
            deal!.Qty += qty;
            deal.Invested += quote;
            deal.AvgPrice = deal.Invested / deal.Qty;
            r.Fills.Add(new DcaFill(t, 1, price, qty, deal.No, so));
        }

        void Close(DateTime t, double price, string exit)
        {
            double value = deal!.Qty * price;
            cash += value * (1 - fee);
            fees += value * fee;
            deal.ExitPrice = price;
            deal.End = t;
            deal.Exit = exit;
            r.Fills.Add(new DcaFill(t, -1, price, deal.Qty, deal.No, 0));
            deal = null;
            cooldown = s.CooldownBars;
        }

        for (int i = 0; i < candles.Count; i++)
        {
            var c = candles[i];
            if (deal == null && pending)
            {
                pending = false;
                double open = (double)c.Open;
                deal = new DcaDeal { No = r.Deals.Count + 1, Start = c.OpenTime, BasePrice = open };
                r.Deals.Add(deal);
                for (int k = 1; k <= s.MaxSafetyOrders; k++) soPrices[k - 1] = open * (1 - TotalDeviationPct(s, k) / 100);
                Buy(c.OpenTime, open, s.BaseOrder, 0);
            }

            if (deal != null)
            {
                foreach (var (a, b) in BarPath.Segments(c))
                {
                    if (deal == null || a == b) continue;
                    events.Clear();
                    if (b < a)
                    {
                        for (int k = deal.SafetyOrders + 1; k <= s.MaxSafetyOrders; k++)
                            if (soPrices[k - 1] >= b && soPrices[k - 1] < a) events.Add((soPrices[k - 1], k));
                        if (s.StopLossPct > 0)
                        {
                            double sl = deal.BasePrice * (1 - s.StopLossPct / 100);
                            if (sl >= b && sl < a) events.Add((sl, -2));
                        }
                        events.Sort((x, y) => y.Price.CompareTo(x.Price));
                        foreach (var (price, kind) in events)
                        {
                            if (kind > 0)
                            {
                                Buy(c.OpenTime, price, SafetyOrderSize(s, kind), kind);
                                deal.SafetyOrders = kind;
                            }
                            else { Close(c.OpenTime, price, "Stop"); break; }
                        }
                    }
                    else
                    {
                        double tp = deal.AvgPrice * (1 + s.TakeProfitPct / 100);
                        if (tp > a && tp <= b) { Close(c.OpenTime, tp, "Hedef"); }
                    }
                }
            }

            double close = (double)c.Close;
            if (deal != null)
            {
                r.MaxInvested = Math.Max(r.MaxInvested, deal.Invested);
                investedBars += deal.Invested;
            }
            r.Times.Add(c.OpenTime);
            r.Equity.Add(cash + (deal?.Qty ?? 0) * close);

            // sonraki mumda yeni işlem açılsın mı?
            if (deal == null && !pending)
            {
                if (cooldown > 0) cooldown--;
                else if (s.Start == DcaStart.Immediately) pending = true;
                else if (targets![i] > 0) pending = true;
            }
        }

        if (deal != null)
        {
            // açık işlem: son kapanış fiyatıyla değerlenir
            deal.ExitPrice = (double)candles[^1].Close;
            deal.Profit = deal.Qty * deal.ExitPrice - deal.Invested;
        }
        foreach (var d in r.Deals.Where(d => d.End != null))
            d.Profit = d.Qty * d.ExitPrice * (1 - fee) - d.Invested * (1 + fee);

        var done = r.Deals.Where(d => d.End != null).ToList();
        r.Completed = done.Count(d => d.Exit == "Hedef");
        r.Stopped = done.Count(d => d.Exit == "Stop");
        r.AvgDealHours = done.Count == 0 ? 0 : done.Average(d => (d.End!.Value - d.Start).TotalHours);
        r.MaxSafetyUsed = r.Deals.Count == 0 ? 0 : r.Deals.Max(d => d.SafetyOrders);
        r.Fees = fees;
        r.ReturnPct = (r.Equity[^1] / capital - 1) * 100;
        r.BuyHoldPct = ((double)candles[^1].Close / (double)candles[0].Open - 1) * 100;
        r.MaxDrawdownPct = BarPath.MaxDrawdownPct(r.Equity);
        r.CapitalUsePct = investedBars / candles.Count / capital * 100;
        return r;
    }
}
