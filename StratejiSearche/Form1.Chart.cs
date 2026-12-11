using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Fiyat sekmesi: mum grafiği + strateji göstergeleri (fiyat üstü katman ve alt paneller)
/// + belirgin işlem işaretleri. Tüm paneller aynı zaman eksenini paylaşır.
/// </summary>
public partial class Form1
{
    // ------------------------------------------------------------ model

    private class ChartSeries
    {
        public string Name = "";
        public double[] X = Array.Empty<double>();
        public double[] Y = Array.Empty<double>();
        public ScottPlot.Color LineColor;
    }

    private class ChartPanel
    {
        public string Key = "";
        public string Title = "";
        public List<ChartSeries> Lines = new();
        public List<double> HLines = new();
        public double? FixedMin, FixedMax;
    }

    private static readonly ScottPlot.Color[] SeriesPalette =
    {
        ScottPlot.Color.FromHex("#1f77b4"), ScottPlot.Color.FromHex("#ff7f0e"),
        ScottPlot.Color.FromHex("#9467bd"), ScottPlot.Color.FromHex("#8c564b"),
        ScottPlot.Color.FromHex("#e377c2"), ScottPlot.Color.FromHex("#17becf"),
        ScottPlot.Color.FromHex("#bcbd22"), ScottPlot.Color.FromHex("#7f7f7f"),
    };
    private static readonly ScottPlot.Color WinColor = ScottPlot.Color.FromHex("#15803d");
    private static readonly ScottPlot.Color LossColor = ScottPlot.Color.FromHex("#dc2626");
    private static readonly ScottPlot.Color LiqColor = ScottPlot.Color.FromHex("#7f1d1d");
    private static readonly ScottPlot.Color LongColor = ScottPlot.Color.FromHex("#1d4ed8");
    private static readonly ScottPlot.Color ShortColor = ScottPlot.Color.FromHex("#7e22ce");
    private static readonly ScottPlot.Color GuideColor = ScottPlot.Color.FromHex("#888888");

    private static readonly string[] PanelOrder = { "price", "vol", "rsi", "stoch", "macd", "atr" };

    // ------------------------------------------------------------ durum

    private TableLayoutPanel? _chartLayout;
    private CheckBox chkInd = null!, chkLinks = null!, chkMarks = null!;
    private NumericUpDown numView = null!;
    private readonly System.Windows.Forms.Timer _syncTimer = new() { Interval = 60 };
    private readonly List<ScottPlot.WinForms.FormsPlot> _subPlots = new();
    private List<ScottPlot.WinForms.FormsPlot> _chartPlots = new();
    private List<Func<double, double, (double Lo, double Hi)>> _fits = new();
    private double[] _lastL = Array.Empty<double>(), _lastR = Array.Empty<double>();

    private string _cSymbol = "", _cInterval = "";
    private TimeSpan _cSpan;
    private List<Candle>? _cCandles;
    private double[] _cXs = Array.Empty<double>();
    private StrategyDefinition? _cDef;
    private BacktestResult? _cResult;
    private ChartPanel? _overlay;

    // ------------------------------------------------------------ giriş noktası

    private void DrawPriceChart(string symbol, string interval, TimeSpan span,
        List<Candle> candles, BacktestResult result)
    {
        EnsureChartHost();
        _cSymbol = symbol;
        _cInterval = interval;
        _cSpan = span;
        _cCandles = candles;
        _cResult = result;
        _cDef = cmbStrategy.SelectedItem as StrategyDefinition;
        _cXs = candles.Select(c => c.OpenTime.ToOADate()).ToArray();
        RedrawChart(false);
    }

