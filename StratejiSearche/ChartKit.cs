using StratejiSearche.Core;
using StratejiSearche.Core.Pine;

namespace StratejiSearche;

/// <summary>
/// Grafik yardımcıları: gösterge panelleri, çizgi/işaret çizimi ve eksen sığdırma.
/// Backtest grafiği, paper trading grafiği ve piyasa takibi penceresi aynı kodu kullanır.
/// </summary>
public static class ChartKit
{
    public class ChartSeries
    {
        public string Name = "";
        public double[] X = Array.Empty<double>();
        public double[] Y = Array.Empty<double>();
        public ScottPlot.Color LineColor;
        public bool Dots;   // Parabolic SAR gibi noktalı çizim
        public float Width;  // 0 = çizim yerindeki varsayılan kalınlık
    }

    public class ChartPanel
    {
        public string Key = "";
        public string Title = "";
        public List<ChartSeries> Lines = new();
        public List<double> HLines = new();
        public List<ChartFill> Fills = new();
        public List<ValueBand> Bands = new();
        public double? FixedMin, FixedMax;
    }

    /// <summary>İki çizgi (ya da çizgi ile seviye) arasındaki boyalı alan. A, B ve X aynı uzunluktadır; NaN yerlerde alan kesilir.</summary>
    public class ChartFill
    {
        public double[] X = Array.Empty<double>();
        public double[] A = Array.Empty<double>();
        public double[] B = Array.Empty<double>();
        public ScottPlot.Color Up, Down;
    }

    /// <summary>
    /// İki değer arasını panelin tüm genişliğinde boyayan yatay bant. Boş uç panelin kenarına kadar uzanır;
    /// görünüm kaydırılınca bant da uyar ve dikey ölçeği etkilemez.
    /// </summary>
    public class ValueBand : ScottPlot.IPlottable
    {
        public double? Min, Max;
        public ScottPlot.Color Color;
        public bool IsVisible { get; set; } = true;
        public ScottPlot.IAxes Axes { get; set; } = new ScottPlot.Axes();
        public IEnumerable<ScottPlot.LegendItem> LegendItems => Array.Empty<ScottPlot.LegendItem>();
        public ScottPlot.AxisLimits GetAxisLimits() => ScottPlot.AxisLimits.NoLimits;

        public void Render(ScottPlot.RenderPack rp)
        {
            var area = Axes.DataRect;
            float Y(double v) => Math.Clamp(Axes.GetPixelY(v), area.Top, area.Bottom);
            float a = Min is { } lo ? Y(lo) : area.Bottom;
            float b = Max is { } hi ? Y(hi) : area.Top;
            if (Math.Abs(a - b) < 0.01f) return;
            // kenar yumuşatma kapalı: komşu bantların sınırında çizgi oluşmasın
            using var paint = new SkiaSharp.SKPaint { Color = Color.ToSKColor(), IsAntialias = false };
            rp.Canvas.DrawRect(new SkiaSharp.SKRect(area.Left, Math.Min(a, b), area.Right, Math.Max(a, b)), paint);
        }
    }

    /// <summary>Alanı, çizgilerin kesiştiği yerlerde renk değiştiren yarı saydam çokgenlerle çizer.</summary>
    public static void PlotFill(ScottPlot.Plot plot, ChartFill f)
    {
        foreach (var piece in AreaFillGeometry.Build(f.X, f.A, f.B))
        {
            var poly = plot.Add.Polygon(piece.X, piece.Y);
            poly.FillColor = piece.Up ? f.Up : f.Down;
            poly.LineWidth = 0;
            poly.LineColor = ScottPlot.Colors.Transparent;
        }
    }

    public static readonly ScottPlot.Color[] SeriesPalette =
    {
        ScottPlot.Color.FromHex("#1f77b4"), ScottPlot.Color.FromHex("#ff7f0e"),
        ScottPlot.Color.FromHex("#9467bd"), ScottPlot.Color.FromHex("#8c564b"),
        ScottPlot.Color.FromHex("#e377c2"), ScottPlot.Color.FromHex("#17becf"),
        ScottPlot.Color.FromHex("#bcbd22"), ScottPlot.Color.FromHex("#7f7f7f"),
    };
    public static readonly ScottPlot.Color WinColor = ScottPlot.Color.FromHex("#15803d");
    public static readonly ScottPlot.Color LossColor = ScottPlot.Color.FromHex("#dc2626");
    public static readonly ScottPlot.Color LiqColor = ScottPlot.Color.FromHex("#7f1d1d");
    public static readonly ScottPlot.Color LongColor = ScottPlot.Color.FromHex("#1d4ed8");
    public static readonly ScottPlot.Color ShortColor = ScottPlot.Color.FromHex("#7e22ce");
    public static readonly ScottPlot.Color GuideColor = ScottPlot.Color.FromHex("#888888");

