using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

/// <summary>
/// Fiyat sekmesi: mum grafiği + strateji göstergeleri (fiyat üstü katman ve alt paneller)
/// + belirgin işlem işaretleri. Tüm paneller aynı zaman eksenini paylaşır.
/// </summary>
public partial class Form1
{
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

        Theme.StylePlots(_chartPlots);
        var (vl, vr) = keepL != null && keepR != null ? (keepL.Value, keepR.Value) : DefaultView();
        ApplyView(vl, vr);
        _syncTimer.Start();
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
        if (gridTrades.Rows[e.RowIndex].DataBoundItem is not TradeRow row || row.No < 1 || row.No > _cResult.Trades.Count) return;

        var t = _cResult.Trades[row.No - 1];
        double bar = _cSpan.TotalDays;
        double a = t.EntryTime.ToOADate(), b = t.ExitTime.ToOADate();
        double pad = Math.Max(25 * bar, (b - a) * 0.6);
        ApplyView(a - pad, b + pad);

        ShowBacktestPage(_tabPrice);
    }

    // ------------------------------------------------------------ paneller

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

    private List<ChartPanel> BuildPanels(StrategyDefinition def, List<Candle> candles, double[]? xs = null) =>
        BuildPanelsFor(OperandPairs(def), candles, xs ?? _cXs);
}