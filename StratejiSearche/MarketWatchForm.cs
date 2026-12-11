using System.Globalization;
using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

/// <summary>
/// Piyasa Takibi: stratejiden bağımsız, istenen coin ve göstergelerle canlı grafik.
/// Üstte sembol / zaman dilimi / göstergeler, ortada fiyat grafiği ve osilatör panelleri,
/// sağda gruplu izleme listesi (son fiyat, 24s değişim) ve seçili sembolün özeti.
/// Sadece herkese açık Binance verisi okunur; emir gönderilmez.
/// </summary>
public class MarketWatchForm : Form
{
    private static MarketWatchForm? _instance;

    public static void ShowSingle(Form owner)
    {
        if (_instance == null || _instance.IsDisposed)
        {
            _instance = new MarketWatchForm();
            _instance.Show();
        }
        else
        {
            if (_instance.WindowState == FormWindowState.Minimized) _instance.WindowState = FormWindowState.Normal;
            _instance.Activate();
        }
    }

    private static readonly (string Name, TimeSpan Span)[] IntervalList =
    {
        ("1m", TimeSpan.FromMinutes(1)), ("5m", TimeSpan.FromMinutes(5)), ("15m", TimeSpan.FromMinutes(15)),
        ("30m", TimeSpan.FromMinutes(30)), ("1h", TimeSpan.FromHours(1)), ("4h", TimeSpan.FromHours(4)),
        ("1d", TimeSpan.FromDays(1)),
    };
    private const int IndicatorWarmup = 500;

    private readonly MarketWatchSettings _settings = MarketWatchSettings.Load();
    private readonly CandleRepository _repo = new(new BinanceDataService());
    private readonly ILiveCandleSource _live = new BinanceLiveCandleSource();
    private readonly MarketDataService _market = new();

    // ---- veri
    private List<Candle> _closed = new();
    private Candle? _liveBar;
    private string _dataSymbol = "", _dataInterval = "";   // _closed listesinin ait olduğu sembol / zaman dilimi
    private int _loadVersion;
    private bool _chartBusy, _tickerBusy;
    private readonly Dictionary<string, MarketTicker> _tickers = new();