    public static readonly string[] PanelOrder =
        { "price", "vol", "obv", "rsi", "mfi", "stoch", "sott", "willr", "cci", "macd", "adx", "roc", "atr",
          "stochrsi", "uo", "aroon", "wt", "tsi", "trix", "ao", "sqz", "sqzon", "cmf", "vortex", "stdir", "kdir" };

    /// <summary>
    /// İşlem çizgileri (giriş→çıkış, kârlı yeşil / zararlı kırmızı) ve giriş/çıkış işaretleri.
    /// Backtest ve paper trading grafikleri aynı işaretleri kullanır. Lejant eklendiyse true döner.
    /// </summary>
    public static bool DrawTradeMarks(ScottPlot.Plot pp, IReadOnlyList<Trade> trades, bool links, bool marks)
    {
        if (links)
        {
            foreach (var t in trades)
            {
                var ln = pp.Add.Scatter(
                    new[] { t.EntryTime.ToOADate(), t.ExitTime.ToOADate() },
                    new[] { (double)t.EntryPrice, (double)t.ExitPrice });
                ln.MarkerSize = 0;
                ln.LineWidth = 3;
                ln.Color = t.Pnl >= 0 ? WinColor : LossColor;
            }
        }

        if (!marks) return false;

        AddMarkerSet(pp, trades.Where(t => IsLong(t)).Select(t => (t.EntryTime, t.EntryPrice)),
            ScottPlot.MarkerShape.FilledTriangleUp, LongColor, 16, "Long giriş");
        AddMarkerSet(pp, trades.Where(t => !IsLong(t)).Select(t => (t.EntryTime, t.EntryPrice)),
            ScottPlot.MarkerShape.FilledTriangleDown, ShortColor, 16, "Short giriş");

        foreach (var g in trades.GroupBy(t => (Kind: ExitKind(t.ExitReason), Win: t.Pnl >= 0)))
        {
            var (shape, size) = g.Key.Kind switch
            {
                2 => (ScottPlot.MarkerShape.FilledCircle, 15f),
                1 => (ScottPlot.MarkerShape.FilledSquare, 11f),
                _ => (ScottPlot.MarkerShape.FilledDiamond, 11f)
            };
            string? text = g.Key.Kind switch
            {
                2 => "Likidasyon",
                1 => g.Key.Win ? null : "Stop-loss çıkışı",
                _ => g.Key.Win ? "Çıkış (kâr)" : "Çıkış (zarar)"
            };
            var color = g.Key.Kind == 2 ? LiqColor : (g.Key.Win ? WinColor : LossColor);
            AddMarkerSet(pp, g.Select(t => (t.ExitTime, t.ExitPrice)), shape, color, size, text);
        }
        return true;
    }

