using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

/// <summary>
/// Paper / Canlı sekmesinde seçili işlemin canlı grafiği: mumlar (son mum devam ediyor), stratejinin göstergeleri,
/// sanal işlem işaretleri ve açık pozisyonun giriş / stop / hedef / likidasyon çizgileri.
/// Her veri güncellemesinde (yaklaşık 10 sn) yeniden çizilir.
/// </summary>
public partial class Form1
{
    private const int PaperIndicatorWarmup = 1500;   // göstergeler için görünenden fazla mum hesaplanır

    private TableLayoutPanel _paperChartLayout = null!;
    private ScottPlot.WinForms.FormsPlot plotPaper = null!;
    private readonly List<ScottPlot.WinForms.FormsPlot> _paperSubPlots = new();
    private CheckBox chkPaperFollow = null!, chkPaperInd = null!, chkPaperLinks = null!, chkPaperMarks = null!;
    private NumericUpDown numPaperView = null!;
    private readonly System.Windows.Forms.Timer _paperSyncTimer = new() { Interval = 80 };
    private double[] _pLastL = Array.Empty<double>(), _pLastR = Array.Empty<double>();
    private int _paperPanelSignature = -1;

    private Control BuildPaperChart()
    {
        var host = new Panel { Dock = DockStyle.Fill };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 2, 6, 0) };
        chkPaperFollow = new CheckBox { Text = "Canlı takip (son mumlara kaydır)", Checked = true, AutoSize = true };
        chkPaperInd = new CheckBox { Text = "Göstergeler", Checked = true, AutoSize = true };
        numPaperView = new NumericUpDown { Minimum = 30, Maximum = 5000, Value = 150, Increment = 50, Width = 70 };
        bar.Controls.Add(chkPaperFollow);
        chkPaperLinks = new CheckBox { Text = "İşlem çizgileri", Checked = true, AutoSize = true };
        chkPaperMarks = new CheckBox { Text = "İşaretler", Checked = true, AutoSize = true };
        bar.Controls.Add(chkPaperInd);
        bar.Controls.Add(chkPaperLinks);
        bar.Controls.Add(chkPaperMarks);
        bar.Controls.Add(new Label { Text = "Gösterilen mum:", AutoSize = true, Margin = new Padding(12, 6, 3, 0) });
        bar.Controls.Add(numPaperView);
        new ToolTip().SetToolTip(chkPaperInd, "Son mum henüz kapanmadı: o mumdaki gösterge değerleri kapanışa kadar değişebilir. Kararlar sadece kapanmış mumlarla verilir.");

        _paperChartLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1 };
        _paperChartLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _paperChartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        plotPaper = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _paperChartLayout.Controls.Add(plotPaper, 0, 0);

        host.Controls.Add(_paperChartLayout);
        host.Controls.Add(bar);

        chkPaperFollow.CheckedChanged += (_, _) => RedrawPaperChart();
        chkPaperLinks.CheckedChanged += (_, _) => RedrawPaperChart();
        chkPaperMarks.CheckedChanged += (_, _) => RedrawPaperChart();
        chkPaperInd.CheckedChanged += (_, _) => { _paperPanelSignature = -1; RedrawPaperChart(); };
        numPaperView.ValueChanged += (_, _) => RedrawPaperChart(forceView: true);
        _paperSyncTimer.Tick += (_, _) => SyncPaperAxes();
        FormClosed += (_, _) => _paperSyncTimer.Stop();
        return host;
    }

    /// <summary>Seçili işlem yokken boş grafik.</summary>
    private void ClearPaperChart()
    {
        _paperSyncTimer.Stop();
        EnsurePaperSubPlots(0);
        plotPaper.Plot.Clear();
        plotPaper.Plot.HideLegend();
        plotPaper.Plot.Title("İşlem başlatılınca canlı grafik burada görünür");
        plotPaper.Refresh();
    }

    /// <summary>Seçili işlemin verisiyle grafiği baştan çizer. Kullanıcı kaydırdıysa (canlı takip kapalı) görünümü korur.</summary>
    private void RedrawPaperChart(bool forceView = false)
    {
        if (_sel == null || plotPaper == null) return;
        var session = _sel.Session;

        int view = (int)numPaperView.Value;
        var (closed, live) = session.GetChartCandles(view + PaperIndicatorWarmup);
        var candles = new List<Candle>(closed);
        if (live != null) candles.Add(live);
        if (candles.Count == 0) return;

        var (span, _) = Intervals[session.Interval];
        var xs = candles.Select(c => c.OpenTime.ToOADate()).ToArray();
        var st = session.GetStatus();
        var trades = session.Trades;
        var def = _sel.Def;

        // Önceki görünüm (kullanıcı kaydırdıysa korunur)
        double? keepL = null, keepR = null;
        if (!chkPaperFollow.Checked && !forceView && plotPaper.Plot.GetPlottables().Any())
        {
            var lim = plotPaper.Plot.Axes.GetLimits();
            keepL = lim.Left; keepR = lim.Right;
        }

        var panels = chkPaperInd.Checked ? BuildPanels(def, candles, xs) : new List<ChartPanel>();
        var overlay = panels.FirstOrDefault(p => p.Key == "price");
        var subs = panels.Where(p => p.Key != "price").ToList();

        _paperSyncTimer.Stop();
        EnsurePaperSubPlots(subs.Count);

        // ---- fiyat paneli
        var pp = plotPaper.Plot;
        pp.Clear();
        pp.Add.Candlestick(candles.Select(c => new ScottPlot.OHLC(
            (double)c.Open, (double)c.High, (double)c.Low, (double)c.Close, c.OpenTime, span)).ToList());

        if (overlay != null)
        {
            foreach (var s in overlay.Lines) PlotSeries(pp, s, 1.8f);
            foreach (var h in overlay.HLines) PlotHLine(pp, h, xs[0], xs[^1]);
        }

        double x0 = xs[0];
        var visibleTrades = trades.Where(t => t.ExitTime.ToOADate() >= x0).ToList();
        DrawTradeMarks(pp, visibleTrades, chkPaperLinks.Checked, chkPaperMarks.Checked);

        // ---- açık pozisyon çizgileri
        var levels = new List<double>();
        if (st.Direction != 0)
        {
            var entryTime = session.OpenEntryTime ?? st.LastClosedBar;
            double xe = entryTime.ToOADate();
            double xEnd = xs[^1] + span.TotalDays;
            AddLevel(pp, st.EntryPrice, xe, xEnd, st.Direction == 1 ? LongColor : ShortColor, false,
                $"{(st.Direction == 1 ? "Long" : "Short")} giriş {st.EntryPrice:0.####}", levels);
            if (chkPaperMarks.Checked)   // açık pozisyonun girişi (henüz çıkışı yok)
                AddMarkerSet(pp, new[] { (entryTime, st.EntryPrice) },
                    st.Direction == 1 ? ScottPlot.MarkerShape.FilledTriangleUp : ScottPlot.MarkerShape.FilledTriangleDown,
                    st.Direction == 1 ? LongColor : ShortColor, 18, "Açık pozisyon girişi");
            if (st.StopPrice > 0) AddLevel(pp, st.StopPrice, xe, xEnd, LossColor, true, $"Stop {st.StopPrice:0.####}", levels);
            if (st.TakeProfitPrice > 0) AddLevel(pp, st.TakeProfitPrice, xe, xEnd, WinColor, true, $"Hedef {st.TakeProfitPrice:0.####}", levels);
            if (st.LiquidationPrice > 0) AddLevel(pp, st.LiquidationPrice, xe, xEnd, LiqColor, true, $"Likidasyon {st.LiquidationPrice:0.####}", levels);
        }

        pp.Axes.DateTimeTicksBottom();
        pp.YLabel("Fiyat");
        pp.Title($"{session.Symbol} {session.Interval}  |  son fiyat {st.LastPrice:0.####}  |  {PaperTradingSession.DirText(st.Direction)}");
        LockLeftAxis(pp);
        pp.ShowLegend();

        // ---- alt paneller (RSI, MACD, ...)
        for (int i = 0; i < subs.Count; i++)
        {
            var sp = subs[i];
            var p = _paperSubPlots[i].Plot;
            p.Clear();
            foreach (var s in sp.Lines) PlotSeries(p, s, 1.6f);
            foreach (var h in sp.HLines) PlotHLine(p, h, xs[0], xs[^1]);
            p.Axes.DateTimeTicksBottom();
            p.YLabel(sp.Title);
            LockLeftAxis(p);
            if (sp.Lines.Count > 0) p.ShowLegend();
        }

        // ---- görünüm
        double barW = span.TotalDays;
        int i0 = Math.Max(0, candles.Count - view);
        double l = keepL ?? xs[i0] - barW, r = keepR ?? xs[^1] + 4 * barW;

        var all = new List<ScottPlot.WinForms.FormsPlot> { plotPaper };
        all.AddRange(_paperSubPlots.Take(subs.Count));
        Theme.StylePlots(all);
        _pLastL = new double[all.Count];
        _pLastR = new double[all.Count];
        for (int k = 0; k < all.Count; k++)
        {
            (double lo, double hi) = k == 0
                ? FitPaperPrice(candles, xs, overlay, levels, l, r)
                : FitPanel(subs[k - 1], l, r);
            all[k].Plot.Axes.SetLimits(l, r, lo, hi);
            all[k].Refresh();
            _pLastL[k] = l;
            _pLastR[k] = r;
        }
        _paperSyncTimer.Start();
    }

    private void EnsurePaperSubPlots(int count)
    {
        if (_paperPanelSignature == count && _paperSubPlots.Count == count) return;

        _paperChartLayout.SuspendLayout();
        foreach (var old in _paperSubPlots)
        {
            _paperChartLayout.Controls.Remove(old);
            old.Dispose();
        }
        _paperSubPlots.Clear();
        _paperChartLayout.RowStyles.Clear();
        _paperChartLayout.RowCount = 1 + count;
        _paperChartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < count; i++)
        {
            var fp = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _paperChartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
            _paperChartLayout.Controls.Add(fp, 0, i + 1);
            _paperSubPlots.Add(fp);
        }
        _paperChartLayout.ResumeLayout(true);
        _paperPanelSignature = count;
    }

    private static void AddLevel(ScottPlot.Plot plot, decimal price, double x1, double x2, ScottPlot.Color color,
        bool dashed, string label, List<double> levels)
    {
        double y = (double)price;
        var sc = plot.Add.Scatter(new[] { x1, x2 }, new[] { y, y });
        sc.MarkerSize = 0;
        sc.LineWidth = 2;
        sc.Color = color;
        if (dashed) sc.LinePattern = ScottPlot.LinePattern.Dashed;
        sc.LegendText = label;
        levels.Add(y);
    }

    private static (double Lo, double Hi) FitPaperPrice(List<Candle> c, double[] xs, ChartPanel? overlay,
        List<double> levels, double l, double r)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        for (int i = LowerBound(xs, l); i < c.Count && xs[i] <= r; i++)
        {
            lo = Math.Min(lo, (double)c[i].Low);
            hi = Math.Max(hi, (double)c[i].High);
        }
        if (overlay != null)
            foreach (var s in overlay.Lines) Extend(s.X, s.Y, l, r, ref lo, ref hi);
        // Stop ve hedef görünsün; likidasyon çok uzaktaysa ekranı sıkıştırmasın
        foreach (var y in levels)
        {
            if (lo == double.MaxValue) break;
            double range = Math.Max(hi - lo, Math.Abs(hi) * 0.002);
            if (y >= lo - range && y <= hi + range) { lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
        }
        return Pad(lo, hi);
    }

    private void SyncPaperAxes()
    {
        var all = new List<ScottPlot.WinForms.FormsPlot> { plotPaper };
        all.AddRange(_paperSubPlots);
        if (_pLastL.Length != all.Count) return;

        int src = -1;
        double l = 0, r = 0;
        for (int i = 0; i < all.Count; i++)
        {
            var lim = all[i].Plot.Axes.GetLimits();
            if (Math.Abs(lim.Left - _pLastL[i]) > 1e-9 || Math.Abs(lim.Right - _pLastR[i]) > 1e-9)
            {
                src = i; l = lim.Left; r = lim.Right;
                break;
            }
        }
        if (src < 0) return;

        // Kullanıcı grafiği kaydırdı: canlı takibi bırak ki görünüm geri zıplamasın
        if (chkPaperFollow.Checked) chkPaperFollow.Checked = false;

        for (int j = 0; j < all.Count; j++)
        {
            if (j != src)
            {
                all[j].Plot.Axes.SetLimitsX(l, r);
                all[j].Refresh();
            }
            _pLastL[j] = l;
            _pLastR[j] = r;
        }
    }
}
