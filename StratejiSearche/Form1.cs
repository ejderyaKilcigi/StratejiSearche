using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

public partial class Form1 : Form
{
    private static readonly Dictionary<string, (TimeSpan Span, double PerYear)> Intervals = new()
    {
        ["15m"] = (TimeSpan.FromMinutes(15), 35040),
        ["30m"] = (TimeSpan.FromMinutes(30), 17520),
        ["1h"] = (TimeSpan.FromHours(1), 8760),
        ["4h"] = (TimeSpan.FromHours(4), 2190),
        ["1d"] = (TimeSpan.FromDays(1), 365),
    };

    private readonly CandleRepository _repo = new(new BinanceDataService());

    private ComboBox cmbSymbol = null!, cmbInterval = null!, cmbStrategy = null!;
    private NumericUpDown numDays = null!, numLev = null!, numSl = null!, numTp = null!, numFunding = null!;
    private Label lblSummary = null!, lblStatus = null!;
    private CheckBox chkLong = null!, chkShort = null!;
    private Button btnRun = null!, btnEditor = null!;
    private ScottPlot.WinForms.FormsPlot plotPrice = null!, plotEquity = null!;
    private DataGridView gridTrades = null!;

    public Form1()
    {
        InitializeComponent();
        Theme.Load();
        BuildUi();
        Theme.Attach(this);
        LoadStrategies(null);
    }

    // ---------------------------------------------------------------- UI kurulumu

    private void BuildUi()
    {
        Font = new Font("Segoe UI", 9F);

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(8, 8, 8, 0)
        };

