using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

public partial class Form1 : Form
{
    private static readonly Dictionary<string, (TimeSpan Span, double PerYear)> Intervals = new()
    {
        ["5m"] = (TimeSpan.FromMinutes(5), 105120),
        ["15m"] = (TimeSpan.FromMinutes(15), 35040),
        ["30m"] = (TimeSpan.FromMinutes(30), 17520),
        ["1h"] = (TimeSpan.FromHours(1), 8760),
        ["4h"] = (TimeSpan.FromHours(4), 2190),
        ["1d"] = (TimeSpan.FromDays(1), 365),
    };

    private readonly CandleRepository _repo = new(new BinanceDataService());
    private readonly AssetDataService _assets = new();

    private ComboBox cmbSymbol = null!, cmbInterval = null!, cmbStrategy = null!;
    private NumericUpDown numDays = null!, numLev = null!, numSl = null!, numTp = null!, numFunding = null!, numFee = null!, numSlip = null!;
    private Label lblSummary = null!, lblStatus = null!, lblAudit = null!;
    private readonly ToolTip _auditTip = new() { AutoPopDelay = 30_000 };
    private CheckBox chkLong = null!, chkShort = null!;
    private Button btnRun = null!, btnEditor = null!;
    private ScottPlot.WinForms.FormsPlot plotPrice = null!, plotEquity = null!;
    private DataGridView gridTrades = null!;

    // ana sekmeler: Backtest / Optimizasyon / Botlar / Paper-Canlı
    private TabControl _mainTabs = null!, _backtestTabs = null!, _optTabs = null!;
    private TabPage _tabPrice = null!;
    // sonuç kartları ve uzun işlemler için ilerleme çubuğu
    private FlowLayoutPanel _cards = null!;
    private StatCard cardRet = null!, cardHold = null!, cardDd = null!, cardWin = null!, cardPf = null!,
        cardSharpe = null!, cardTrades = null!, cardLiq = null!, cardFunding = null!;
    private ProgressBar progOp = null!;
    private OpProgress _op = null!;

    public Form1()
    {
        InitializeComponent();
        Theme.Load();
        BuildUi();
        Theme.Attach(this);
        LoadStrategies(null);
        RestoreLabSettings();
        EnhanceGrids(this);
        Shown += async (_, _) => await LoadSymbolSuggestionsAsync();
    }

    // ---------------------------------------------------------------- UI kurulumu

    private void BuildUi()
    {
        Font = new Font("Segoe UI", 9F);
        KeyPreview = true;

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(8, 8, 8, 0)
        };