    public static string? PanelKey(IndicatorKind k, int output = 0) => k switch
    {
        IndicatorKind.Price or IndicatorKind.Sma or IndicatorKind.Ema or IndicatorKind.Bollinger
            or IndicatorKind.Wma or IndicatorKind.Vwap or IndicatorKind.ParabolicSar
            or IndicatorKind.Ichimoku or IndicatorKind.Donchian
            or IndicatorKind.Tott or IndicatorKind.AlphaTrend or IndicatorKind.TillsonT3 or IndicatorKind.MavilimW
            or IndicatorKind.Hma or IndicatorKind.Dema or IndicatorKind.Tema or IndicatorKind.Vwma or IndicatorKind.Kama
            or IndicatorKind.Alma or IndicatorKind.Keltner or IndicatorKind.Alligator or IndicatorKind.PivotPoints => "price",
        IndicatorKind.Supertrend => output == 1 ? "stdir" : "price",
        IndicatorKind.Ott or IndicatorKind.Most or IndicatorKind.PMax => output == 2 ? "kdir" : "price",
        IndicatorKind.TrendMagic or IndicatorKind.Chandelier => output == 1 ? "kdir" : "price",
        IndicatorKind.Sott => "sott",
        IndicatorKind.Volume => "vol",
        IndicatorKind.Rsi => "rsi",
        IndicatorKind.Stochastic => "stoch",
        IndicatorKind.Macd => "macd",
        IndicatorKind.Atr => "atr",
        IndicatorKind.Adx => "adx",
        IndicatorKind.Cci => "cci",
        IndicatorKind.WilliamsR => "willr",
        IndicatorKind.Mfi => "mfi",
        IndicatorKind.Obv => "obv",
        IndicatorKind.Roc => "roc",
        IndicatorKind.StochRsi => "stochrsi",
        IndicatorKind.UltimateOsc => "uo",
        IndicatorKind.Aroon => "aroon",
        IndicatorKind.WaveTrend => "wt",
        IndicatorKind.Tsi => "tsi",
        IndicatorKind.Trix => "trix",
        IndicatorKind.Awesome => "ao",
        IndicatorKind.SqueezeMomentum => output == 1 ? "sqzon" : "sqz",
        IndicatorKind.Cmf => "cmf",
        IndicatorKind.Vortex => "vortex",
        _ => null
    };

    /// <summary>
    /// Operandın çizileceği panel. Pine göstergeleri: overlay=true ise fiyat paneli, değilse kendi paneli ("pine:ad");
    /// sinyal çıktıları (plotshape) her zaman fiyat panelinde mumun altına/üstüne işaret olarak çizilir.
    /// </summary>
    public static string? PanelKey(Operand o)
    {
        if (o.Kind != IndicatorKind.Pine) return PanelKey(o.Kind, o.Output);
        var s = PineLibrary.Script(o.Script);
        if (s == null) return "pine:" + o.Script;
        if (s.Overlay) return "price";
        if (o.Output >= 0 && o.Output < s.Plots.Count && s.Plots[o.Output].Kind == PinePlotKind.Signal) return "price";
        return "pine:" + o.Script;
    }

    /// <summary>Panelleri sabit sırayla dizer; Pine göstergelerinin panelleri en sona eklenir.</summary>
    public static List<ChartPanel> OrderPanels(Dictionary<string, ChartPanel> panels) =>
        PanelOrder.Where(panels.ContainsKey).Select(k => panels[k])
            .Concat(panels.Where(kv => Array.IndexOf(PanelOrder, kv.Key) < 0).Select(kv => kv.Value))
            .ToList();

    /// <summary>
    /// Grafikte çizilecek değerler: Pine sinyal çıktısı (1/0) mumun altında/üstünde nokta olur, gizli çıktılar çizilmez (null).
    /// Diğer göstergelerde değerler aynen döner.
    /// </summary>
    public static double[]? ChartValues(Operand o, double[] y, IReadOnlyList<Candle> candles)
    {
        if (o.Kind != IndicatorKind.Pine) return y;
        var s = PineLibrary.Script(o.Script);
        if (s == null || o.Output < 0 || o.Output >= s.Plots.Count) return y;
        var p = s.Plots[o.Output];
        if (p.Hidden) return null;
        if (p.Kind != PinePlotKind.Signal) return y;
        var r = new double[y.Length];
        for (int i = 0; i < y.Length && i < candles.Count; i++)
        {
            if (double.IsNaN(y[i]) || y[i] == 0) { r[i] = double.NaN; continue; }
            bool below = p.Below || y[i] < 0;
            double h = (double)candles[i].High, l = (double)candles[i].Low, pad = (h - l) * 0.15;
            r[i] = below ? l - pad : h + pad;
        }
        return r;
    }

    /// <summary>Pine çıktısı nokta olarak mı çizilir (sinyal ya da plot.style_circles/cross).</summary>
    public static bool IsDots(Operand o)
    {
        if (o.Kind == IndicatorKind.ParabolicSar) return true;
        if (o.Kind != IndicatorKind.Pine) return false;
        var s = PineLibrary.Script(o.Script);
        if (s == null || o.Output < 0 || o.Output >= s.Plots.Count) return false;
        return s.Plots[o.Output].Kind == PinePlotKind.Signal || s.Plots[o.Output].Dots;
    }

