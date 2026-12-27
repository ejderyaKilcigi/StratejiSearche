using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Çoklu coin taraması sekmesi: seçili strateji, üst çubuktaki ayarlarla (zaman dilimi, gün, kaldıraç, stop, hedef,
/// funding, yönler) birçok coinde test edilir ve sonuçlar sıralanır.
/// </summary>
public partial class Form1
{
    private ComboBox cmbMcSource = null!, cmbMcMetric = null!;
    private NumericUpDown numMcTop = null!, numMcMinTrades = null!;
    private TextBox txtMcSymbols = null!;
    private Button btnMc = null!, btnMcCancel = null!;
    private Label lblMcSummary = null!;
    private DataGridView gridMc = null!;
    private ScottPlot.WinForms.FormsPlot plotMc = null!;
    private CancellationTokenSource? _mcCts;
    private List<MultiCoinRow>? _mcLast;
    private readonly MarketDataService _mcMarket = new();

    private static readonly (string Name, MultiCoinMetric Metric)[] McMetrics =
    {
        ("Getiri", MultiCoinMetric.Return),
        ("Sharpe", MultiCoinMetric.Sharpe),
        ("Getiri / Maks. düşüş", MultiCoinMetric.ReturnOverDrawdown),
        ("Profit Factor", MultiCoinMetric.ProfitFactor),
        ("Al-Tut'a göre fark", MultiCoinMetric.ExcessReturn),
    };

    private TabPage BuildMultiCoinTab()
    {
        var page = new TabPage("Çoklu Coin");

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };
        cmbMcSource = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
        cmbMcSource.Items.AddRange(new object[] { "Hacme göre ilk N USDT çifti", "Piyasa Takibi izleme listem", "Elle yazdığım liste" });
        cmbMcSource.SelectedIndex = 0;
        numMcTop = new NumericUpDown { Minimum = 5, Maximum = 150, Value = 30, Width = 55 };
        txtMcSymbols = new TextBox { Width = 330, Text = "BTC ETH BNB SOL XRP DOGE ADA AVAX LINK DOT" };
        cmbMcMetric = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        cmbMcMetric.Items.AddRange(McMetrics.Select(m => (object)m.Name).ToArray());
        cmbMcMetric.SelectedIndex = 0;
        numMcMinTrades = new NumericUpDown { Minimum = 0, Maximum = 500, Value = 5, Width = 55 };
        btnMc = new Button { Text = "Taramayı Başlat", AutoSize = true, Height = 30 };
        btnMcCancel = new Button { Text = "İptal", AutoSize = true, Height = 30, Enabled = false };

        Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(8, 8, 3, 0) };
        var lblTop = L("N:");
        var lblList = L("Coinler:");
        top.Controls.Add(L("Coin listesi:"));
        top.Controls.Add(cmbMcSource);
        top.Controls.Add(lblTop);
        top.Controls.Add(numMcTop);
        top.Controls.Add(lblList);
        top.Controls.Add(txtMcSymbols);
        top.Controls.Add(L("Sıralama:"));
        top.Controls.Add(cmbMcMetric);
        top.Controls.Add(L("En az işlem:"));
        top.Controls.Add(numMcMinTrades);
        top.Controls.Add(btnMc);
        top.Controls.Add(btnMcCancel);

        void SourceChanged()
        {
            bool topN = cmbMcSource.SelectedIndex == 0, manual = cmbMcSource.SelectedIndex == 2;
            lblTop.Visible = numMcTop.Visible = topN;
            lblList.Visible = txtMcSymbols.Visible = manual;
        }
        cmbMcSource.SelectedIndexChanged += (_, _) => SourceChanged();
        SourceChanged();

        var info = new Label
        {
            AutoSize = true, Padding = new Padding(6, 2, 6, 4),
            Text = "Seçili strateji, üstteki zaman dilimi, gün sayısı, kaldıraç, stop, hedef, funding ve yön ayarlarıyla her coinde ayrı ayrı test edilir.\n" +
                   "Elle listede 'BTC' yazman yeterli (USDT eklenir). İlk taramada veriler indirilir, sonrakiler önbellekten hızlı gelir. " +
                   "Bir satıra çift tıklarsan o coin normal backtest olarak açılır."
        };
        lblMcSummary = new Label { AutoSize = true, Padding = new Padding(6, 4, 6, 4), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold) };

        gridMc = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false
        };
        foreach (var (h, w, numeric) in new[]
                 {
                     ("#", 4f, true), ("Sembol", 10f, false), ("Mum", 6f, true), ("İşlem", 6f, true), ("Getiri %", 8f, true),
                     ("Al-Tut %", 8f, true), ("Fark %", 8f, true), ("MaxDD %", 7f, true), ("Kazanma %", 7f, true),
                     ("PF", 6f, true), ("Sharpe", 6f, true), ("Likidasyon", 6f, true), ("Funding", 7f, true), ("Not", 16f, false)
                 })
        {
            var col = new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.Automatic };
            if (numeric)
            {
                col.ValueType = typeof(double);
                col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            gridMc.Columns.Add(col);
        }
        // başlıklar dar pencerede ve yüksek ekran ölçeğinde de kesilmesin
        gridMc.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        void FitHeaders()
        {
            foreach (DataGridViewColumn c in gridMc.Columns)
                c.MinimumWidth = TextRenderer.MeasureText(c.HeaderText, gridMc.Font).Width + gridMc.Font.Height / 2;
        }
        gridMc.HandleCreated += (_, _) => FitHeaders();
        gridMc.FontChanged += (_, _) => FitHeaders();
        gridMc.Columns[2].DefaultCellStyle.Format = "N0";
        gridMc.Columns[3].DefaultCellStyle.Format = "N0";
        for (int i = 4; i <= 8; i++) gridMc.Columns[i].DefaultCellStyle.Format = "N2";
        gridMc.Columns[9].DefaultCellStyle.Format = "N2";
        gridMc.Columns[10].DefaultCellStyle.Format = "N2";
        gridMc.Columns[12].DefaultCellStyle.Format = "N2";
        gridMc.Columns[4].DefaultCellStyle.BackColor = Theme.ColumnHighlight;
        gridMc.CellFormatting += GridMc_CellFormatting;
        gridMc.CellDoubleClick += GridMc_CellDoubleClick;

        plotMc = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(gridMc);
        split.Panel2.Controls.Add(plotMc);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(info, 0, 1);
        layout.Controls.Add(lblMcSummary, 0, 2);
        layout.Controls.Add(split, 0, 3);
        page.Controls.Add(layout);

        page.HandleCreated += (_, _) => { try { split.SplitterDistance = (int)(split.Width * 0.62); } catch { } };
        btnMc.Click += BtnMc_Click;
        btnMcCancel.Click += (_, _) => _mcCts?.Cancel();
        Action redraw = () => { if (_mcLast != null) DrawMcChart(); };
        Theme.Changed += redraw;
        FormClosed += (_, _) => { _mcCts?.Cancel(); Theme.Changed -= redraw; };
        return page;
    }

    private MultiCoinMetric McMetric => McMetrics[Math.Max(0, cmbMcMetric.SelectedIndex)].Metric;

    private async Task<List<string>> McSymbolsAsync(CancellationToken ct)
    {
        switch (cmbMcSource.SelectedIndex)
        {
            case 0:
                lblStatus.Text = "En yüksek hacimli coinler alınıyor...";
                var all = await _mcMarket.GetAllTickersAsync(ct);
                return MultiCoinScan.TopByVolume(all, (int)numMcTop.Value);
            case 1:
                var ws = MarketWatchSettings.Load();
                return ws.Groups.SelectMany(g => g.Symbols).Select(s => s.Trim().ToUpperInvariant())
                    .Where(s => s.Length > 0)
                    .Where(s => AssetCatalog.Classify(s) == AssetSource.Binance)   // hisse / hakimiyet sembolleri taranmaz
                    .Distinct().ToList();
            default:
                return MultiCoinScan.ParseSymbols(txtMcSymbols.Text);
        }
    }

    private async void BtnMc_Click(object? sender, EventArgs e)
    {
        if (cmbStrategy.SelectedItem is not StrategyDefinition def) { MessageBox.Show("Önce bir strateji seç."); return; }

        btnMc.Enabled = false;
        btnMcCancel.Enabled = true;
        _mcCts = new CancellationTokenSource();
        var ct = _mcCts.Token;
        try
        {
            var symbols = await McSymbolsAsync(ct);
            if (symbols.Count == 0) { MessageBox.Show("Taranacak coin yok. Listeyi kontrol et."); return; }
            if (symbols.Count > 150) symbols = symbols.Take(150).ToList();

            string interval = (string)cmbInterval.SelectedItem!;
            var (_, perYear) = Intervals[interval];
            int days = (int)numDays.Value;
            var from = DateTime.UtcNow.AddDays(-days);
            var settings = ReadSettings(perYear);
            string strategyName = def.Name;

            gridMc.Rows.Clear();
            lblMcSummary.Text = "";
            _op.Begin(symbols.Count);
            var progress = new Progress<(int Done, int Total, string Symbol)>(p =>
                lblStatus.Text = p.Symbol.Length > 0
                    ? $"Çoklu coin: {p.Done}/{p.Total} tamam, {p.Symbol} verisi alınıyor..." + _op.Report(p.Done)
                    : $"Çoklu coin: {p.Total} coin tamamlandı.");

            var rows = await MultiCoinScan.RunAsync(def, symbols,
                (sym, token) => _repo.GetCandlesAsync(sym, interval, from, null, token),
                settings, from, progress, ct);

            _mcLast = MultiCoinScan.Rank(rows, McMetric, (int)numMcMinTrades.Value);
            ShowMc(strategyName, interval, days, settings);
            lblStatus.Text = $"Çoklu coin taraması tamamlandı ({symbols.Count} coin).";
        }
        catch (OperationCanceledException) { lblStatus.Text = "Çoklu coin taraması iptal edildi."; }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(ex.Message); }
        finally
        {
            _op.End();
            btnMc.Enabled = true;
            btnMcCancel.Enabled = false;
            _mcCts?.Dispose();
            _mcCts = null;
        }
    }

    private void ShowMc(string strategy, string interval, int days, BacktestSettings settings)
    {
        if (_mcLast == null) return;
        int minTrades = (int)numMcMinTrades.Value;
        gridMc.Rows.Clear();
        int rank = 0;
        foreach (var r in _mcLast)
        {
            string note = !r.Ok ? r.Error! :
                string.Join(", ", new[]
                {
                    r.Trades < minTrades ? "az işlem" : null,
                    r.ShortHistory ? $"geçmiş {r.From:yyyy-MM-dd}'den" : null,
                    r.Liquidations > 0 ? "likidasyon var" : null
                }.Where(x => x != null));
            int i = r.Ok
                ? gridMc.Rows.Add((double)++rank, r.Symbol, (double)r.Bars, (double)r.Trades, r.ReturnPct, r.BuyHoldPct, r.ExcessPct,
                    r.MaxDrawdownPct, r.WinRatePct, Math.Min(r.ProfitFactor, (double)BacktestEngine.ProfitFactorCap), r.Sharpe,
                    (double)r.Liquidations, r.Funding, note)
                : gridMc.Rows.Add(null, r.Symbol, (double)r.Bars, null, null, null, null, null, null, null, null, null, null, note);
            var row = gridMc.Rows[i];
            row.Tag = r;
            if (!r.Ok || r.Trades < minTrades) row.DefaultCellStyle.ForeColor = Theme.Muted;
        }

        var s = MultiCoinScan.Summarize(_mcLast);
        var best = _mcLast.FirstOrDefault(r => r.Ok && r.Trades >= minTrades);
        var inv = CultureInfo.CurrentCulture;
        lblMcSummary.Text =
            $"{strategy} | {interval} | {days} gün | {settings.Leverage}x | {s.Tested} coin test edildi" +
            (s.Failed > 0 ? $" ({s.Failed} coin atlandı)" : "") + "\n" +
            $"Kârlı: {s.Profitable}/{s.Tested} | Al-Tut'u geçen: {s.BeatBuyHold}/{s.Tested} | " +
            $"Medyan getiri: %{s.MedianReturn.ToString("0.0", inv)} | Ortalama getiri: %{s.AverageReturn.ToString("0.0", inv)} | " +
            $"Medyan MaxDD: %{s.MedianDrawdown.ToString("0.0", inv)}" +
            (best != null ? $" | En iyi: {best.Symbol} (%{best.ReturnPct.ToString("0.0", inv)})" : "");
        DrawMcChart();
    }

    private void GridMc_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Value is not double v) return;
        if (e.ColumnIndex is 4 or 6)
            e.CellStyle!.ForeColor = v >= 0 ? Theme.Positive : Theme.Negative;
        else if (e.ColumnIndex == 9 && v >= (double)BacktestEngine.ProfitFactorCap)
        {
            e.Value = "∞";
            e.FormattingApplied = true;
        }
    }

    private void DrawMcChart()
    {
        if (_mcLast == null) return;
        var plot = plotMc.Plot;
        plot.Clear();
        var rows = _mcLast.Where(r => r.Ok).Take(40).ToList();
        var bars = new List<ScottPlot.Bar>();
        var ticks = new List<ScottPlot.Tick>();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            double y = rows.Count - i;   // en iyi üstte
            bars.Add(new ScottPlot.Bar
            {
                Position = y, Value = r.ReturnPct, Orientation = ScottPlot.Orientation.Horizontal,
                FillColor = r.ReturnPct >= 0 ? ScottPlot.Color.FromHex("#26A69A") : ScottPlot.Color.FromHex("#EF5350"),
                LineWidth = 0, Size = 0.7
            });
            ticks.Add(new ScottPlot.Tick(y, r.Symbol.EndsWith("USDT") ? r.Symbol[..^4] : r.Symbol));
        }
        if (bars.Count > 0)
        {
            plot.Add.Bars(bars);
            // al-tut getirisi işaretleri
            var hold = plot.Add.Scatter(rows.Select(r => r.BuyHoldPct).ToArray(),
                rows.Select((_, i) => (double)(rows.Count - i)).ToArray());
            hold.LineWidth = 0;
            hold.MarkerShape = ScottPlot.MarkerShape.OpenCircle;
            hold.MarkerSize = 7;
            hold.Color = ScottPlot.Colors.Gray;
            hold.LegendText = "Al-Tut";
            var zero = plot.Add.VerticalLine(0);
            zero.Color = ScottPlot.Colors.Gray.WithAlpha(150);
            zero.LineWidth = 1;
            plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks.ToArray());
            plot.Axes.Left.MajorTickStyle.Length = 0;
            plot.ShowLegend(ScottPlot.Alignment.LowerRight);
        }
        plot.Title(rows.Count < _mcLast.Count(r => r.Ok) ? "Getiri % (ilk 40, gri ○ = al-tut)" : "Getiri % (gri ○ = al-tut)");
        Theme.StylePlot(plot);
        plot.Axes.AutoScale();
        plotMc.Refresh();
    }

    private void GridMc_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || gridMc.Rows[e.RowIndex].Tag is not MultiCoinRow r || !r.Ok) return;
        SetSymbol(r.Symbol);
        // "Backtest > Fiyat ve İşlemler" sekmesine geç ve normal backtesti çalıştır
        ShowBacktestPage(_tabPrice);
        BtnRun_Click(this, EventArgs.Empty);
    }
}