        cmbSymbol = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDown, Width = 120,
            AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.CustomSource
        };
        cmbSymbol.Items.AddRange(DefaultSymbols());
        cmbSymbol.SelectedIndex = 0;
        cmbSymbol.Leave += (_, _) => NormalizeSymbolBox();
        cmbSymbol.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { NormalizeSymbolBox(); e.SuppressKeyPress = true; } };
        var tips = new ToolTip();
        tips.SetToolTip(cmbSymbol, "Kripto çifti (BTCUSDT; 'AVAX' yazarsan USDT eklenir), hisse (ASELS.IS, AAPL), endeks (^XU100) ya da hakimiyet (BTC.D).");
        cmbInterval = Combo(new[] { "5m", "15m", "30m", "1h", "4h", "1d" }, 72);
        cmbInterval.SelectedItem = "1h";
        numDays = Num(7, 2000, 365, 0, 70);
        cmbStrategy = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290, DisplayMember = "Name" };
        numLev = Num(1, 10, 1, 0, 60);
        numSl = Num(0, 50, 3, 1, 60);
        numTp = Num(0, 100, 0, 1, 60);
        numFunding = Num(-1, 1, 0.01m, 3, 80);   // %/8 saat; 0 = funding yok (spot gibi)
        numFunding.Increment = 0.005m;
        numFee = Num(0, 1, 0.05m, 3, 80);         // %/yön; Binance USDT-M vadeli standart taker %0,05, spot %0,1
        numFee.Increment = 0.005m;
        numSlip = Num(0, 1, 0.02m, 3, 80);
        numSlip.Increment = 0.005m;

        chkLong = new CheckBox { Text = "Long", Checked = true, AutoSize = true };
        chkShort = new CheckBox { Text = "Short", Checked = true, AutoSize = true };
        var dirPanel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        dirPanel.Controls.Add(chkLong);
        dirPanel.Controls.Add(chkShort);

        btnEditor = MarketWatchForm.AutoButton("✎ Editör");
        btnEditor.Click += BtnEditor_Click;
        tips.SetToolTip(btnEditor, "Stratejileri oluştur ve düzenle (Ctrl+E)");
        btnRun = MarketWatchForm.AutoButton("▶ Testi Çalıştır (F5)");
        btnRun.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        btnRun.Click += BtnRun_Click;
        tips.SetToolTip(numFee, "Alış ve satışta ayrı ayrı kesilen komisyon. Vadeli taker %0,05, spot %0,1. Kendi oranını borsadan kontrol et.");
        tips.SetToolTip(numSlip, "Emrin beklenen fiyattan ne kadar kötü gerçekleştiği (yön başına). Küçük coinlerde daha yüksektir.");
        var btnMarket = MarketWatchForm.AutoButton("Piyasa Takibi");
        btnMarket.Click += (_, _) => MarketWatchForm.ShowSingle(this);
        tips.SetToolTip(btnMarket, "Piyasa Takibi penceresine geç");

        AddField(top, "Sembol", cmbSymbol);
        AddField(top, "Zaman dilimi", cmbInterval);
        AddField(top, "Gün sayısı", numDays);
        AddField(top, "Strateji", cmbStrategy);
        AddField(top, " ", btnEditor);
        lblAudit = new Label { AutoSize = true, Font = new Font("Segoe UI", 9F, FontStyle.Bold), Margin = new Padding(3, 5, 3, 0), Text = "—" };
        AddField(top, "Denetim", lblAudit);
        cmbStrategy.SelectedIndexChanged += (_, _) => UpdateAuditBadge();
        cmbInterval.SelectedIndexChanged += (_, _) => UpdateAuditBadge();
        Theme.Changed += UpdateAuditBadge;
        FormClosed += (_, _) => Theme.Changed -= UpdateAuditBadge;
        AddField(top, "Kaldıraç (x)", numLev);
        AddField(top, "Stop-loss (%)", numSl);
        AddField(top, "Take-profit (%)", numTp);
        AddField(top, "Funding (%/8s)", numFunding);
        AddField(top, "Komisyon (%)", numFee);
        AddField(top, "Kayma (%)", numSlip);
        AddField(top, "Yönler", dirPanel);
        AddField(top, " ", btnRun);
        AddField(top, " ", btnMarket);
        AddField(top, " ", SettingsMenu.Create(this));

        // Özet başlığı, sonuç kartları ve durum satırı alt alta dizilir (üst üste binmez)
        var summaryPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10, 2, 10, 4)
        };
        lblSummary = new Label { AutoSize = true, Font = new Font("Segoe UI", 10F, FontStyle.Bold), Text = "Strateji seçip 'Testi Çalıştır'a bas (F5)." };
        _cards = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(3, 4, 3, 0), Visible = false };
        cardRet = new StatCard("Getiri"); cardHold = new StatCard("Al-Tut"); cardDd = new StatCard("Maks. düşüş");
        cardWin = new StatCard("Kazanma"); cardPf = new StatCard("Kâr faktörü"); cardSharpe = new StatCard("Sharpe");
        cardTrades = new StatCard("İşlem"); cardLiq = new StatCard("Likidasyon"); cardFunding = new StatCard("Funding");
        _cards.Controls.AddRange(new Control[] { cardRet, cardHold, cardDd, cardWin, cardPf, cardSharpe, cardTrades, cardLiq, cardFunding });
        var statusRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
        progOp = new ProgressBar { Width = 220, Height = 14, Visible = false, Margin = new Padding(3, 3, 6, 0) };
        _op = new OpProgress(progOp);
        lblStatus = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 2, 3, 0) };
        statusRow.Controls.Add(progOp);
        statusRow.Controls.Add(lblStatus);
        summaryPanel.Controls.Add(statusRow);
        // backtest özeti ve kartlar yalnızca Backtest sekmesinde (diğer sekmelerde yer kaplamaz)
        var btSummary = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(6, 6, 6, 4)
        };
        btSummary.Controls.Add(lblSummary);
        btSummary.Controls.Add(_cards);

        // ---- Backtest sekmesi: fiyat, sermaye eğrisi, işlem listesi
        _backtestTabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 4) };
        _tabPrice = new TabPage("Fiyat ve İşlemler");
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
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        GridTools.EnableSort(gridTrades);
        GridTools.AddMenu(gridTrades, "islemler");

        _tabPrice.Controls.Add(plotPrice);
        tabEquity.Controls.Add(plotEquity);
        tabTrades.Controls.Add(gridTrades);
        _backtestTabs.TabPages.Add(_tabPrice);
        _backtestTabs.TabPages.Add(tabEquity);
        _backtestTabs.TabPages.Add(tabTrades);

        // ---- Optimizasyon sekmesi: tarama, walk-forward, çoklu coin, stres testi
        _optTabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 4) };
        _optTabs.TabPages.Add(BuildSweepTab());
        _optTabs.TabPages.Add(BuildWalkForwardTab());
        _optTabs.TabPages.Add(BuildMultiCoinTab());
        _optTabs.TabPages.Add(BuildStressTab());
        _optTabs.TabPages.Add(BuildRobustnessTab());

        _mainTabs = new TabControl { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10F, FontStyle.Bold), Padding = new Point(16, 5) };
        var pBacktest = new TabPage("Backtest");
        pBacktest.Controls.Add(_backtestTabs);
        pBacktest.Controls.Add(btSummary);
        var pOpt = new TabPage("Optimizasyon");
        pOpt.Controls.Add(_optTabs);
        var pBots = BuildBotsTab();
        var pPaper = BuildPaperTab();
        pPaper.Text = "Paper / Canlı";
        foreach (var p in new[] { pBacktest, pOpt, pBots, pPaper })
        {
            p.Font = Font;   // ana sekme yazısı kalın; içerik normal yazıyla
            _mainTabs.TabPages.Add(p);
        }

        // Sıra önemli: Fill önce, Top olanlar sonra eklenir (en son eklenen en üstte)
        Controls.Add(_mainTabs);
        Controls.Add(summaryPanel);
        Controls.Add(top);
        Controls.Add(new LiveBanner());
    }

    /// <summary>
    /// Sonuç tablolarına sağ tık menüsü (kopyala / CSV) ekler; işlem listelerini başlıktan sıralanabilir yapar.
    /// Parametre giriş tabloları (düzenlenebilir) atlanır.
    /// </summary>
    private void EnhanceGrids(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (c is DataGridView g && g.ContextMenuStrip == null && g != gridParams && g != gridBsParams)
            {
                string name = (FindTabText(g) ?? "tablo").ToLowerInvariant().Replace(' ', '-');
                GridTools.AddMenu(g, name);
                if (g == gridPaperTrades || g == gridDeals || g == gridBrTrades || g == gridDcaDeals) GridTools.EnableSort(g);
            }
            EnhanceGrids(c);
        }
    }

    private static string? FindTabText(Control c)
    {
        for (var p = c.Parent; p != null; p = p.Parent)
            if (p is TabPage tp) return tp.Text;
        return null;
    }

    private static string[] DefaultSymbols() => new[] { "BTCUSDT", "ETHUSDT", "BNBUSDT", "SOLUSDT", "XRPUSDT" };

    /// <summary>
    /// Sembol listesi: varsayılanlar + izleme listesindeki tüm semboller (kripto, hisse, hakimiyet).
    /// Yazarken öneri için Binance'in tüm spot çiftleri ve izleme listesi.
    /// </summary>
    private async Task LoadSymbolSuggestionsAsync()
    {
        try
        {
            var watch = MarketWatchSettings.Load().Groups.SelectMany(g => g.Symbols)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
            foreach (var s in watch)
                if (!cmbSymbol.Items.Contains(s)) cmbSymbol.Items.Add(s);

            await AssetCatalog.EnsureBinanceSymbolsAsync();
            var auto = new AutoCompleteStringCollection();
            auto.AddRange(AssetCatalog.BinanceSymbols.Select(x => x.Symbol).Concat(watch).Distinct().OrderBy(x => x).ToArray());
            string text = cmbSymbol.Text;
            cmbSymbol.AutoCompleteCustomSource = auto;
            cmbSymbol.Text = text;
        }
        catch { /* öneriler olmadan da yazılabilir */ }
    }

    /// <summary>"btc", "BTC/USDT", "avax" gibi yazımları Binance çift adına çevirir; hisse / endeks sembollerine dokunmaz.</summary>
    internal static string NormalizeSymbol(string text) => AssetCatalog.NormalizeLabSymbol(text);

    /// <summary>
    /// Test verisi: Binance çiftleri yerel önbellekten; hisse / endeks (Yahoo Finance) ve hakimiyet (TradingView) doğrudan indirilir.
    /// </summary>
    private Task<List<Candle>> LoadTestCandlesAsync(string symbol, string interval, int days, IProgress<string>? progress,
        CancellationToken ct = default) =>
        _assets.GetBacktestCandlesAsync(_repo, symbol, interval, DateTime.UtcNow.AddDays(-days), progress, ct);

    /// <summary>
    /// Kripto dışı semboller için ayarları düzeltir: funding (vadeli kripto ücreti) yok, yıllıklaştırma
    /// borsanın açık olduğu mum sayısına göre (ör. BIST günlükte ~250, 365 değil).
    /// </summary>
    private static BacktestSettings AdjustForAsset(BacktestSettings s, string symbol, IReadOnlyList<Candle> candles)
    {
        if (AssetCatalog.Classify(symbol) == AssetSource.Binance) return s;
        s.FundingRatePer8h = 0;
        s.PeriodsPerYear = AssetDataService.EstimatePeriodsPerYear(candles, s.PeriodsPerYear);
        return s;
    }

    /// <summary>Kaynak istenenden kısa geçmiş verdiyse kullanıcıya not.</summary>
    private static string ShortHistoryNote(string symbol, List<Candle> candles, int days)
    {
        if (candles.Count == 0 || AssetCatalog.Classify(symbol) == AssetSource.Binance) return "";
        var requested = DateTime.UtcNow.AddDays(-days);
        return candles[0].OpenTime > requested.AddDays(Math.Max(7, days * 0.1))
            ? $"  ·  Not: {AssetCatalog.SourceName(AssetCatalog.Classify(symbol))} bu zaman diliminde daha eski veri vermiyor"
            : "";
    }

    private void NormalizeSymbolBox()
    {
        string s = NormalizeSymbol(cmbSymbol.Text);
        if (s.Length > 0 && s != cmbSymbol.Text) cmbSymbol.Text = s;
    }

    /// <summary>Seçili / yazılı sembol (Binance çifti, hisse, endeks ya da hakimiyet). Boşsa hata verir.</summary>
    private string CurrentSymbol
    {
        get
        {
            string s = NormalizeSymbol(cmbSymbol.Text);
            if (s.Length == 0) throw new InvalidOperationException("Sembol boş. Örneğin BTCUSDT yaz.");
            if (s != cmbSymbol.Text) cmbSymbol.Text = s;
            return s;
        }
    }

    /// <summary>Sembolü kutuya yazar (listede yoksa listeye ekler).</summary>
    private void SetSymbol(string symbol)
    {
        symbol = NormalizeSymbol(symbol);
        if (symbol.Length == 0) return;
        if (!cmbSymbol.Items.Contains(symbol)) cmbSymbol.Items.Add(symbol);
        cmbSymbol.SelectedItem = symbol;
        cmbSymbol.Text = symbol;
    }

    /// <summary>Backtest'in alt sekmesini (fiyat, sermaye, işlemler) öne getirir.</summary>
    private void ShowBacktestPage(TabPage page)
    {
        _mainTabs.SelectedIndex = 0;
        _backtestTabs.SelectedTab = page;
    }

    // ---------------------------------------------------------------- kısayollar

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.F5:
                if (btnRun.Enabled) { ShowBacktestPage(_backtestTabs.SelectedTab ?? _tabPrice); btnRun.PerformClick(); }
                return true;
            case Keys.Control | Keys.E:
                btnEditor.PerformClick();
                return true;
            case Keys.Control | Keys.D1: _mainTabs.SelectedIndex = 0; return true;
            case Keys.Control | Keys.D2: _mainTabs.SelectedIndex = 1; return true;
            case Keys.Control | Keys.D3: _mainTabs.SelectedIndex = 2; return true;
            case Keys.Control | Keys.D4: _mainTabs.SelectedIndex = 3; return true;
            case Keys.Escape:
                // çalışan tarama / walk-forward / çoklu coin / bot taraması varsa iptal et
                foreach (var b in new[] { btnSweepCancel, btnWfCancel, btnMcCancel, btnBsCancel, btnRlCancel })
                    if (b.Enabled) { b.PerformClick(); return true; }
                break;
        }
        return base.ProcessCmdKey(ref msg, keyData);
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
        // açılan listede uzun adlar kesilmesin
        cmbStrategy.DropDownWidth = Math.Max(cmbStrategy.Width, list.Select(s => TextRenderer.MeasureText(s.Name, cmbStrategy.Font).Width).DefaultIfEmpty().Max() + SystemInformation.VerticalScrollBarWidth + 8);

        int idx = select == null ? -1 : list.FindIndex(s => s.Name == select);
        if (idx < 0) idx = Math.Max(0, list.FindIndex(s => !PresetStrategies.All.Any(p => p.Name == s.Name)));   // hazır stratejiler varsayılan seçim olmasın
        if (list.Count > 0) cmbStrategy.SelectedIndex = idx;
        UpdateAuditBadge();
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
            MessageBox.Show(this, "Önce bir strateji seç. 'Strateji Editörü' ile yeni strateji oluşturabilirsin.");
            return;
        }

        btnRun.Enabled = false;
        try
        {
            string symbol = CurrentSymbol;
            string interval = (string)cmbInterval.SelectedItem!;
            int days = (int)numDays.Value;
            var (span, perYear) = Intervals[interval];

            var progress = new Progress<string>(msg => lblStatus.Text = msg);
            var candles = await LoadTestCandlesAsync(symbol, interval, days, progress);

            if (candles.Count < 200)
            {
                MessageBox.Show($"Yeterli veri yok ({candles.Count} mum, en az 200 gerekir). Gün sayısını artır ya da zaman dilimini küçült." +
                    (AssetCatalog.Classify(symbol) == AssetSource.Yahoo
                        ? "\n\nHisselerde 15m/30m için en fazla ~60 gün, 1h/4h için ~2 yıl geçmiş alınabilir; borsa yalnızca işlem saatlerinde mum üretir."
                        : ""));
                return;
            }

            IStrategy strategy = new RuleBasedStrategy(def);

            var settings = AdjustForAsset(ReadSettings(perYear).ForStrategy(def), symbol, candles);   // stratejinin iz süren stopu dahil

            lblStatus.Text = "Backtest çalışıyor...";
            var data = candles;
            var result = await Task.Run(() =>
                new BacktestEngine().Run(data, strategy.GenerateTargets(data), settings));

            ShowResults(symbol, interval, span, candles, strategy, settings, result);
            SetStressContext(candles, strategy, settings, cmbStrategy.Text);
            lblStatus.Text = $"Hazır. Veri: {candles[0].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd} (UTC)" +
                ShortHistoryNote(symbol, candles, days);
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

    /// <summary>Üst çubuktaki kaldıraç, stop, hedef, funding, komisyon, kayma ve yön ayarlarını okur.</summary>
    private BacktestSettings ReadSettings(double perYear) => new()
    {
        Leverage = numLev.Value,
        StopLossPct = numSl.Value / 100m,
        TakeProfitPct = numTp.Value / 100m,
        AllowLong = chkLong.Checked,
        AllowShort = chkShort.Checked,
        FundingRatePer8h = numFunding.Value / 100m,
        FeeRate = numFee.Value / 100m,
        SlippageRate = numSlip.Value / 100m,
        PeriodsPerYear = perYear
    };

    // ---------------------------------------------------------------- Sonuçları göster

    private void ShowResults(string symbol, string interval, TimeSpan span, List<Candle> candles,
        IStrategy strategy, BacktestSettings settings, BacktestResult result)
    {
        decimal firstClose = candles[0].Close;
        decimal holdReturn = (candles[^1].Close / firstClose - 1) * 100;

        lblSummary.Text = $"{strategy.Name}  ·  {symbol} {interval}  ·  {candles.Count} mum  ·  {settings.Leverage}x kaldıraç";
        decimal funding = -result.Trades.Sum(t => t.Funding);
        cardRet.Set($"%{result.TotalReturnPct:F1}", Math.Sign(result.TotalReturnPct));
        cardHold.Set($"%{holdReturn:F1}", Math.Sign(holdReturn));
        cardDd.Set($"%{result.MaxDrawdownPct:F1}", result.MaxDrawdownPct > 0 ? -1 : 0);
        cardWin.Set($"%{result.WinRatePct:F1}", 0);
        cardPf.Set(FormatPf(result.ProfitFactor), result.ProfitFactor >= 1 ? 1 : result.Trades.Count > 0 ? -1 : 0);
        cardSharpe.Set($"{result.Sharpe:F2}", double.IsFinite(result.Sharpe) ? Math.Sign(result.Sharpe) : 0);
        cardTrades.Set(result.Trades.Count.ToString("N0"), 0);
        cardLiq.Set(result.Liquidations.ToString(), result.Liquidations > 0 ? -1 : 0);
        cardFunding.Set($"{funding:F2}", Math.Sign(funding));
        _cards.Visible = true;

        // --- Fiyat grafiği + işlem işaretleri
        // işaretler, başlık ve ilk görünüm (son N mum) RedrawChart içinde ayarlanır
        DrawPriceChart(symbol, interval, span, candles, result);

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
        gridTrades.DataSource = result.Trades.Select((t, i) => new TradeRow
        {
            No = i + 1,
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

    /// <summary>İşlem listesi satırı (No: işlemin sırası; tablo sıralansa da grafikte doğru işleme gidilir).</summary>
    private sealed class TradeRow
    {
        public int No { get; init; }
        public DateTime Giriş { get; init; }
        public DateTime Çıkış { get; init; }
        public string Yön { get; init; } = "";
        public decimal GirişFiyatı { get; init; }
        public decimal ÇıkışFiyatı { get; init; }
        public decimal Kâr { get; init; }
        public decimal Funding { get; init; }
        public string Sebep { get; init; } = "";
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