    public static string PanelTitle(string key) => key.StartsWith("pine:") ? key[5..] : key switch
    {
        "vol" => "Hacim",
        "rsi" => "RSI",
        "stoch" => "Stochastic",
        "macd" => "MACD",
        "atr" => "ATR",
        "adx" => "ADX / DMI",
        "cci" => "CCI",
        "willr" => "Williams %R",
        "mfi" => "MFI",
        "obv" => "OBV",
        "roc" => "ROC %",
        "stdir" => "Supertrend yönü",
        "kdir" => "Trend yönü",
        "sott" => "Stochastic OTT",
        "stochrsi" => "Stoch RSI",
        "uo" => "Ultimate",
        "aroon" => "Aroon",
        "wt" => "WaveTrend",
        "tsi" => "TSI",
        "trix" => "TRIX",
        "ao" => "Awesome",
        "sqz" => "Squeeze",
        "sqzon" => "Sıkışma",
        "cmf" => "CMF",
        "vortex" => "Vortex",
        _ => "Fiyat"
    };

    public static IEnumerable<(Operand Op, Operand Other)> OperandPairs(StrategyDefinition def)
    {
        // dallar (EĞER / DEĞİLSE EĞER) ve iç içe gruplar dahil tüm koşullar
        foreach (var c in def.AllConditions())
        {
            yield return (c.Left, c.Right);
            yield return (c.Right, c.Left);
        }
    }

    public static ChartPanel CreatePanel(string key)
    {
        var panel = new ChartPanel { Key = key, Title = PanelTitle(key) };
        if (key is "rsi" or "stoch" or "mfi" or "stochrsi" or "uo" or "aroon") { panel.FixedMin = 0; panel.FixedMax = 100; }
        if (key is "willr") { panel.FixedMin = -100; panel.FixedMax = 0; }
        if (key is "stdir" or "kdir") { panel.FixedMin = -1.2; panel.FixedMax = 1.2; }
        if (key is "sqzon") { panel.FixedMin = -0.2; panel.FixedMax = 1.2; }
        return panel;
    }

    /// <summary>
    /// Bir göstergenin grafikte çizilecek çıktıları. Çok çıktılı göstergelerde (Bollinger, MACD, Ichimoku...)
    /// tüm çizgiler birlikte çizilir. Supertrend çizgisi her zaman, yön paneli sadece yön çıktısı seçildiyse.
    /// </summary>
    public static List<Operand> ExpandForChart(Operand op)
    {
        Operand O(int k) => Operand.Of(op.Kind, op.P1, op.P2, op.P3, k, op.P4);
        if (op.Kind == IndicatorKind.Pine)
        {
            // Pine: script'in tüm çıktıları (sıra = plot sırası; script'teki fill(...) bu sırayı kullanır)
            int count = PineLibrary.Script(op.Script)?.Plots.Count ?? 1;
            return Enumerable.Range(0, Math.Max(1, count)).Select(k => op.WithOutput(k)).ToList();
        }
        return op.Kind switch
        {
            IndicatorKind.Bollinger or IndicatorKind.Donchian or IndicatorKind.Adx
                or IndicatorKind.Keltner or IndicatorKind.Alligator => new() { O(0), O(1), O(2) },
            IndicatorKind.Macd or IndicatorKind.Stochastic or IndicatorKind.StochRsi or IndicatorKind.Aroon or IndicatorKind.Trix
                or IndicatorKind.Tsi or IndicatorKind.WaveTrend or IndicatorKind.Vortex => new() { O(0), O(1) },
            IndicatorKind.PivotPoints => new() { O(0), O(1), O(2), O(3), O(4) },
            IndicatorKind.Ichimoku => new() { O(0), O(1), O(2), O(3) },
            IndicatorKind.Supertrend => op.Output == 1 ? new() { O(0), O(1) } : new() { O(0) },
            // OTT/MOST/PMax: çizgi + ortalama; yön paneli sadece yön çıktısı seçildiyse
            IndicatorKind.Ott or IndicatorKind.Most or IndicatorKind.PMax => op.Output == 2 ? new() { O(0), O(1), O(2) } : new() { O(0), O(1) },
            IndicatorKind.Tott => new() { O(0), O(1), O(2) },
            IndicatorKind.Sott or IndicatorKind.AlphaTrend => new() { O(0), O(1) },
            IndicatorKind.TrendMagic or IndicatorKind.Chandelier or IndicatorKind.SqueezeMomentum => op.Output == 1 ? new() { O(0), O(1) } : new() { O(0) },
            _ => new() { op }
        };
    }