        cmbSymbol = Combo(new[] { "BTCUSDT", "ETHUSDT", "BNBUSDT", "SOLUSDT", "XRPUSDT" }, 100);
        cmbInterval = Combo(new[] { "15m", "30m", "1h", "4h", "1d" }, 60);
        cmbInterval.SelectedIndex = 2;
        numDays = Num(7, 2000, 365, 0, 70);
        cmbStrategy = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, DisplayMember = "Name" };
        numLev = Num(1, 10, 1, 0, 60);
        numSl = Num(0, 50, 3, 1, 60);
        numTp = Num(0, 100, 0, 1, 60);
        numFunding = Num(-1, 1, 0.01m, 3, 65);   // %/8 saat; 0 = funding yok (spot gibi)
        numFunding.Increment = 0.005m;

        chkLong = new CheckBox { Text = "Long", Checked = true, AutoSize = true };
        chkShort = new CheckBox { Text = "Short", Checked = true, AutoSize = true };
        var dirPanel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        dirPanel.Controls.Add(chkLong);
        dirPanel.Controls.Add(chkShort);

        btnEditor = new Button { Text = "Strateji Editörü", Width = 130, Height = 30 };
        btnEditor.Click += BtnEditor_Click;
        btnRun = new Button { Text = "Testi Çalıştır", Width = 130, Height = 30 };
        btnRun.Click += BtnRun_Click;
        var btnMarket = new Button { Text = "Piyasa Takibi", Width = 120, Height = 30 };
        btnMarket.Click += (_, _) => MarketWatchForm.ShowSingle(this);
        var chkDark = new CheckBox { Text = "Karanlık mod", AutoSize = true, Checked = Theme.IsDark, Margin = new Padding(3, 8, 3, 0) };
        chkDark.CheckedChanged += (_, _) => Theme.SetDark(chkDark.Checked);

        AddField(top, "Sembol", cmbSymbol);
        AddField(top, "Zaman dilimi", cmbInterval);
        AddField(top, "Gün sayısı", numDays);
        AddField(top, "Strateji", cmbStrategy);
        AddField(top, " ", btnEditor);
        AddField(top, "Kaldıraç (x)", numLev);
        AddField(top, "Stop-loss (%)", numSl);
        AddField(top, "Take-profit (%)", numTp);
        AddField(top, "Funding (%/8s)", numFunding);
        AddField(top, "Yönler", dirPanel);
        AddField(top, " ", btnRun);
        AddField(top, " ", btnMarket);
        AddField(top, " ", chkDark);

        // Özet ve durum satırları alt alta dizilir; özet birden çok satır olduğunda durum yazısının üstüne binmez
        var summaryPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10, 6, 10, 6)
        };
        lblSummary = new Label { AutoSize = true, Font = new Font("Segoe UI", 10F, FontStyle.Bold), Text = "Strateji seçip 'Testi Çalıştır'a bas." };
        lblStatus = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 2, 3, 0) };
        summaryPanel.Controls.Add(lblSummary);
        summaryPanel.Controls.Add(lblStatus);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var tabPrice = new TabPage("Fiyat ve İşlemler");
        var tabEquity = new TabPage("Sermaye Eğrisi");
        var tabTrades = new TabPage("İşlem Listesi");

        plotPrice = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        plotEquity = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        gridTrades = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };

        tabPrice.Controls.Add(plotPrice);
        tabEquity.Controls.Add(plotEquity);
        tabTrades.Controls.Add(gridTrades);
        tabs.TabPages.Add(tabPrice);
        tabs.TabPages.Add(tabEquity);
        tabs.TabPages.Add(tabTrades);
        tabs.TabPages.Add(BuildSweepTab());
        tabs.TabPages.Add(BuildWalkForwardTab());
        tabs.TabPages.Add(BuildMultiCoinTab());
        tabs.TabPages.Add(BuildBotsTab());
        tabs.TabPages.Add(BuildStressTab());
        tabs.TabPages.Add(BuildPaperTab());

        // Sıra önemli: Fill önce, Top olanlar sonra eklenir
        Controls.Add(tabs);
        Controls.Add(summaryPanel);
        Controls.Add(top);
    }

    private static ComboBox Combo(string[] items, int width)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }

    private static NumericUpDown Num(decimal min, decimal max, decimal value, int decimals, int width) =>
        new() { Minimum = min, Maximum = max, Value = value, DecimalPlaces = decimals, Width = width };

    private static Label AddField(FlowLayoutPanel parent, string caption, Control control)
    {
        var box = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(4, 0, 8, 4)
        };
        var lbl = new Label { Text = caption, AutoSize = true, Margin = new Padding(3, 0, 0, 2) };
        box.Controls.Add(lbl);
        box.Controls.Add(control);
        parent.Controls.Add(box);
        return lbl;
    }

    // ---------------------------------------------------------------- Stratejiler

    private void LoadStrategies(string? select)
    {
        StrategyStore.EnsureSamples();
        var list = StrategyStore.LoadAll();

        cmbStrategy.Items.Clear();
        foreach (var s in list) cmbStrategy.Items.Add(s);

        int idx = select == null ? -1 : list.FindIndex(s => s.Name == select);
        if (list.Count > 0) cmbStrategy.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void BtnEditor_Click(object? sender, EventArgs e)
    {
        string? current = (cmbStrategy.SelectedItem as StrategyDefinition)?.Name;
        using var dlg = new StrategyEditorForm(current);
        dlg.ShowDialog(this);
        LoadStrategies(dlg.SelectedName ?? current);
    }

    // ---------------------------------------------------------------- Testi çalıştır

    private async void BtnRun_Click(object? sender, EventArgs e)
    {
        if (cmbStrategy.SelectedItem is not StrategyDefinition def)
        {
            MessageBox.Show("Önce bir strateji seç. 'Strateji Editörü' ile yeni strateji oluşturabilirsin.");
            return;
        }

        btnRun.Enabled = false;
        try
        {
            string symbol = (string)cmbSymbol.SelectedItem!;
            string interval = (string)cmbInterval.SelectedItem!;
            int days = (int)numDays.Value;
            var (span, perYear) = Intervals[interval];

            var progress = new Progress<string>(msg => lblStatus.Text = msg);
            var candles = await _repo.GetCandlesAsync(
                symbol, interval, DateTime.UtcNow.AddDays(-days), progress);

            if (candles.Count < 200)
            {
                MessageBox.Show("Yeterli veri yok. Gün sayısını artır ya da zaman dilimini küçült.");
                return;
            }

            IStrategy strategy = new RuleBasedStrategy(def);

            var settings = ReadSettings(perYear).ForStrategy(def);   // stratejinin iz süren stopu dahil

            lblStatus.Text = "Backtest çalışıyor...";
            var data = candles;
            var result = await Task.Run(() =>
                new BacktestEngine().Run(data, strategy.GenerateTargets(data), settings));

            ShowResults(symbol, interval, span, candles, strategy, settings, result);
            SetStressContext(candles, strategy, settings, cmbStrategy.Text);
            lblStatus.Text = $"Hazır. Veri: {candles[0].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd} (UTC)";
        }
        catch (Exception ex)
        {
            lblStatus.Text = "Hata: " + ex.Message;
        }
        finally
        {
            btnRun.Enabled = true;
        }
    }

    /// <summary>Üst çubuktaki kaldıraç, stop, hedef, funding ve yön ayarlarını okur.</summary>
    private BacktestSettings ReadSettings(double perYear) => new()
    {
        Leverage = numLev.Value,
        StopLossPct = numSl.Value / 100m,
        TakeProfitPct = numTp.Value / 100m,
        AllowLong = chkLong.Checked,
        AllowShort = chkShort.Checked,
        FundingRatePer8h = numFunding.Value / 100m,
        PeriodsPerYear = perYear
    };

    // ---------------------------------------------------------------- Sonuçları göster

    private void ShowResults(string symbol, string interval, TimeSpan span, List<Candle> candles,
        IStrategy strategy, BacktestSettings settings, BacktestResult result)
    {
        decimal firstClose = candles[0].Close;
        decimal holdReturn = (candles[^1].Close / firstClose - 1) * 100;

        lblSummary.Text =
            $"{strategy.Name} | {symbol} {interval} | {candles.Count} mum | {settings.Leverage}x kaldıraç\n" +
            $"İşlem: {result.Trades.Count} | Getiri: %{result.TotalReturnPct:F1} | Al-Tut: %{holdReturn:F1} | " +
            $"MaxDD: %{result.MaxDrawdownPct:F1} | Kazanma: %{result.WinRatePct:F1} | " +
            $"PF: {FormatPf(result.ProfitFactor)} | Sharpe: {result.Sharpe:F2} | Likidasyon: {result.Liquidations} | " +
            $"Funding: {-result.Trades.Sum(t => t.Funding):F2}";

        // --- Fiyat grafiği + işlem işaretleri
        var ohlcs = candles.Select(c => new ScottPlot.OHLC(
            (double)c.Open, (double)c.High, (double)c.Low, (double)c.Close,
            c.OpenTime, span)).ToList();

        var pp = plotPrice.Plot;
        pp.Clear();
        DrawPriceChart(symbol, interval, span, candles, result);
        AddMarkers(pp, result.Trades.Where(t => t.Direction == 1).Select(t => (t.EntryTime, t.EntryPrice)),
            ScottPlot.MarkerShape.FilledTriangleUp, ScottPlot.Colors.Green, 11);
        AddMarkers(pp, result.Trades.Where(t => t.Direction == -1).Select(t => (t.EntryTime, t.EntryPrice)),
            ScottPlot.MarkerShape.FilledTriangleDown, ScottPlot.Colors.Red, 11);
        AddMarkers(pp, result.Trades.Select(t => (t.ExitTime, t.ExitPrice)),
            ScottPlot.MarkerShape.FilledDiamond, ScottPlot.Colors.Orange, 7);
        pp.Axes.DateTimeTicksBottom();
        Theme.StylePlot(pp);
        pp.Title($"{symbol} {interval}  (yeşil ▲ long giriş, kırmızı ▼ short giriş, turuncu ◆ çıkış)");
        pp.Axes.AutoScale();
        plotPrice.Refresh();

        // --- Sermaye eğrisi (al-tut ile karşılaştırma, al-tut 1x)
        var xs = candles.Select(c => c.OpenTime.ToOADate()).ToArray();
        var eq = result.EquityCurve.Select(v => (double)v).ToArray();
        var hold = candles.Select(c => (double)(c.Close / firstClose * settings.InitialCapital)).ToArray();

        var pe = plotEquity.Plot;
        pe.Clear();
        var s1 = pe.Add.Scatter(xs, eq);
        s1.LegendText = "Strateji";
        s1.MarkerSize = 0;
        s1.LineWidth = 2;
        var s2 = pe.Add.Scatter(xs, hold);
        s2.LegendText = "Al-Tut (1x)";
        s2.MarkerSize = 0;
        s2.Color = ScottPlot.Colors.Gray;
        pe.ShowLegend();
        pe.Axes.DateTimeTicksBottom();
        pe.Title("Sermaye eğrisi");
        Theme.StylePlot(pe);
        pe.Axes.AutoScale();
        plotEquity.Refresh();

        // --- İşlem listesi
        gridTrades.DataSource = result.Trades.Select(t => new
        {
            Giriş = t.EntryTime,
            Çıkış = t.ExitTime,
            Yön = t.Direction == 1 ? "Long" : "Short",
            GirişFiyatı = Math.Round(t.EntryPrice, 2),
            ÇıkışFiyatı = Math.Round(t.ExitPrice, 2),
            Kâr = Math.Round(t.Pnl, 2),
            Funding = Math.Round(-t.Funding, 2),
            Sebep = t.ExitReason
        }).ToList();
    }

    private static string FormatPf(decimal pf) =>
        pf >= BacktestEngine.ProfitFactorCap ? "∞" : pf.ToString("F2");

    private static void AddMarkers(ScottPlot.Plot plot, IEnumerable<(DateTime Time, decimal Price)> points,
        ScottPlot.MarkerShape shape, ScottPlot.Color color, float size)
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
    }
}