    // ---- kontroller
    private readonly TextBox _txtSymbol = new() { Width = 120, CharacterCasing = CharacterCasing.Upper };
    private readonly FlowLayoutPanel _intervalBar = new() { AutoSize = true, WrapContents = false, Margin = new Padding(8, 0, 0, 0) };
    private readonly NumericUpDown _numBars = new() { Minimum = 30, Maximum = 3000, Increment = 50, Width = 70 };
    private readonly CheckBox _chkFollow = new() { Text = "Canlı takip", Checked = true, AutoSize = true, Margin = new Padding(8, 8, 3, 0) };
    private readonly Label _lblStatus = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(10, 8, 3, 0) };
    private readonly Label _lblHeader = new() { Dock = DockStyle.Top, Height = 26, Padding = new Padding(8, 5, 0, 0), Font = new Font("Segoe UI", 9.5F) };

    private readonly TableLayoutPanel _chartLayout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1 };
    private readonly ScottPlot.WinForms.FormsPlot _plot = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly List<ScottPlot.WinForms.FormsPlot> _subPlots = new();
    private double[] _lastL = Array.Empty<double>(), _lastR = Array.Empty<double>();

    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly Label _detSymbol = new() { AutoSize = true, Font = new Font("Segoe UI", 12F, FontStyle.Bold) };
    private readonly Label _detSub = new() { AutoSize = true, ForeColor = Theme.Muted, Text = "Binance · Spot" };
    private readonly Label _detPrice = new() { AutoSize = true, Font = new Font("Segoe UI", 22F, FontStyle.Bold) };
    private readonly Label _detChange = new() { AutoSize = true, Font = new Font("Segoe UI", 11F, FontStyle.Bold) };
    private readonly Label _detRange = new() { AutoSize = true };
    private readonly Label _detVol = new() { AutoSize = true, ForeColor = Theme.Muted };

    private readonly System.Windows.Forms.Timer _chartTimer = new() { Interval = 5000 };
    private readonly System.Windows.Forms.Timer _tickerTimer = new() { Interval = 10000 };
    private readonly System.Windows.Forms.Timer _syncTimer = new() { Interval = 80 };

    public MarketWatchForm()
    {
        Text = "Piyasa Takibi";
        Font = new Font("Segoe UI", 9F);
        Size = new Size(1500, 900);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1000, 600);

        BuildLayout();
        Theme.Attach(this);
        Theme.Changed += OnThemeChanged;

        _txtSymbol.Text = _settings.Symbol;
        _numBars.Value = Math.Clamp(_settings.VisibleBars, (int)_numBars.Minimum, (int)_numBars.Maximum);
        RebuildWatchlist();
        HighlightInterval();

        _chartTimer.Tick += async (_, _) => await PollChartAsync();
        _tickerTimer.Tick += async (_, _) => await PollTickersAsync();
        _syncTimer.Tick += (_, _) => SyncAxes();

        Shown += async (_, _) =>
        {
            await LoadChartAsync();
            await PollTickersAsync();
            _chartTimer.Start();
            _tickerTimer.Start();
            _syncTimer.Start();
        };
        FormClosed += (_, _) =>
        {
            _chartTimer.Stop(); _tickerTimer.Stop(); _syncTimer.Stop();
            Theme.Changed -= OnThemeChanged;
            _settings.VisibleBars = (int)_numBars.Value;
            _settings.Save();
        };
    }

    // ================================================================= yerleşim

    private void BuildLayout()
    {
        // ---- üst araç çubuğu
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(6, 6, 6, 4) };
        var btnGo = AutoButton("Aç");
        var btnInd = AutoButton("Göstergeler...");
        btnInd.Margin = new Padding(12, 3, 3, 3);
        top.Controls.Add(_txtSymbol);
        top.Controls.Add(btnGo);
        foreach (var (name, _) in IntervalList)
        {
            var b = AutoButton(name);
            b.Tag = name;
            b.MinimumSize = new Size(40, 0);
            b.Margin = new Padding(1, 3, 1, 3);
            b.Click += async (_, _) => { _settings.Interval = name; HighlightInterval(); await LoadChartAsync(); };
            _intervalBar.Controls.Add(b);
        }
        top.Controls.Add(_intervalBar);
        top.Controls.Add(btnInd);
        top.Controls.Add(new Label { Text = "Gösterilen mum:", AutoSize = true, Margin = new Padding(12, 8, 3, 0) });
        top.Controls.Add(_numBars);
        top.Controls.Add(_chkFollow);
        top.Controls.Add(_lblStatus);

        _txtSymbol.Margin = new Padding(3, 5, 3, 3);
        _txtSymbol.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await OpenSymbolAsync(_txtSymbol.Text);
        };
        btnGo.Click += async (_, _) => await OpenSymbolAsync(_txtSymbol.Text);
        btnInd.Click += (_, _) => EditIndicators();
        _numBars.ValueChanged += (_, _) => { _chkFollow.Checked = true; Redraw(); };
        _chkFollow.CheckedChanged += (_, _) => { if (_chkFollow.Checked) Redraw(); };

        // ---- grafik
        _chartLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _chartLayout.Controls.Add(_plot, 0, 0);
        var chartHost = new Panel { Dock = DockStyle.Fill };
        chartHost.Controls.Add(_chartLayout);
        chartHost.Controls.Add(_lblHeader);

        // ---- sağ panel: izleme listesi + detay
        var listBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(4, 4, 4, 2) };
        var lblList = new Label { Text = "İzleme Listesi", AutoSize = true, Font = new Font("Segoe UI", 10F, FontStyle.Bold), Margin = new Padding(3, 5, 12, 0) };
        var btnAdd = AutoButton("+");
        var btnDel = AutoButton("−");
        var btnGroup = AutoButton("Yeni grup");
        listBar.Controls.AddRange(new Control[] { lblList, btnAdd, btnDel, btnGroup });
        new ToolTip().SetToolTip(btnAdd, "Grafikte açık sembolü seçili gruba ekle");
        new ToolTip().SetToolTip(btnDel, "Seçili sembolü listeden çıkar");
        btnAdd.Click += async (_, _) => await AddCurrentSymbolAsync();
        btnDel.Click += (_, _) => RemoveSelectedSymbol();
        btnGroup.Click += (_, _) => AddGroup();

        _grid.Columns.Add("sym", "Sembol");
        _grid.Columns.Add("last", "Son");
        _grid.Columns.Add("chg", "Değ");
        _grid.Columns.Add("pct", "Değ%");
        _grid.Columns[0].FillWeight = 34;
        for (int i = 1; i < 4; i++) _grid.Columns[i].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        foreach (DataGridViewColumn c in _grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
        _grid.CellClick += async (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not string sym) return;
            await OpenSymbolAsync(sym);
        };

        var detail = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10, 8, 6, 6) };
        detail.Controls.AddRange(new Control[] { _detSymbol, _detSub, _detPrice, _detChange, _detRange, _detVol });

        var listHost = new Panel { Dock = DockStyle.Fill };
        listHost.Controls.Add(_grid);
        listHost.Controls.Add(listBar);

        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        right.Panel1.Controls.Add(listHost);
        right.Panel2.Controls.Add(detail);

        var main = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        main.Panel1.Controls.Add(chartHost);
        main.Panel2.Controls.Add(right);

        Controls.Add(main);
        Controls.Add(top);

        Load += (_, _) =>
        {
            main.SplitterDistance = Math.Max(400, main.Width - 380);
            right.SplitterDistance = Math.Max(150, right.Height - 210);
        };
    }

    /// <summary>Yazıya göre boyutlanan düğme (yüksek DPI / büyük yazı tipinde kesilmez).</summary>
    internal static Button AutoButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(6, 2, 6, 2),
        Margin = new Padding(3)
    };

    private void HighlightInterval()
    {
        foreach (Button b in _intervalBar.Controls)
        {
            bool on = (string)b.Tag! == _settings.Interval;
            b.Font = new Font(Font, on ? FontStyle.Bold : FontStyle.Regular);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = on ? Color.FromArgb(37, 99, 235) : (Theme.IsDark ? Color.FromArgb(78, 82, 90) : SystemColors.ControlDark);
            b.FlatAppearance.BorderSize = on ? 2 : 1;
        }
    }

    private void OnThemeChanged()
    {
        HighlightInterval();
        RefreshTickerCells();
        Redraw();
    }

    // ================================================================= sembol / grafik verisi

    private TimeSpan Span => IntervalList.First(x => x.Name == _settings.Interval).Span;

    private async Task OpenSymbolAsync(string symbol)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        if (symbol.Length == 0) return;
        _txtSymbol.Text = symbol;
        if (symbol == _settings.Symbol && _closed.Count > 0) { UpdateDetail(); return; }
        _settings.Symbol = symbol;
        SelectRow(symbol);
        await LoadChartAsync();
    }

    private async Task LoadChartAsync()
    {
        int version = ++_loadVersion;
        string symbol = _settings.Symbol, interval = _settings.Interval;
        var span = Span;
        int bars = (int)_numBars.Value + IndicatorWarmup;
        _lblStatus.Text = $"{symbol} {interval} yükleniyor...";
        _lblStatus.ForeColor = Theme.Muted;
        try
        {
            var start = DateTime.UtcNow - TimeSpan.FromTicks(span.Ticks * bars);
            var history = await _repo.GetCandlesAsync(symbol, interval, start);
            if (version != _loadVersion) return;   // bu arada başka sembol seçildi
            if (history.Count == 0)
            {
                ShowError($"{symbol} için veri bulunamadı. Sembol adı doğru mu? (ör. BTCUSDT)");
                return;
            }
            _closed = history;
            _liveBar = null;
            _dataSymbol = symbol;
            _dataInterval = interval;
            _chkFollow.Checked = true;
            await PollChartAsync(force: true);
            UpdateDetail();
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) ShowError($"{symbol} yüklenemedi: {ex.Message}");
        }
    }

    /// <summary>Kapanan yeni mumları ve devam eden mumu çeker, grafiği yeniler.</summary>
    private async Task PollChartAsync(bool force = false)
    {
        if (_chartBusy && !force) return;
        if (_closed.Count == 0) return;
        // Başka bir sembol yüklenirken eski veriye yeni sembolün mumlarını karıştırma
        if (_dataSymbol != _settings.Symbol || _dataInterval != _settings.Interval) return;
        _chartBusy = true;
        int version = _loadVersion;
        try
        {
            var span = Span;
            var from = _closed[^1].OpenTime + span;
            string symbol = _dataSymbol, interval = _dataInterval;
            var fresh = await _live.GetSinceAsync(symbol, interval, span, from, CancellationToken.None);
            if (version != _loadVersion || symbol != _dataSymbol || interval != _dataInterval) return;

            var now = DateTime.UtcNow;
            fresh = fresh.Where(c => c.OpenTime > _closed[^1].OpenTime).OrderBy(c => c.OpenTime).ToList();
            _liveBar = null;
            for (int i = 0; i < fresh.Count; i++)
            {
                bool closed = i + 1 < fresh.Count || fresh[i].OpenTime + span <= now;
                if (closed) _closed.Add(fresh[i]);
                else _liveBar = fresh[i];
            }
            int keep = (int)_numBars.Maximum + IndicatorWarmup;
            if (_closed.Count > keep) _closed.RemoveRange(0, _closed.Count - keep);

            _lblStatus.Text = $"Güncellendi {DateTime.Now:HH:mm:ss}";
            _lblStatus.ForeColor = Theme.Muted;
            Redraw();
        }
        catch (Exception ex)
        {
            ShowError("Canlı veri alınamadı, tekrar denenecek: " + ex.Message);
        }
        finally { _chartBusy = false; }
    }

    private void ShowError(string msg)
    {
        _lblStatus.Text = msg;
        _lblStatus.ForeColor = Theme.Negative;
    }

    // ================================================================= çizim

    private void Redraw()
    {
        if (_closed.Count == 0) return;
        var candles = new List<Candle>(_closed);
        if (_liveBar != null) candles.Add(_liveBar);
        var span = Span;
        var xs = candles.Select(c => c.OpenTime.ToOADate()).ToArray();
        int view = (int)_numBars.Value;

        double? keepL = null, keepR = null;
        if (!_chkFollow.Checked && _plot.Plot.GetPlottables().Any())
        {
            var lim = _plot.Plot.Axes.GetLimits();
            keepL = lim.Left; keepR = lim.Right;
        }

        var (panels, legendMap) = BuildIndicatorPanels(candles, xs);
        var overlay = panels.FirstOrDefault(p => p.Key == "price");
        var subs = panels.Where(p => p.Key != "price").ToList();
        EnsureSubPlots(subs.Count);

        // ---- fiyat
        var pp = _plot.Plot;
        pp.Clear();
        pp.Add.Candlestick(candles.Select(c => new ScottPlot.OHLC(
            (double)c.Open, (double)c.High, (double)c.Low, (double)c.Close, c.OpenTime, span)).ToList());
        if (overlay != null)
        {
            foreach (var s in overlay.Lines) PlotSeries(pp, s, 1.6f);
            foreach (var h in overlay.HLines) PlotHLine(pp, h, xs[0], xs[^1]);
        }

        var last = candles[^1];
        bool up = last.Close >= last.Open;
        var lastLine = pp.Add.HorizontalLine((double)last.Close);
        lastLine.LinePattern = ScottPlot.LinePattern.Dotted;
        lastLine.LineWidth = 1;
        lastLine.Color = up ? WinColor : LossColor;
        lastLine.Text = FormatPrice(last.Close);
        lastLine.LabelBackgroundColor = up ? WinColor : LossColor;
        lastLine.LabelFontColor = ScottPlot.Colors.White;
        lastLine.ExcludeFromLegend = true;

        pp.Axes.DateTimeTicksBottom();
        pp.YLabel("Fiyat");
        LockLeftAxis(pp);
        pp.HideLegend();   // göstergeler sol üstteki listede

        // ---- alt paneller
        for (int i = 0; i < subs.Count; i++)
        {
            var sp = subs[i];
            var p = _subPlots[i].Plot;
            p.Clear();
            foreach (var s in sp.Lines) PlotSeries(p, s, 1.5f);
            foreach (var h in sp.HLines) PlotHLine(p, h, xs[0], xs[^1]);
            p.Axes.DateTimeTicksBottom();
            p.YLabel(sp.Title);
            LockLeftAxis(p);
            p.HideLegend();
        }

        // ---- başlık satırı (son mumun OHLC değerleri)
        decimal chg = last.Close - (candles.Count > 1 ? candles[^2].Close : last.Open);
        decimal chgPct = candles.Count > 1 && candles[^2].Close != 0 ? chg / candles[^2].Close * 100 : 0;
        _lblHeader.Text = $"{_settings.Symbol} · {_settings.Interval} · Binance     " +
                          $"A {FormatPrice(last.Open)}   Y {FormatPrice(last.High)}   D {FormatPrice(last.Low)}   K {FormatPrice(last.Close)}   " +
                          $"{(chg >= 0 ? "+" : "")}{FormatPrice(chg)} ({(chg >= 0 ? "+" : "")}{chgPct:0.00}%)" +
                          (_liveBar != null ? "   · son mum devam ediyor" : "");
        _lblHeader.ForeColor = chg >= 0 ? Theme.Positive : Theme.Negative;

        // ---- görünüm
        double barW = span.TotalDays;
        int i0 = Math.Max(0, candles.Count - view);
        double l = keepL ?? xs[i0] - barW, r = keepR ?? xs[^1] + 5 * barW;

        var all = AllPlots(subs.Count);
        Theme.StylePlots(all);
        UpdateLegends(all, panels, legendMap);
        _lastL = new double[all.Count];
        _lastR = new double[all.Count];
        for (int k = 0; k < all.Count; k++)
        {
            var (lo, hi) = k == 0 ? FitPrice(candles, xs, overlay, l, r) : FitPanel(subs[k - 1], l, r);
            all[k].Plot.Axes.SetLimits(l, r, lo, hi);
            all[k].Refresh();
            _lastL[k] = l; _lastR[k] = r;
        }
    }

    private List<ScottPlot.WinForms.FormsPlot> AllPlots(int subCount)
    {
        var all = new List<ScottPlot.WinForms.FormsPlot> { _plot };
        all.AddRange(_subPlots.Take(subCount));
        return all;
    }

    private void EnsureSubPlots(int count)
    {
        if (_subPlots.Count == count) return;
        _chartLayout.SuspendLayout();
        foreach (var old in _subPlots) { _chartLayout.Controls.Remove(old); old.Dispose(); }
        _subPlots.Clear();
        _chartLayout.RowStyles.Clear();
        _chartLayout.RowCount = 1 + count;
        _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < count; i++)
        {
            var fp = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, count == 1 ? 40 : 30));
            _chartLayout.Controls.Add(fp, 0, i + 1);
            _subPlots.Add(fp);
        }
        _chartLayout.ResumeLayout(true);
    }

    private static (double Lo, double Hi) FitPrice(List<Candle> c, double[] xs, ChartPanel? overlay, double l, double r)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        for (int i = LowerBound(xs, l); i < c.Count && xs[i] <= r; i++)
        {
            lo = Math.Min(lo, (double)c[i].Low);
            hi = Math.Max(hi, (double)c[i].High);
        }
        if (overlay != null)
            foreach (var s in overlay.Lines)
            {
                // Uzaktaki göstergeler (ör. düşük periyotlu Ichimoku bulutu) grafiği aşırı sıkıştırmasın
                double l2 = lo, h2 = hi;
                Extend(s.X, s.Y, l, r, ref l2, ref h2);
                double range = Math.Max(hi - lo, 1e-9);
                if (l2 >= lo - range && h2 <= hi + range) { lo = l2; hi = h2; }
            }
        return Pad(lo, hi);
    }

    private void SyncAxes()
    {
        var all = AllPlots(_subPlots.Count);
        if (_lastL.Length != all.Count) return;
        int src = -1;
        double l = 0, r = 0;
        for (int i = 0; i < all.Count; i++)
        {
            var lim = all[i].Plot.Axes.GetLimits();
            if (Math.Abs(lim.Left - _lastL[i]) > 1e-9 || Math.Abs(lim.Right - _lastR[i]) > 1e-9)
            {
                src = i; l = lim.Left; r = lim.Right;
                break;
            }
        }
        if (src < 0) return;
        if (_chkFollow.Checked) _chkFollow.Checked = false;   // kullanıcı kaydırdı: canlı takibi bırak
        for (int j = 0; j < all.Count; j++)
        {
            if (j != src) { all[j].Plot.Axes.SetLimitsX(l, r); all[j].Refresh(); }
            _lastL[j] = l; _lastR[j] = r;
        }
    }

    // ================================================================= göstergeler

    private void EditIndicators()
    {
        using var dlg = new IndicatorPickerForm(_settings.ChartIndicators);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _settings.ChartIndicators = dlg.Result;
        _settings.Save();
        Redraw();
    }

    private static ScottPlot.Color ColorOf(ChartIndicator ind, int output, int index)
    {
        if (output < ind.Colors.Count)
        {
            try { return ScottPlot.Color.FromHex(ind.Colors[output]); } catch { /* bozuk renk: varsayılan */ }
        }
        return DefaultColor(index * 3 + output);
    }

    /// <summary>Göstergeleri panellere dağıtır. Gizli göstergenin paneli de oluşturulur ki listeden tekrar açılabilsin.</summary>
    private (List<ChartPanel> Panels, Dictionary<string, List<ChartIndicator>> Legend) BuildIndicatorPanels(
        List<Candle> candles, double[] xs)
    {
        var panels = new Dictionary<string, ChartPanel>();
        var legend = new Dictionary<string, List<ChartIndicator>>();
        ChartPanel Get(string key)
        {
            if (!panels.TryGetValue(key, out var p)) panels[key] = p = CreatePanel(key);
            return p;
        }

        for (int idx = 0; idx < _settings.ChartIndicators.Count; idx++)
        {
            var ind = _settings.ChartIndicators[idx];
            var ops = ExpandForChart(ind.Op);
            string mainKey = PanelKey(ops[0].Kind, ops[0].Output) ?? "price";

            for (int k = 0; k < ops.Count; k++)
            {
                var o = ops[k];
                string key = PanelKey(o.Kind, o.Output) ?? "price";
                var panel = Get(key);
                if (!legend.TryGetValue(key, out var list)) legend[key] = list = new();
                if (!list.Contains(ind)) list.Add(ind);
                if (!ind.Visible) continue;

                var (sx, sy) = CleanSeries(xs, IndicatorLibrary.Compute(o, candles));
                if (sx.Length == 0) continue;
                panel.Lines.Add(new ChartSeries
                {
                    Name = o.Describe(), X = sx, Y = sy,
                    LineColor = ColorOf(ind, k, idx),
                    Width = ind.Width,
                    Dots = o.Kind == IndicatorKind.ParabolicSar
                });
            }

            if (ind.Visible)
            {
                var main = Get(mainKey);
                foreach (var level in MarketWatchSettings.GuideLevels(ind.Op.Kind))
                    if (!main.HLines.Contains(level)) main.HLines.Add(level);
            }
        }
        if (!panels.ContainsKey("price")) panels["price"] = CreatePanel("price");
        return (PanelOrder.Where(panels.ContainsKey).Select(k => panels[k]).ToList(), legend);
    }

    // ---- sol üstteki gösterge listesi (her panelde kendi göstergeleri)

    private readonly Dictionary<ScottPlot.WinForms.FormsPlot, (FlowLayoutPanel Panel, string Signature)> _legends = new();
    private readonly ToolTip _tips = new();

    private void UpdateLegends(List<ScottPlot.WinForms.FormsPlot> plots, List<ChartPanel> panels,
        Dictionary<string, List<ChartIndicator>> legendMap)
    {
        foreach (var dead in _legends.Keys.Where(k => k.IsDisposed || !plots.Contains(k)).ToList()) _legends.Remove(dead);

        for (int i = 0; i < plots.Count && i < panels.Count; i++)
        {
            var fp = plots[i];
            var items = legendMap.TryGetValue(panels[i].Key, out var l) ? l : new List<ChartIndicator>();
            string sig = string.Join("|", items.Select(x =>
                $"{_settings.ChartIndicators.IndexOf(x)}:{x.Op.Key()}:{x.Visible}:{x.Width}:{string.Join(",", x.Colors)}")) + "|" + Theme.IsDark;

            if (_legends.TryGetValue(fp, out var existing) && existing.Signature == sig) { PlaceLegend(fp, existing.Panel); continue; }
            if (existing.Panel != null) { fp.Controls.Remove(existing.Panel); existing.Panel.Dispose(); }

            var panel = BuildLegend(items);
            fp.Controls.Add(panel);
            panel.BringToFront();
            PlaceLegend(fp, panel);
            _legends[fp] = (panel, sig);
        }
    }

    private static void PlaceLegend(ScottPlot.WinForms.FormsPlot fp, Control legend)
    {
        int left = (int)(90 * fp.DisplayScale) + 6;   // sol eksen genişliği (LockLeftAxis) + boşluk
        legend.Location = new Point(left, 4);
    }

    private FlowLayoutPanel BuildLegend(List<ChartIndicator> items)
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(2), Tag = Theme.PlotLegendTag
        };
        foreach (var ind in items)
        {
            int idx = _settings.ChartIndicators.IndexOf(ind);
            var row = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                Margin = Padding.Empty, Tag = Theme.PlotLegendTag
            };
            var swatch = new Label
            {
                AutoSize = false, Size = new Size(12, 12), Margin = new Padding(3, 7, 4, 0),
                Tag = Theme.KeepColorTag, BackColor = ColorOf(ind, 0, idx).ToSDColor()
            };
            var name = new Label
            {
                AutoSize = true, Margin = new Padding(0, 5, 6, 0),
                Text = DisplayName(ind.Op) + (ind.Visible ? "" : "  (gizli)"),
                ForeColor = ind.Visible ? Theme.Text : Theme.Muted
            };
            var btnSettings = SmallButton("⚙", "Ayarlar: parametre, renk, kalınlık");
            var btnEye = SmallButton(ind.Visible ? "👁" : "◌", ind.Visible ? "Grafikten gizle" : "Grafikte göster");
            var btnRemove = SmallButton("✕", "Göstergeyi kaldır");

            btnSettings.Click += (_, _) => EditIndicatorStyle(ind);
            btnEye.Click += (_, _) => { ind.Visible = !ind.Visible; _settings.Save(); Redraw(); };
            btnRemove.Click += (_, _) => { _settings.ChartIndicators.Remove(ind); _settings.Save(); Redraw(); };

            row.Controls.AddRange(new Control[] { swatch, name, btnSettings, btnEye, btnRemove });
            panel.Controls.Add(row);
        }
        panel.Visible = items.Count > 0;
        return panel;
    }

    private Button SmallButton(string text, string tip)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = Padding.Empty, Margin = new Padding(0, 1, 1, 1), Tag = Theme.CompactButtonTag,
            Font = new Font("Segoe UI Symbol", 8.5F), Cursor = Cursors.Hand
        };
        _tips.SetToolTip(b, tip);
        return b;
    }

    private void EditIndicatorStyle(ChartIndicator ind)
    {
        int idx = _settings.ChartIndicators.IndexOf(ind);
        using var dlg = new IndicatorStyleForm(ind, idx);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _settings.Save();
        Redraw();
    }

    // ================================================================= izleme listesi

    private void RebuildWatchlist()
    {
        _grid.Rows.Clear();
        foreach (var g in _settings.Groups)
        {
            int hi = _grid.Rows.Add("▾ " + g.Name, "", "", "");
            var hr = _grid.Rows[hi];
            hr.Tag = g;   // grup satırı
            hr.DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
            hr.DefaultCellStyle.ForeColor = Theme.Muted;
            foreach (var s in g.Symbols)
            {
                int ri = _grid.Rows.Add(s, "", "", "");
                _grid.Rows[ri].Tag = s;
            }
        }
        RefreshTickerCells();
        SelectRow(_settings.Symbol);
    }

    private void SelectRow(string symbol)
    {
        _grid.ClearSelection();
        foreach (DataGridViewRow r in _grid.Rows)
            if (r.Tag is string s && s == symbol) { r.Selected = true; break; }
    }

    private async Task PollTickersAsync()
    {
        if (_tickerBusy) return;
        _tickerBusy = true;
        try
        {
            var symbols = _settings.Groups.SelectMany(g => g.Symbols).Append(_settings.Symbol).Distinct().ToList();
            var list = await _market.GetTickersAsync(symbols);
            foreach (var t in list) _tickers[t.Symbol] = t;
            RefreshTickerCells();
            UpdateDetail();
        }
        catch (Exception ex)
        {
            ShowError("İzleme listesi güncellenemedi: " + ex.Message);
        }
        finally { _tickerBusy = false; }
    }

    private void RefreshTickerCells()
    {
        foreach (DataGridViewRow r in _grid.Rows)
        {
            if (r.Tag is MarketWatchSettings.Group) { r.DefaultCellStyle.ForeColor = Theme.Muted; continue; }
            if (r.Tag is not string s || !_tickers.TryGetValue(s, out var t)) continue;
            r.Cells[1].Value = FormatPrice(t.LastPrice);
            r.Cells[2].Value = (t.PriceChange > 0 ? "+" : "") + FormatPrice(t.PriceChange);
            r.Cells[3].Value = $"{(t.PriceChangePercent > 0 ? "+" : "")}{t.PriceChangePercent:0.00}%";
            var color = t.PriceChange >= 0 ? Theme.Positive : Theme.Negative;
            r.Cells[2].Style.ForeColor = color;
            r.Cells[3].Style.ForeColor = color;
        }
    }

    private void UpdateDetail()
    {
        string s = _settings.Symbol;
        _detSymbol.Text = s;
        if (!_tickers.TryGetValue(s, out var t))
        {
            _detPrice.Text = _closed.Count > 0 ? FormatPrice((_liveBar ?? _closed[^1]).Close) : "-";
            _detChange.Text = "";
            _detRange.Text = "";
            _detVol.Text = "";
            return;
        }
        var color = t.PriceChange >= 0 ? Theme.Positive : Theme.Negative;
        _detPrice.Text = FormatPrice(t.LastPrice);
        _detChange.Text = $"{(t.PriceChange > 0 ? "+" : "")}{FormatPrice(t.PriceChange)}   {(t.PriceChangePercent > 0 ? "+" : "")}{t.PriceChangePercent:0.00}%  (24s)";
        _detChange.ForeColor = color;
        _detRange.Text = $"24s en yüksek: {FormatPrice(t.HighPrice)}    en düşük: {FormatPrice(t.LowPrice)}";
        _detVol.Text = $"24s hacim: {t.Volume.ToString("#,0.##", CultureInfo.CurrentCulture)}  (karşı varlık: {t.QuoteVolume.ToString("#,0", CultureInfo.CurrentCulture)})";
    }

    private MarketWatchSettings.Group SelectedGroup()
    {
        int idx = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Index : -1;
        for (int i = idx; i >= 0; i--)
            if (_grid.Rows[i].Tag is MarketWatchSettings.Group g) return g;
        if (_settings.Groups.Count == 0) _settings.Groups.Add(new MarketWatchSettings.Group { Name = "LİSTE" });
        return _settings.Groups[0];
    }

    private async Task AddCurrentSymbolAsync()
    {
        string sym = _settings.Symbol;
        var group = SelectedGroup();
        if (group.Symbols.Contains(sym)) { _lblStatus.Text = $"{sym} zaten '{group.Name}' grubunda."; return; }
        var t = await _market.GetTickerAsync(sym);
        if (t == null) { ShowError($"{sym} Binance'te bulunamadı."); return; }
        _tickers[sym] = t;
        group.Symbols.Add(sym);
        _settings.Save();
        RebuildWatchlist();
    }

    private void RemoveSelectedSymbol()
    {
        if (_grid.SelectedRows.Count == 0) return;
        var row = _grid.SelectedRows[0];
        if (row.Tag is MarketWatchSettings.Group g)
        {
            if (MessageBox.Show(this, $"'{g.Name}' grubu ve içindeki {g.Symbols.Count} sembol listeden çıkarılsın mı?",
                    "Grubu sil", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _settings.Groups.Remove(g);
        }
        else if (row.Tag is string s)
        {
            foreach (var grp in _settings.Groups) grp.Symbols.Remove(s);
        }
        _settings.Save();
        RebuildWatchlist();
    }

    private void AddGroup()
    {
        string? name = Prompt.Ask(this, "Yeni grup", "Grup adı:");
        if (string.IsNullOrWhiteSpace(name)) return;
        _settings.Groups.Add(new MarketWatchSettings.Group { Name = name.Trim().ToUpper(CultureInfo.CurrentCulture) });
        _settings.Save();
        RebuildWatchlist();
    }

    // ================================================================= yardımcılar

    /// <summary>Fiyatı büyüklüğüne göre okunur basamakla yazar (ör. 46.642,57 · 0,7790 · 0,00012231).</summary>
    public static string FormatPrice(decimal p)
    {
        decimal a = Math.Abs(p);
        string fmt = a >= 1000 ? "#,0.00" : a >= 1 ? "#,0.00##" : a >= 0.01m ? "0.0000##" : "0.00000###";
        return p.ToString(fmt, CultureInfo.CurrentCulture);
    }
}

/// <summary>Piyasa takibinde gösterilecek göstergeleri seçme penceresi.</summary>
public class IndicatorPickerForm : Form
{
    private readonly ListBox _list = new() { Width = 300, Height = 230, IntegralHeight = false };
    private readonly OperandEditor _editor = new("Gösterge");
    private readonly List<ChartIndicator> _items;

    public List<ChartIndicator> Result => _items;

    public IndicatorPickerForm(IEnumerable<ChartIndicator> current)
    {
        Text = "Göstergeler";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);
        _items = current.Select(IndicatorStyleForm.Copy).ToList();

        var btnAdd = MarketWatchForm.AutoButton("Ekle →");
        var btnDel = MarketWatchForm.AutoButton("Kaldır");
        var btnStyle = MarketWatchForm.AutoButton("Ayarlar...");
        var btnOk = MarketWatchForm.AutoButton("Tamam");
        var btnCancel = MarketWatchForm.AutoButton("İptal");
        btnOk.DialogResult = DialogResult.OK;
        btnCancel.DialogResult = DialogResult.Cancel;

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        left.Controls.Add(_editor);
        left.Controls.Add(btnAdd);
        left.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(290, 0), ForeColor = Theme.Muted,
            Text = "Çok çıktılı göstergelerin (Bollinger, MACD, Ichimoku, ADX...) tüm çizgileri birlikte çizilir."
        });

        var rightButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        rightButtons.Controls.Add(btnDel);
        rightButtons.Controls.Add(btnStyle);
        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        right.Controls.Add(new Label { Text = "Grafikteki göstergeler:", AutoSize = true });
        right.Controls.Add(_list);
        right.Controls.Add(rightButtons);

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.Add(left);
        row.Controls.Add(right);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.Add(btnOk);
        buttons.Controls.Add(btnCancel);
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.Add(row);
        root.Controls.Add(buttons);
        Controls.Add(root);
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        _editor.Value = Operand.WithDefaults(IndicatorKind.Ema);
        RefreshList();

        btnAdd.Click += (_, _) =>
        {
            var o = _editor.Value;
            if (o.Kind is IndicatorKind.Price or IndicatorKind.Constant) return;   // mum ve sabit grafikte anlamsız
            if (_items.Any(x => x.Op.Key() == o.Key())) return;
            _items.Add(IndicatorStyleForm.CreateWithDefaults(o, _items.Count));
            RefreshList();
            _list.SelectedIndex = _items.Count - 1;
        };
        btnDel.Click += (_, _) =>
        {
            if (_list.SelectedIndex < 0) return;
            int i = _list.SelectedIndex;
            _items.RemoveAt(i);
            RefreshList();
            if (_items.Count > 0) _list.SelectedIndex = Math.Min(i, _items.Count - 1);
        };
        void EditSelected()
        {
            if (_list.SelectedIndex < 0) return;
            int i = _list.SelectedIndex;
            using var dlg = new IndicatorStyleForm(_items[i], i);
            if (dlg.ShowDialog(this) == DialogResult.OK) { RefreshList(); _list.SelectedIndex = i; }
        }
        btnStyle.Click += (_, _) => EditSelected();
        _list.DoubleClick += (_, _) => EditSelected();
        Theme.Attach(this);
    }

    private void RefreshList()
    {
        _list.Items.Clear();
        foreach (var o in _items) _list.Items.Add(ChartKit.DisplayName(o.Op) + (o.Visible ? "" : "  (gizli)"));
    }
}