    /// <summary>Gösterge listesi için kısa ad: çok çıktılılarda çıktı adı yazılmaz (ör. "Ichimoku(9,26,52)").</summary>
    public static string DisplayName(Operand op)
    {
        if (ExpandForChart(op).Count <= 1) return op.Describe();
        var info = IndicatorCatalog.For(op);
        string args = op.ArgsText();
        return args.Length == 0 ? info.Name : $"{info.Name}({args})";
    }

    public static ScottPlot.Color DefaultColor(int index) => SeriesPalette[index % SeriesPalette.Length];

    /// <summary>
    /// Operandlardan grafik panelleri üretir: fiyat üstü göstergeler "price" panelinde, osilatörler kendi panellerinde.
    /// Bir operandın karşısındaki sabit değer (ör. RSI 30) ilgili panele yatay çizgi olarak eklenir.
    /// </summary>
    public static List<ChartPanel> BuildPanelsFor(IEnumerable<(Operand Op, Operand Other)> pairs,
        IReadOnlyList<Candle> candles, double[] xAxis)
    {
        var panels = new Dictionary<string, ChartPanel>();
        var seen = new HashSet<string>();
        int colorIdx = 0;

        ChartPanel Get(string key)
        {
            if (!panels.TryGetValue(key, out var panel)) panels[key] = panel = CreatePanel(key);
            return panel;
        }

        void AddSeries(Operand o)
        {
            string? key = PanelKey(o);
            if (key == null || o.Kind == IndicatorKind.Price) return;
            if (!seen.Add(o.Key())) return;

            var y = ChartValues(o, IndicatorLibrary.Compute(o, candles), candles);
            if (y == null) return;
            var (sx, sy) = CleanSeries(xAxis, y);
            if (sx.Length == 0) return;

            var target = Get(key);
            target.Lines.Add(new ChartSeries
            {
                Name = o.Describe(),
                X = sx,
                Y = sy,
                LineColor = SeriesPalette[colorIdx++ % SeriesPalette.Length],
                Dots = IsDots(o)
            });
            if (o.Kind == IndicatorKind.Pine)
                foreach (var lv in MarketWatchSettings.GuideLevels(o))
                    if (key != "price" && !target.HLines.Contains(lv)) target.HLines.Add(lv);
        }

        foreach (var (op, other) in pairs)
        {
            if (op.Kind == IndicatorKind.Constant)
            {
                string? key = other.Kind == IndicatorKind.Constant ? null : PanelKey(other);
                if (key != null)
                {
                    var target = Get(key);
                    if (!target.HLines.Contains(op.P1)) target.HLines.Add(op.P1);
                }
                continue;
            }

            foreach (var o in ExpandForChart(op)) AddSeries(o);
            if (op.Kind == IndicatorKind.Macd)
            {
                var macdPanel = Get("macd");
                if (!macdPanel.HLines.Contains(0)) macdPanel.HLines.Add(0);
            }
        }

        return OrderPanels(panels);
    }

    public static (double[] X, double[] Y) CleanSeries(double[] xs, double[] ys)
    {
        var x = new List<double>();
        var y = new List<double>();
        for (int i = 0; i < ys.Length && i < xs.Length; i++)
        {
            if (double.IsNaN(ys[i]) || double.IsInfinity(ys[i])) continue;
            x.Add(xs[i]);
            y.Add(ys[i]);
        }
        return (x.ToArray(), y.ToArray());
    }

    // ------------------------------------------------------------ Y ekseni sığdırma

    public static int LowerBound(double[] xs, double v)
    {
        int i = Array.BinarySearch(xs, v);
        return i < 0 ? ~i : i;
    }

    public static void Extend(double[] xs, double[] ys, double l, double r, ref double lo, ref double hi)
    {
        for (int i = LowerBound(xs, l); i < xs.Length && xs[i] <= r; i++)
        {
            if (ys[i] < lo) lo = ys[i];
            if (ys[i] > hi) hi = ys[i];
        }
    }

    public static (double Lo, double Hi) Pad(double lo, double hi)
    {
        if (lo > hi) return (0, 1);
        double pad = (hi - lo) * 0.06;
        if (pad <= 0) pad = Math.Max(Math.Abs(hi) * 0.01, 1e-6);
        return (lo - pad, hi + pad);
    }