    private void EnsureChartHost()
    {
        if (_chartLayout != null) return;

        var tab = plotPrice.Parent!;           // "Fiyat ve İşlemler" sekmesi
        tab.Controls.Remove(plotPrice);

        _chartLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1 };
        _chartLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        plotPrice.Dock = DockStyle.Fill;
        plotPrice.Margin = Padding.Empty;
        _chartLayout.Controls.Add(plotPrice, 0, 0);

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(6, 4, 6, 0)
        };
        chkInd = new CheckBox { Text = "Göstergeler", Checked = true, AutoSize = true };
        chkLinks = new CheckBox { Text = "İşlem çizgileri", Checked = true, AutoSize = true };
        chkMarks = new CheckBox { Text = "İşaretler", Checked = true, AutoSize = true };
        numView = new NumericUpDown { Minimum = 0, Maximum = 500000, Value = 600, Width = 80 };
        bar.Controls.Add(chkInd);
        bar.Controls.Add(chkLinks);
        bar.Controls.Add(chkMarks);
        bar.Controls.Add(new Label { Text = "İlk görünüm: son", AutoSize = true, Margin = new Padding(14, 6, 3, 0) });
        bar.Controls.Add(numView);
        bar.Controls.Add(new Label
        {
            Text = "mum (0 = tümü)   |   'İşlem Listesi'nde satıra çift tıkla: grafikte o işleme git",
            AutoSize = true,
            Margin = new Padding(3, 6, 3, 0)
        });

        // Sıra önemli: Fill önce, Top sonra eklenir
        tab.Controls.Add(_chartLayout);
        tab.Controls.Add(bar);

        chkInd.CheckedChanged += (_, _) => RedrawChart(true);
        chkLinks.CheckedChanged += (_, _) => RedrawChart(true);
        chkMarks.CheckedChanged += (_, _) => RedrawChart(true);
        numView.ValueChanged += (_, _) =>
        {
            if (_cCandles == null || _chartPlots.Count == 0) return;
            var (l, r) = DefaultView();
            ApplyView(l, r);
        };
        _syncTimer.Tick += (_, _) => SyncAxes();
        FormClosed += (_, _) => _syncTimer.Stop();
        gridTrades.CellDoubleClick += GridTrades_CellDoubleClick;
    }

    // ------------------------------------------------------------ çizim

    private void RedrawChart(bool keepView)
    {
        if (_cCandles == null || _cResult == null || _chartLayout == null) return;
        var candles = _cCandles;
        var res = _cResult;

        double? keepL = null, keepR = null;
        if (keepView && _chartPlots.Count > 0)
        {
            var lim = plotPrice.Plot.Axes.GetLimits();
            keepL = lim.Left;
            keepR = lim.Right;
        }

        _syncTimer.Stop();

        var panels = chkInd.Checked && _cDef != null ? BuildPanels(_cDef, candles) : new List<ChartPanel>();
        _overlay = panels.FirstOrDefault(p => p.Key == "price");
        var subs = panels.Where(p => p.Key != "price").ToList();

        foreach (var old in _subPlots)
        {
            _chartLayout.Controls.Remove(old);
            old.Dispose();
        }
        _subPlots.Clear();

        _chartLayout.SuspendLayout();
        _chartLayout.RowStyles.Clear();
        _chartLayout.RowCount = 1 + subs.Count;
        _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // ---- fiyat paneli
        var pp = plotPrice.Plot;
        pp.Clear();

        var ohlcs = candles.Select(c => new ScottPlot.OHLC(
            (double)c.Open, (double)c.High, (double)c.Low, (double)c.Close,
            c.OpenTime, _cSpan)).ToList();
        pp.Add.Candlestick(ohlcs);

        bool legend = false;
        if (_overlay != null)
        {
            foreach (var s in _overlay.Lines) { PlotSeries(pp, s, 1.8f); legend = true; }
            foreach (var h in _overlay.HLines) PlotHLine(pp, h, _cXs[0], _cXs[^1]);
        }

        if (DrawTradeMarks(pp, res.Trades, chkLinks.Checked, chkMarks.Checked)) legend = true;

        pp.Axes.DateTimeTicksBottom();
        pp.YLabel("Fiyat");
        pp.Title($"{_cSymbol} {_cInterval}");
        LockLeftAxis(pp);
        if (legend) pp.ShowLegend(); else pp.HideLegend();

        // ---- alt paneller
        for (int i = 0; i < subs.Count; i++)
        {
            var sp = subs[i];
            var fp = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
            _chartLayout.Controls.Add(fp, 0, i + 1);
            _subPlots.Add(fp);

            var p = fp.Plot;
            foreach (var s in sp.Lines) PlotSeries(p, s, 1.6f);
            foreach (var h in sp.HLines) PlotHLine(p, h, _cXs[0], _cXs[^1]);
            p.Axes.DateTimeTicksBottom();
            p.YLabel(sp.Title);
            LockLeftAxis(p);
            if (sp.Lines.Count > 0) p.ShowLegend();
        }
        _chartLayout.ResumeLayout(true);

        // ---- ortak görünüm
        _chartPlots = new List<ScottPlot.WinForms.FormsPlot> { plotPrice };
        _chartPlots.AddRange(_subPlots);
        _fits = new List<Func<double, double, (double Lo, double Hi)>> { FitPrice };
        foreach (var s in subs)
        {
            var panel = s;
            _fits.Add((l, r) => FitPanel(panel, l, r));
        }
        _lastL = new double[_chartPlots.Count];
        _lastR = new double[_chartPlots.Count];

        var (vl, vr) = keepL != null && keepR != null ? (keepL.Value, keepR.Value) : DefaultView();
        ApplyView(vl, vr);
        _syncTimer.Start();
    }

    /// <summary>
    /// İşlem çizgileri (giriş→çıkış, kârlı yeşil / zararlı kırmızı) ve giriş/çıkış işaretleri.
    /// Backtest ve paper trading grafikleri aynı işaretleri kullanır. Lejant eklendiyse true döner.
    /// </summary>
    private static bool DrawTradeMarks(ScottPlot.Plot pp, IReadOnlyList<Trade> trades, bool links, bool marks)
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

    private (double L, double R) DefaultView()
    {
        int n = _cCandles!.Count;
        int view = (int)numView.Value;
        int i0 = view <= 0 ? 0 : Math.Max(0, n - view);
        double bar = _cSpan.TotalDays;
        return (_cXs[i0] - bar, _cXs[n - 1] + 3 * bar);
    }

    private void ApplyView(double l, double r)
    {
        for (int i = 0; i < _chartPlots.Count; i++)
        {
            var (lo, hi) = _fits[i](l, r);
            _chartPlots[i].Plot.Axes.SetLimits(l, r, lo, hi);
            _chartPlots[i].Refresh();
            _lastL[i] = l;
            _lastR[i] = r;
        }
    }

    /// <summary>Bir panelde zaman ekseni değişince (kaydırma/zoom) diğerlerine uygular.</summary>
    private void SyncAxes()
    {
        if (_chartPlots.Count < 2 || _lastL.Length != _chartPlots.Count) return;

        int src = -1;
        double l = 0, r = 0;
        for (int i = 0; i < _chartPlots.Count; i++)
        {
            var lim = _chartPlots[i].Plot.Axes.GetLimits();
            if (Math.Abs(lim.Left - _lastL[i]) > 1e-9 || Math.Abs(lim.Right - _lastR[i]) > 1e-9)
            {
                src = i;
                l = lim.Left;
                r = lim.Right;
                break;
            }
        }
        if (src < 0) return;

        for (int j = 0; j < _chartPlots.Count; j++)
        {
            if (j != src)
            {
                _chartPlots[j].Plot.Axes.SetLimitsX(l, r);
                _chartPlots[j].Refresh();
            }
            _lastL[j] = l;
            _lastR[j] = r;
        }
    }

    private void GridTrades_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _cResult == null || _cCandles == null || _chartPlots.Count == 0) return;
        if (e.RowIndex >= _cResult.Trades.Count) return;

        var t = _cResult.Trades[e.RowIndex];
        double bar = _cSpan.TotalDays;
        double a = t.EntryTime.ToOADate(), b = t.ExitTime.ToOADate();
        double pad = Math.Max(25 * bar, (b - a) * 0.6);
        ApplyView(a - pad, b + pad);

        if (plotPrice.Parent is TabPage page && page.Parent is TabControl tc) tc.SelectedTab = page;
    }

    // ------------------------------------------------------------ paneller

    private static string? PanelKey(IndicatorKind k) => k switch
    {
        IndicatorKind.Price or IndicatorKind.Sma or IndicatorKind.Ema or IndicatorKind.Bollinger => "price",
        IndicatorKind.Volume => "vol",
        IndicatorKind.Rsi => "rsi",
        IndicatorKind.Stochastic => "stoch",
        IndicatorKind.Macd => "macd",
        IndicatorKind.Atr => "atr",
        _ => null
    };

    private static string PanelTitle(string key) => key switch
    {
        "vol" => "Hacim",
        "rsi" => "RSI",
        "stoch" => "Stochastic",
        "macd" => "MACD",
        "atr" => "ATR",
        _ => "Fiyat"
    };

    private static IEnumerable<(Operand Op, Operand Other)> OperandPairs(StrategyDefinition def)
    {
        var groups = new[] { def.LongEntry, def.LongExit, def.ShortEntry, def.ShortExit };
        foreach (var g in groups)
            foreach (var c in g.Conditions)
            {
                yield return (c.Left, c.Right);
                yield return (c.Right, c.Left);
            }
    }

    private List<ChartPanel> BuildPanels(StrategyDefinition def, List<Candle> candles, double[]? xs = null)
    {
        var xAxis = xs ?? _cXs;
        var panels = new Dictionary<string, ChartPanel>();
        var seen = new HashSet<string>();
        int colorIdx = 0;

        ChartPanel Get(string key)
        {
            if (!panels.TryGetValue(key, out var panel))
            {
                panel = new ChartPanel { Key = key, Title = PanelTitle(key) };
                if (key is "rsi" or "stoch") { panel.FixedMin = 0; panel.FixedMax = 100; }
                panels[key] = panel;
            }
            return panel;
        }

        void AddSeries(Operand o)
        {
            string? key = PanelKey(o.Kind);
            if (key == null || o.Kind == IndicatorKind.Price) return;
            if (!seen.Add(o.Key())) return;

            var (sx, sy) = CleanSeries(xAxis, IndicatorLibrary.Compute(o, candles));
            if (sx.Length == 0) return;

            Get(key).Lines.Add(new ChartSeries
            {
                Name = o.Describe(),
                X = sx,
                Y = sy,
                LineColor = SeriesPalette[colorIdx++ % SeriesPalette.Length]
            });
        }

        foreach (var (op, other) in OperandPairs(def))
        {
            if (op.Kind == IndicatorKind.Constant)
            {
                string? key = other.Kind == IndicatorKind.Constant ? null : PanelKey(other.Kind);
                if (key != null)
                {
                    var target = Get(key);
                    if (!target.HLines.Contains(op.P1)) target.HLines.Add(op.P1);
                }
                continue;
            }

            switch (op.Kind)
            {
                case IndicatorKind.Bollinger:
                    for (int k = 0; k < 3; k++)
                        AddSeries(Operand.Of(IndicatorKind.Bollinger, op.P1, op.P2, op.P3, k));
                    break;
                case IndicatorKind.Macd:
                    AddSeries(Operand.Of(IndicatorKind.Macd, op.P1, op.P2, op.P3, 0));
                    AddSeries(Operand.Of(IndicatorKind.Macd, op.P1, op.P2, op.P3, 1));
                    var macdPanel = Get("macd");
                    if (!macdPanel.HLines.Contains(0)) macdPanel.HLines.Add(0);
                    break;
                case IndicatorKind.Stochastic:
                    AddSeries(Operand.Of(IndicatorKind.Stochastic, op.P1, op.P2, op.P3, 0));
                    AddSeries(Operand.Of(IndicatorKind.Stochastic, op.P1, op.P2, op.P3, 1));
                    break;
                default:
                    AddSeries(op);
                    break;
            }
        }

        return PanelOrder.Where(panels.ContainsKey).Select(k => panels[k]).ToList();
    }

    private static (double[] X, double[] Y) CleanSeries(double[] xs, double[] ys)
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

    private static int LowerBound(double[] xs, double v)
    {
        int i = Array.BinarySearch(xs, v);
        return i < 0 ? ~i : i;
    }

    private static void Extend(double[] xs, double[] ys, double l, double r, ref double lo, ref double hi)
    {
        for (int i = LowerBound(xs, l); i < xs.Length && xs[i] <= r; i++)
        {
            if (ys[i] < lo) lo = ys[i];
            if (ys[i] > hi) hi = ys[i];
        }
    }

    private static (double Lo, double Hi) Pad(double lo, double hi)
    {
        if (lo > hi) return (0, 1);
        double pad = (hi - lo) * 0.06;
        if (pad <= 0) pad = Math.Max(Math.Abs(hi) * 0.01, 1e-6);
        return (lo - pad, hi + pad);
    }

    private (double Lo, double Hi) FitPrice(double l, double r)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        var c = _cCandles!;
        for (int i = LowerBound(_cXs, l); i < c.Count && _cXs[i] <= r; i++)
        {
            double low = (double)c[i].Low, high = (double)c[i].High;
            if (low < lo) lo = low;
            if (high > hi) hi = high;
        }
        if (_overlay != null)
            foreach (var s in _overlay.Lines) Extend(s.X, s.Y, l, r, ref lo, ref hi);
        return Pad(lo, hi);
    }

    private static (double Lo, double Hi) FitPanel(ChartPanel p, double l, double r)
    {
        if (p.FixedMin != null && p.FixedMax != null) return (p.FixedMin.Value - 4, p.FixedMax.Value + 4);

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

    private static void LockLeftAxis(ScottPlot.Plot plot)
    {
        // Tüm panellerde sol eksen aynı genişlikte olsun ki zaman eksenleri hizalı kalsın
        plot.Axes.Left.MinimumSize = 90;
        plot.Axes.Left.MaximumSize = 90;
    }

    private static void PlotSeries(ScottPlot.Plot plot, ChartSeries s, float width)
    {
        var sc = plot.Add.Scatter(s.X, s.Y);
        sc.MarkerSize = 0;
        sc.LineWidth = width;
        sc.Color = s.LineColor;
        sc.LegendText = s.Name;
    }

    private static void PlotHLine(ScottPlot.Plot plot, double y, double x1, double x2)
    {
        var sc = plot.Add.Scatter(new[] { x1, x2 }, new[] { y, y });
        sc.MarkerSize = 0;
        sc.LineWidth = 1;
        sc.Color = GuideColor;
    }

    // Yön int (1/-1) da olsa enum (Long/Short) da olsa çalışsın
    private static bool IsLong(Trade t)
    {
        var d = t.Direction.ToString();
        return d == "1" || d.Equals("Long", StringComparison.OrdinalIgnoreCase);
    }

    // 2 = likidasyon, 1 = stop-loss, 0 = diğer (sinyal / take-profit)
    private static int ExitKind(string? reason)
    {
        var r = (reason ?? "").ToLowerInvariant();
        if (r.Contains("lik")) return 2;
        if (r.Contains("stop")) return 1;
        return 0;
    }

    private static void AddMarkerSet(ScottPlot.Plot plot, IEnumerable<(DateTime Time, decimal Price)> points,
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