/// <summary>Bir göstergenin parametreleri, görünürlüğü, çizgi renkleri ve kalınlığı.</summary>
public class IndicatorStyleForm : Form
{
    private readonly ChartIndicator _target;
    private readonly int _index;
    private readonly OperandEditor _editor = new("Gösterge ve parametreler");
    private readonly CheckBox _visible = new() { Text = "Grafikte göster", AutoSize = true };
    private readonly NumericUpDown _width = new() { Minimum = 0.5m, Maximum = 8, Increment = 0.5m, DecimalPlaces = 1, Width = 70 };
    private readonly FlowLayoutPanel _colorRows = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly List<Color> _colors = new();

    public IndicatorStyleForm(ChartIndicator target, int index)
    {
        _target = target;
        _index = Math.Max(0, index);
        Text = "Gösterge ayarları";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);

        _editor.Value = target.Op;
        _visible.Checked = target.Visible;
        _width.Value = Math.Clamp((decimal)target.Width, _width.Minimum, _width.Maximum);
        _colors.AddRange(Enumerable.Range(0, 4).Select(k => ColorFor(target, k, _index)));

        var widthRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        widthRow.Controls.Add(new Label { Text = "Çizgi kalınlığı:", AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
        widthRow.Controls.Add(_width);

        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        right.Controls.Add(_visible);
        right.Controls.Add(widthRow);
        right.Controls.Add(new Label { Text = "Çizgi renkleri:", AutoSize = true, Margin = new Padding(3, 8, 3, 2) });
        right.Controls.Add(_colorRows);

        var btnOk = MarketWatchForm.AutoButton("Tamam");
        var btnCancel = MarketWatchForm.AutoButton("İptal");
        btnOk.DialogResult = DialogResult.OK;
        btnCancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.Add(btnOk);
        buttons.Controls.Add(btnCancel);

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.Add(_editor);
        row.Controls.Add(right);
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.Add(row);
        root.Controls.Add(buttons);
        Controls.Add(root);
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        BuildColorRows();
        // Gösterge türü değişince renk satırları yeni çıktılara göre yenilenir
        foreach (Control c in _editor.Controls)
            if (c is ComboBox cb) cb.SelectedIndexChanged += (_, _) => BuildColorRows();

        btnOk.Click += (_, _) => Apply();
        Theme.Attach(this);
    }

    private void BuildColorRows()
    {
        _colorRows.Controls.Clear();
        var ops = ChartKit.ExpandForChart(_editor.Value);
        for (int k = 0; k < ops.Count; k++)
        {
            int output = k;
            var info = IndicatorCatalog.Get(ops[k].Kind);
            string name = ops[k].Output < info.Outputs.Length ? info.Outputs[ops[k].Output] : info.Name;
            var swatch = new Button
            {
                Text = "", Width = 46, Height = 22, FlatStyle = FlatStyle.Flat,
                BackColor = _colors[output], Tag = Theme.KeepColorTag, Cursor = Cursors.Hand
            };
            swatch.Click += (_, _) =>
            {
                using var cd = new ColorDialog { Color = _colors[output], FullOpen = true };
                if (cd.ShowDialog(this) != DialogResult.OK) return;
                _colors[output] = cd.Color;
                swatch.BackColor = cd.Color;
            };
            var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            r.Controls.Add(swatch);
            r.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(4, 6, 3, 0) });
            _colorRows.Controls.Add(r);
        }
    }

    private void Apply()
    {
        var op = _editor.Value;
        _target.Op = op;
        _target.Visible = _visible.Checked;
        _target.Width = (float)_width.Value;
        int n = ChartKit.ExpandForChart(op).Count;
        _target.Colors = _colors.Take(n).Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}").ToList();
    }

    private static Color ColorFor(ChartIndicator ind, int output, int index)
    {
        if (output < ind.Colors.Count)
        {
            try { return ColorTranslator.FromHtml(ind.Colors[output]); } catch { }
        }
        return ChartKit.DefaultColor(index * 3 + output).ToSDColor();
    }

    /// <summary>Yeni gösterge: renkleri sabitlenir ki liste değişince renkler kaymasın.</summary>
    public static ChartIndicator CreateWithDefaults(Operand op, int index)
    {
        int n = ChartKit.ExpandForChart(op).Count;
        return new ChartIndicator
        {
            Op = op,
            Colors = Enumerable.Range(0, n).Select(k =>
            {
                var c = ChartKit.DefaultColor(index * 3 + k).ToSDColor();
                return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }).ToList()
        };
    }

    public static ChartIndicator Copy(ChartIndicator x) => new()
    {
        Op = Operand.Of(x.Op.Kind, x.Op.P1, x.Op.P2, x.Op.P3, x.Op.Output),
        Visible = x.Visible,
        Width = x.Width,
        Colors = x.Colors.ToList()
    };
}

/// <summary>Tek satırlık metin sorma penceresi.</summary>
public static class Prompt
{
    public static string? Ask(IWin32Window owner, string title, string label)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(320, 110), Font = new Font("Segoe UI", 9F)
        };
        var lbl = new Label { Text = label, Left = 12, Top = 12, AutoSize = true };
        var txt = new TextBox { Left = 12, Top = 36, Width = 296 };
        var ok = new Button { Text = "Tamam", Left = 132, Top = 72, Width = 85, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "İptal", Left = 223, Top = 72, Width = 85, DialogResult = DialogResult.Cancel };
        f.Controls.AddRange(new Control[] { lbl, txt, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        Theme.Attach(f);
        return f.ShowDialog(owner) == DialogResult.OK ? txt.Text : null;
    }
}