    public static (double Lo, double Hi) FitPanel(ChartPanel p, double l, double r)
    {
        if (p.FixedMin != null && p.FixedMax != null)
        {
            // aralığın %4'ü: 0-100 panelinde 4 puan; yön (-1 / 1) panellerinde çizgi ortada ezilmez
            double edge = (p.FixedMax.Value - p.FixedMin.Value) * 0.04;
            return (p.FixedMin.Value - edge, p.FixedMax.Value + edge);
        }

        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var s in p.Lines) Extend(s.X, s.Y, l, r, ref lo, ref hi);
        foreach (var h in p.HLines)
        {
            if (h < lo) lo = h;
            if (h > hi) hi = h;
        }
        return Pad(lo, hi);
    }

    // ------------------------------------------------------------ çizim yardımcıları

    public static void LockLeftAxis(ScottPlot.Plot plot)
    {
        // Tüm panellerde sol eksen aynı genişlikte olsun ki zaman eksenleri hizalı kalsın
        plot.Axes.Left.MinimumSize = 90;
        plot.Axes.Left.MaximumSize = 90;
    }

    /// <summary>
    /// Değer eksenini sağa alır (piyasa takibi): tüm çizimler sağ eksene bağlanır, sol eksen gizlenir.
    /// Sağ eksen her panelde aynı genişlikte tutulur ki zaman eksenleri hizalı kalsın.
    /// </summary>
    public static void UseRightAxis(ScottPlot.Plot plot, string label)
    {
        foreach (var p in plot.GetPlottables()) p.Axes.YAxis = plot.Axes.Right;
        // sol eksen yalnızca dar bir boşluk olarak kalır (tarih etiketleri kenara yapışmasın)
        plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.EmptyTickGenerator();
        plot.Axes.Left.Label.Text = "";
        plot.Axes.Left.MinimumSize = 14;
        plot.Axes.Left.MaximumSize = 14;
        plot.Axes.Right.IsVisible = true;
        plot.Axes.Right.Label.Text = label;
        plot.Axes.Right.MinimumSize = 90;
        plot.Axes.Right.MaximumSize = 90;
    }

    public static void PlotSeries(ScottPlot.Plot plot, ChartSeries s, float width)
    {
        var sc = plot.Add.Scatter(s.X, s.Y);
        if (s.Dots)
        {
            sc.LineWidth = 0;
            sc.MarkerSize = s.Width > 0 ? 2.5f * s.Width : 4;
            sc.MarkerShape = ScottPlot.MarkerShape.FilledCircle;
            sc.Color = s.LineColor;
            sc.LegendText = s.Name;
            return;
        }
        sc.MarkerSize = 0;
        sc.LineWidth = s.Width > 0 ? s.Width : width;
        sc.Color = s.LineColor;
        sc.LegendText = s.Name;
    }

    public static void PlotHLine(ScottPlot.Plot plot, double y, double x1, double x2)
    {
        var sc = plot.Add.Scatter(new[] { x1, x2 }, new[] { y, y });
        sc.MarkerSize = 0;
        sc.LineWidth = 1;
        sc.Color = GuideColor;
    }

    // Yön int (1/-1) da olsa enum (Long/Short) da olsa çalışsın
    public static bool IsLong(Trade t)
    {
        var d = t.Direction.ToString();
        return d == "1" || d.Equals("Long", StringComparison.OrdinalIgnoreCase);
    }

    // 2 = likidasyon, 1 = stop-loss, 0 = diğer (sinyal / take-profit)
    public static int ExitKind(string? reason)
    {
        var r = (reason ?? "").ToLowerInvariant();
        if (r.Contains("lik")) return 2;
        if (r.Contains("stop")) return 1;
        return 0;
    }

    public static void AddMarkerSet(ScottPlot.Plot plot, IEnumerable<(DateTime Time, decimal Price)> points,
        ScottPlot.MarkerShape shape, ScottPlot.Color color, float size, string? legend)
    {
        var list = points.ToList();
        if (list.Count == 0) return;

        var sc = plot.Add.Scatter(
            list.Select(p => p.Time.ToOADate()).ToArray(),
            list.Select(p => (double)p.Price).ToArray());
        sc.LineWidth = 0;
        sc.MarkerShape = shape;
        sc.MarkerSize = size;
        sc.Color = color;
        if (legend != null) sc.LegendText = legend;
    }
}
