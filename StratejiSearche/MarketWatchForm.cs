using System.Globalization;
using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

/// <summary>
/// Piyasa Takibi: stratejiden bağımsız, istenen coin ve göstergelerle canlı grafik.
/// Üstte sembol / zaman dilimi / göstergeler, ortada fiyat grafiği ve osilatör panelleri,
/// sağda gruplu izleme listesi (son fiyat, 24s değişim) ve seçili sembolün özeti.
/// Kripto çiftleri Binance'ten, Borsa İstanbul ve yabancı borsa hisseleri Yahoo Finance'ten,
/// piyasa hakimiyeti (BTC.D, USDT.D) ve toplam piyasa değeri TradingView'den okunur. Sadece herkese açık veri; emir gönderilmez.
/// </summary>
public partial class MarketWatchForm : Form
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
    private readonly AssetDataService _assets = new();
    private readonly MarketDataService _market = new();

    // ---- veri
    private List<Candle> _closed = new();
    private Candle? _liveBar;
    private string _dataSymbol = "", _dataInterval = "";   // _closed listesinin ait olduğu sembol / zaman dilimi
    private int _loadVersion;
    private bool _chartBusy, _tickerBusy;
    private readonly Dictionary<string, MarketTicker> _tickers = new();

    // ---- kontroller
    private readonly TextBox _txtSymbol = new() { Width = 170, CharacterCasing = CharacterCasing.Upper, Font = new Font("Segoe UI", 10.5F, FontStyle.Bold) };
    private readonly FlowLayoutPanel _intervalBar = new() { AutoSize = true, WrapContents = false, Margin = new Padding(8, 0, 0, 0) };
    private readonly NumericUpDown _numBars = new() { Minimum = 30, Maximum = 3000, Increment = 50, Width = 70 };
    private readonly CheckBox _chkFollow = new() { Text = "Canlı takip", Checked = true, AutoSize = true, Margin = new Padding(8, 8, 3, 0) };
    private readonly Label _lblStatus = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(10, 8, 3, 0) };
    // grafiğin üstündeki başlık: açık varlık büyük ve kalın yazılır, yanında son fiyat ve adı
    private readonly FlowLayoutPanel _headerBar = new() { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(6, 4, 6, 2) };
    private readonly Label _lblBigSymbol = new() { AutoSize = true, Font = new Font("Segoe UI", 22F, FontStyle.Bold), Margin = new Padding(2, 0, 10, 0) };
    private readonly Label _lblBigPrice = new() { AutoSize = true, Font = new Font("Segoe UI", 18F, FontStyle.Bold), Margin = new Padding(0, 5, 12, 0) };
    private readonly Label _lblAssetName = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5F), Margin = new Padding(0, 14, 16, 0) };
    private readonly Label _lblHeader = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5F), Margin = new Padding(0, 15, 0, 0) };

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
        _instance = this;
        Text = $"Piyasa Takibi  ·  StratejiSearche v{UpdateService.CurrentVersionText}";
        Font = new Font("Segoe UI", 9F);
        Size = new Size(1500, 900);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1000, 600);
        WindowState = FormWindowState.Maximized;   // tam ekran açılır

        BuildLayout();
        Theme.Attach(this);
        Theme.Changed += OnThemeChanged;

        _settingText = true;
        _txtSymbol.Text = _settings.Symbol;
        _settingText = false;
        _numBars.Value = Math.Clamp(_settings.VisibleBars, (int)_numBars.Minimum, (int)_numBars.Maximum);
        if (WalletGroup.Sync(_settings, _wallet)) _settings.Save();
        RebuildWatchlist();
        UpdateHeaderTitle();
        HighlightInterval();
        UpdateToolButtons();
        UpdateWalletViews();

        _chartTimer.Tick += async (_, _) => await PollChartAsync();
        _tickerTimer.Tick += async (_, _) => await PollTickersAsync();
        _syncTimer.Tick += (_, _) => SyncAxes();

        Shown += async (_, _) =>
        {
            // Binance çift listesi: öneriler ve sembolün kaynağını (Binance / hisse) ayırmak için
            try { await AssetCatalog.EnsureBinanceSymbolsAsync(); } catch { /* yoksa ad kalıbına göre ayrılır */ }
            await LoadChartAsync();
            await PollTickersAsync();
            _chartTimer.Start();
            _tickerTimer.Start();
            _syncTimer.Start();
            StartAlerts();
        };
        FormClosing += (_, e) =>
        {
            // ana pencere kapanıyor: açık laboratuvar da (paper trading dahil) düzgünce kapatılır
            if (!e.Cancel) Form1.CloseForExit();
        };
        FormClosed += (_, _) =>
        {
            _chartTimer.Stop(); _tickerTimer.Stop(); _syncTimer.Stop();
            StopAlerts();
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
        var btnLab = AutoButton("🧪 Strateji Laboratuvarı");
        btnLab.Margin = new Padding(12, 3, 3, 3);
        btnLab.Click += (_, _) => Form1.ShowSingle();
        new ToolTip().SetToolTip(btnLab, "Backtest, parametre taraması, stres testi ve paper trading (Ctrl+L)");
        var btnTest = AutoButton("▶ Bu sembolü test et");
        btnTest.Click += (_, _) => OpenInLab(_settings.Symbol);
        new ToolTip().SetToolTip(btnTest, "Grafikteki sembol ve zaman dilimiyle Strateji Laboratuvarı'nı aç (Ctrl+T)");
        var btnSettings = SettingsMenu.Create(this);
        btnSettings.Margin = new Padding(12, 3, 3, 3);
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
        top.Controls.Add(CreateAlertButton());
        top.Controls.Add(CreateWalletButton());
        top.Controls.Add(btnLab);
        top.Controls.Add(btnTest);
        top.Controls.Add(btnSettings);
        top.Controls.Add(_lblStatus);

        _txtSymbol.Margin = new Padding(3, 5, 3, 3);
        SetupSymbolSuggestions();
        btnGo.Click += async (_, _) => await OpenSymbolAsync(_txtSymbol.Text);
        btnInd.Click += (_, _) => EditIndicators();
        var tip = new ToolTip();
        tip.SetToolTip(_txtSymbol, "Sembol ara (Ctrl+F)");
        foreach (Button b in _intervalBar.Controls) tip.SetToolTip(b, $"Zaman dilimi (kısayol: {_intervalBar.Controls.IndexOf(b) + 1})");
        _numBars.ValueChanged += (_, _) => { _chkFollow.Checked = true; Redraw(); };
        _chkFollow.CheckedChanged += (_, _) => { if (_chkFollow.Checked) Redraw(); };

        // ---- grafik
        _chartLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _chartLayout.Controls.Add(_plot, 0, 0);
        var chartHost = new Panel { Dock = DockStyle.Fill };
        BuildDrawBar();
        chartHost.Controls.Add(_chartLayout);
        chartHost.Controls.Add(_drawBar);
        _headerBar.Controls.AddRange(new Control[] { _lblBigSymbol, _lblBigPrice, _lblAssetName, _lblHeader });
        chartHost.Controls.Add(_headerBar);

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
        // sütunlar başlıktan sürüklenerek yer değiştirebilir; sıra kaydedilir
        _grid.AllowUserToOrderColumns = true;
        ApplyColumnOrder();
        // sütun genişlikleri (doldurma oranları) kaydedilir; pencere kapanınca diske yazılır
        foreach (DataGridViewColumn c in _grid.Columns)
            if (_settings.ColumnWeights != null && _settings.ColumnWeights.TryGetValue(c.Name, out var w) && w > 0) c.FillWeight = w;
        _grid.ColumnWidthChanged += (_, _) =>
        {
            if (_applyingOrder) return;
            _settings.ColumnWeights = _grid.Columns.Cast<DataGridViewColumn>().ToDictionary(c => c.Name, c => c.FillWeight);
        };
        _grid.ColumnDisplayIndexChanged += (_, _) =>
        {
            if (_applyingOrder) return;
            _settings.ColumnOrder = _grid.Columns.Cast<DataGridViewColumn>().OrderBy(c => c.DisplayIndex).Select(c => c.Name).ToList();
            _settings.Save();
            _grid.Invalidate();
        };
        // grup satırları tüm satır boyunca yazılır (sütun sırasından bağımsız)
        _grid.RowPostPaint += (_, e) =>
        {
            if (_grid.Rows[e.RowIndex].Tag is not MarketWatchSettings.Group g) return;
            var r = e.RowBounds;
            using var back = new SolidBrush(_grid.Rows[e.RowIndex].Selected ? _grid.DefaultCellStyle.SelectionBackColor : _grid.DefaultCellStyle.BackColor);
            e.Graphics.FillRectangle(back, r.X, r.Y, r.Width, r.Height - 1);
            using var f = new Font(_grid.Font, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, "▾ " + g.Name, f, new Rectangle(r.X + 4, r.Y, r.Width - 8, r.Height),
                Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
        _grid.CellClick += async (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not string sym) return;
            await OpenSymbolAsync(sym);
        };

        var detail = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10, 8, 6, 6) };
        detail.Controls.AddRange(new Control[] { _detSymbol, _detSub, _detPrice, _detChange, _detRange, _detVol, _detWallet });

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
        Controls.Add(new LiveBanner());   // borsaya emir giderken en üstte görünür
        _grid.ContextMenuStrip = BuildWatchlistMenu();
        SetupWatchlistReorder();
        main.SplitterMoved += (_, _) => { if (IsHandleCreated && Visible) _settings.ListPanelWidth = main.Width - main.SplitterDistance; };

        Load += (_, _) =>
        {
            int listW = _settings.ListPanelWidth is > 150 and < 1500 ? _settings.ListPanelWidth : 380;
            main.SplitterDistance = Math.Max(400, main.Width - listW);
            right.SplitterDistance = Math.Max(150, right.Height - 240);
        };
    }

    // ================================================================= laboratuvar geçişi, sağ tık menüsü, kısayollar

    /// <summary>Sembolü Strateji Laboratuvarı'nda açar (kripto, hisse, endeks ve hakimiyet sembolleri test edilebilir).</summary>
    private void OpenInLab(string symbol) => Form1.ShowSingle(symbol, _settings.Interval);

    private ContextMenuStrip BuildWatchlistMenu()
    {
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("📈 Grafikte aç");
        var lab = new ToolStripMenuItem("🧪 Laboratuvarda test et");
        var alert = new ToolStripMenuItem("🔔 Alarm kur...");
        var move = new ToolStripMenuItem("Gruba taşı");
        var remove = new ToolStripMenuItem("Listeden çıkar");
        var newGroup = new ToolStripMenuItem("Yeni grup...");
        var up = new ToolStripMenuItem("▲ Yukarı taşı") { ShortcutKeyDisplayString = "Ctrl+↑" };
        var down = new ToolStripMenuItem("▼ Aşağı taşı") { ShortcutKeyDisplayString = "Ctrl+↓" };
        var orderSep = new ToolStripSeparator();
        menu.Items.AddRange(new ToolStripItem[] { open, lab, alert, new ToolStripSeparator(), up, down, orderSep, move, remove, new ToolStripSeparator(), newGroup });
        up.Click += (_, _) => ShiftSelectedWatchItem(-1);
        down.Click += (_, _) => ShiftSelectedWatchItem(+1);

        string? Sym() => _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Tag as string : null;
        open.Click += async (_, _) => { if (Sym() is { } s) await OpenSymbolAsync(s); };
        lab.Click += (_, _) => { if (Sym() is { } s) OpenInLab(s); };
        alert.Click += async (_, _) =>
        {
            if (Sym() is not { } s) return;
            await OpenSymbolAsync(s);
            NewAlert(null);
        };
        remove.Click += (_, _) => RemoveSelectedSymbol();
        newGroup.Click += (_, _) => AddGroup();

        menu.Opening += (_, e) =>
        {
            var sym = Sym();
            bool isGroup = _grid.SelectedRows.Count > 0 && _grid.SelectedRows[0].Tag is MarketWatchSettings.Group;
            open.Visible = lab.Visible = alert.Visible = move.Visible = sym != null;
            remove.Visible = sym != null || isGroup;
            up.Visible = down.Visible = orderSep.Visible = sym != null || isGroup;
            up.Enabled = CanShiftSelected(-1);
            down.Enabled = CanShiftSelected(+1);
            // CÜZDAN grubu cüzdanla birlikte değişir: buradan silinmez, taşınmaz
            bool inWallet = InWalletGroup;
            remove.Text = inWallet ? "💼 Cüzdanı aç..." : isGroup ? "Grubu sil" : "Listeden çıkar";
            move.Text = inWallet ? "Başka gruba da ekle" : "Gruba taşı";
            lab.Enabled = sym != null && AssetCatalog.Classify(sym) == AssetSource.Binance;
            move.DropDownItems.Clear();
            if (sym != null)
                foreach (var g in _settings.Groups.Where(g => !WalletGroup.Is(g)))
                {
                    var item = new ToolStripMenuItem(g.Name) { Enabled = !g.Symbols.Contains(sym) };
                    var target = g;
                    item.Click += (_, _) =>
                    {
                        if (!inWallet)
                            foreach (var grp in _settings.Groups.Where(x => !WalletGroup.Is(x))) grp.Symbols.Remove(sym);
                        target.Symbols.Add(sym);
                        _settings.Save();
                        RebuildWatchlist();
                    };
                    move.DropDownItems.Add(item);
                }
            Theme.StyleMenu(menu);
        };
        // sağ tıklanan satır seçilir
        _grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
            _grid.ClearSelection();
            _grid.Rows[e.RowIndex].Selected = true;
        };
        return menu;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool typing = ActiveControl is TextBoxBase or NumericUpDown or ComboBox;
        switch (keyData)
        {
            case Keys.Control | Keys.F:
                _txtSymbol.Focus();
                _txtSymbol.SelectAll();
                return true;
            case Keys.F5:
                _ = LoadChartAsync();
                return true;
            case Keys.Control | Keys.L:
                Form1.ShowSingle();
                return true;
            case Keys.Control | Keys.T:
                OpenInLab(_settings.Symbol);
                return true;
            // izleme listesinde seçili grubu / sembolü yukarı-aşağı taşı
            case Keys.Control | Keys.Up when _grid.ContainsFocus:
                ShiftSelectedWatchItem(-1);
                return true;
            case Keys.Control | Keys.Down when _grid.ContainsFocus:
                ShiftSelectedWatchItem(+1);
                return true;
        }
        // 1–7: zaman dilimi (yazı kutusunda değilken)
        if (!typing && keyData >= Keys.D1 && keyData <= Keys.D7)
        {
            int i = keyData - Keys.D1;
            if (i < _intervalBar.Controls.Count && _intervalBar.Controls[i] is Button b) { b.PerformClick(); return true; }
        }
        return base.ProcessCmdKey(ref msg, keyData);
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
        UpdateToolButtons();
        RefreshTickerCells();
        UpdateWalletViews();
        UpdateHeaderTitle();
        Redraw();
    }

    // ================================================================= sembol / grafik verisi

    private TimeSpan Span => IntervalList.First(x => x.Name == _settings.Interval).Span;

    private async Task OpenSymbolAsync(string symbol)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        if (symbol.Length == 0) return;
        _settingText = true;
        try { _txtSymbol.Text = symbol; } finally { _settingText = false; }
        HideSuggestions();
        if (symbol == _settings.Symbol && (_closed.Count > 0 || _liveBar != null)) { UpdateDetail(); return; }
        _settings.Symbol = symbol;
        SelectRow(symbol);
        UpdateHeaderTitle();
        await LoadChartAsync();
    }

    private async Task LoadChartAsync()
    {
        int version = ++_loadVersion;
        string symbol = _settings.Symbol, interval = _settings.Interval;
        var span = Span;
        int bars = (int)_numBars.Value + IndicatorWarmup;
        _lblStatus.Text = $"{symbol} {interval} yükleniyor...";
        _statusNote = StatusNoteFor(symbol);
        _lblStatus.ForeColor = Theme.Muted;
        try
        {
            var start = DateTime.UtcNow - TimeSpan.FromTicks(span.Ticks * bars);
            var source = AssetCatalog.Classify(symbol);
            var history = await _assets.GetHistoryAsync(_repo, symbol, interval, start);
            if (version != _loadVersion) return;   // bu arada başka sembol seçildi
            if (history.Count == 0 && source == AssetSource.Binance)
            {
                ShowError($"{symbol} için veri bulunamadı. Sembol adı doğru mu? (ör. BTCUSDT, THYAO.IS, AAPL, BTC.D)");
                return;
            }
            _closed = history;
            _liveBar = null;
            _dataSymbol = symbol;
            _dataInterval = interval;
            _chkFollow.Checked = true;
            await PollChartAsync(force: true);
            if (version != _loadVersion) return;
            if (_closed.Count == 0 && _liveBar == null)
            {
                ShowError($"{symbol} için veri bulunamadı. Sembol adı doğru mu? (ör. BTCUSDT, THYAO.IS, AAPL, BTC.D)");
                return;
            }
            UpdateHeaderTitle();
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
        if (_dataSymbol.Length == 0) return;
        // Başka bir sembol yüklenirken eski veriye yeni sembolün mumlarını karıştırma
        if (_dataSymbol != _settings.Symbol || _dataInterval != _settings.Interval) return;
        _chartBusy = true;
        int version = _loadVersion;
        try
        {
            var span = Span;
            string symbol = _dataSymbol, interval = _dataInterval;
            var lastOpen = _closed.Count > 0 ? _closed[^1].OpenTime : DateTime.MinValue;
            // geçmişi olmayan kaynak (ör. yeni başlayan hakimiyet kaydı): gösterilecek kadar geriden iste
            var from = _closed.Count > 0 ? lastOpen + span : DateTime.UtcNow - TimeSpan.FromTicks(span.Ticks * ((int)_numBars.Value + IndicatorWarmup));
            var fresh = await _assets.GetSinceAsync(symbol, interval, span, from, CancellationToken.None);
            if (version != _loadVersion || symbol != _dataSymbol || interval != _dataInterval) return;

            var now = DateTime.UtcNow;
            fresh = fresh.Where(c => c.OpenTime > lastOpen).OrderBy(c => c.OpenTime).ToList();
            _liveBar = null;
            for (int i = 0; i < fresh.Count; i++)
            {
                bool closed = i + 1 < fresh.Count || fresh[i].OpenTime + span <= now;
                if (closed) _closed.Add(fresh[i]);
                else _liveBar = fresh[i];
            }
            int keep = (int)_numBars.Maximum + IndicatorWarmup;
            if (_closed.Count > keep) _closed.RemoveRange(0, _closed.Count - keep);

            if (_closed.Count > 0 || _liveBar != null)
            {
                _lblStatus.Text = $"Güncellendi {DateTime.Now:HH:mm:ss}" + (_statusNote.Length > 0 ? "  ·  " + _statusNote : "");
                _lblStatus.ForeColor = Theme.Muted;
            }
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
        if (_closed.Count == 0 && _liveBar == null) return;
        // Kullanıcı grafiği sürüklerken yeniden çizme (görünüm zıplamasın); fare bırakılınca çizilir
        if (Control.MouseButtons != MouseButtons.None &&
            _chartLayout.ClientRectangle.Contains(_chartLayout.PointToClient(Control.MousePosition)))
        {
            _redrawDeferred = true;
            return;
        }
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
        if (overlay != null)
        {
            foreach (var b in overlay.Bands) pp.Add.Plottable(b);
            foreach (var f in overlay.Fills) PlotFill(pp, f);   // bulut mumların arkasında kalsın
        }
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
        lastLine.LabelOppositeAxis = true;   // fiyat etiketi sağdaki eksende
        lastLine.LabelRotation = 0;
        lastLine.LabelAlignment = ScottPlot.Alignment.MiddleLeft;

        pp.Axes.DateTimeTicksBottom();
        UseRightAxis(pp, "Fiyat");
        pp.HideLegend();   // göstergeler sol üstteki listede

        // ---- alt paneller
        for (int i = 0; i < subs.Count; i++)
        {
            var sp = subs[i];
            var p = _subPlots[i].Plot;
            p.Clear();
            foreach (var b in sp.Bands) p.Add.Plottable(b);
            foreach (var f in sp.Fills) PlotFill(p, f);
            foreach (var s in sp.Lines) PlotSeries(p, s, 1.5f);
            foreach (var h in sp.HLines) PlotHLine(p, h, xs[0], xs[^1]);
            p.Axes.DateTimeTicksBottom();
            UseRightAxis(p, sp.Title);
            p.HideLegend();
        }

        // ---- başlık satırı (son mumun OHLC değerleri)
        decimal chg = last.Close - (candles.Count > 1 ? candles[^2].Close : last.Open);
        decimal chgPct = candles.Count > 1 && candles[^2].Close != 0 ? chg / candles[^2].Close * 100 : 0;
        _lblBigPrice.Text = FormatPrice(last.Close);
        _lblBigPrice.ForeColor = chg >= 0 ? Theme.Positive : Theme.Negative;
        _lblHeader.Text = $"A {FormatPrice(last.Open)}   Y {FormatPrice(last.High)}   D {FormatPrice(last.Low)}   K {FormatPrice(last.Close)}   " +
                          $"{(chg >= 0 ? "+" : "")}{FormatPrice(chg)} ({(chg >= 0 ? "+" : "")}{chgPct:0.00}%)" +
                          (_liveBar != null ? "   · son mum devam ediyor" : "");
        _lblHeader.ForeColor = chg >= 0 ? Theme.Positive : Theme.Negative;

        // ---- görünüm
        double barW = span.TotalDays;
        int i0 = Math.Max(0, candles.Count - view);
        double l = keepL ?? xs[i0] - barW, r = keepR ?? xs[^1] + Math.Max(5, _futureBars + 2) * barW;

        var all = AllPlots(subs.Count);
        _plotKeys.Clear();
        for (int k = 0; k < all.Count; k++) _plotKeys[all[k]] = k == 0 ? "price" : subs[k - 1].Key;
        RenderDrawings(refresh: false);
        _fitCandles = candles; _fitXs = xs; _fitOverlay = overlay; _fitSubs = subs;
        Theme.StylePlots(all);
        UpdateLegends(all, panels, legendMap);
        _lastL = new double[all.Count];
        _lastR = new double[all.Count];
        for (int k = 0; k < all.Count; k++)
        {
            var (lo, hi) = k == 0 ? FitPrice(candles, xs, overlay, l, r) : FitPanel(subs[k - 1], l, r);
            var ax = all[k].Plot.Axes;
            ax.SetLimits(l, r, lo, hi, ax.Bottom, ax.Right);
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
            HookPlot(fp);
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

    // son çizimin verisi: kaydırma / yakınlaştırmada dikey ölçeği görünen aralığa göre yeniden ayarlamak için
    private List<Candle> _fitCandles = new();
    private double[] _fitXs = Array.Empty<double>();
    private ChartPanel? _fitOverlay;
    private List<ChartPanel> _fitSubs = new();

    private void RefitY(List<ScottPlot.WinForms.FormsPlot> all, double l, double r)
    {
        if (_fitCandles.Count == 0) return;
        for (int k = 0; k < all.Count; k++)
        {
            if (k > 0 && k - 1 >= _fitSubs.Count) break;
            var (lo, hi) = k == 0 ? FitPrice(_fitCandles, _fitXs, _fitOverlay, l, r) : FitPanel(_fitSubs[k - 1], l, r);
            if (!double.IsFinite(lo) || !double.IsFinite(hi) || hi <= lo) continue;
            all[k].Plot.Axes.SetLimitsY(lo, hi, all[k].Plot.Axes.Right);
        }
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
            if (j != src) all[j].Plot.Axes.SetLimitsX(l, r);
            _lastL[j] = l; _lastR[j] = r;
        }
        RefitY(all, l, r);   // dikey ölçek her zaman görünen mumlara göre
        foreach (var fp in all) fp.Refresh();
    }

    // ================================================================= göstergeler

    private void EditIndicators()
    {
        using var dlg = new IndicatorPickerForm(_settings.ChartIndicators, _closed);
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

    private static ScottPlot.Color FillColor(string hex, int opacity, ScottPlot.Color fallback)
    {
        ScottPlot.Color c;
        try { c = ScottPlot.Color.FromHex(hex); } catch { c = fallback; }
        return c.WithAlpha((byte)Math.Round(Math.Clamp(opacity, 0, 100) * 2.55));
    }

    /// <summary>Ichimoku bulutunun ileriye çizildiği mum sayısı (görünüm sağ kenarını ayarlamak için).</summary>
    private int _futureBars;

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
        double barW = xs.Length > 1 ? xs[^1] - xs[^2] : 1.0 / 24;
        _futureBars = 0;

        for (int idx = 0; idx < _settings.ChartIndicators.Count; idx++)
        {
            var ind = _settings.ChartIndicators[idx];
            var ops = ExpandForChart(ind.Op);
            string mainKey = PanelKey(ops[0]) ?? "price";

            // her çıktının x/y dizileri (Ichimoku bulutu son mumdan sonrasına da uzar)
            var outX = new double[ops.Count][];
            var outY = new double[ops.Count][];
            (double[] A, double[] B)? future = null;
            if (ind.Op.Kind == IndicatorKind.Ichimoku && ind.Visible)
                future = IndicatorLibrary.IchimokuFuture(ind.Op, candles);

            for (int k = 0; k < ops.Count; k++)
            {
                var o = ops[k];
                var y = IndicatorLibrary.Compute(o, candles);
                var x = xs;
                double[]? ahead = future == null ? null : o.Output == 2 ? future.Value.A : o.Output == 3 ? future.Value.B : null;
                if (ahead != null)
                {
                    x = new double[xs.Length + ahead.Length];
                    Array.Copy(xs, x, xs.Length);
                    for (int f = 0; f < ahead.Length; f++) x[xs.Length + f] = xs[^1] + (f + 1) * barW;
                    y = y.Concat(ahead).ToArray();
                    _futureBars = Math.Max(_futureBars, ahead.Length);
                }
                outX[k] = x;
                outY[k] = y;

                string key = PanelKey(o) ?? "price";
                var shown = ChartValues(o, y, candles);
                // gizli Pine çıktısı (alertcondition, display.none) çizilmez; sinyaller tek başına panel açmaz
                bool ownsPanel = shown != null && !(o.Kind == IndicatorKind.Pine && key == "price" && key != mainKey);
                var panel = Get(key);
                if (!legend.TryGetValue(key, out var list)) legend[key] = list = new();
                if (!list.Contains(ind) && (ownsPanel || key == mainKey)) list.Add(ind);
                if (!ind.Visible || shown == null) continue;

                var (sx, sy) = CleanSeries(x, shown);
                if (sx.Length == 0) continue;
                panel.Lines.Add(new ChartSeries
                {
                    Name = o.Describe(), X = sx, Y = sy,
                    LineColor = ColorOf(ind, k, idx).WithAlpha((byte)Math.Round(ind.OpacityOf(k) * 2.55)),
                    Width = ind.WidthOf(k),
                    Dots = IsDots(o)
                });
            }

            if (!ind.Visible) continue;

            foreach (var level in MarketWatchSettings.GuideLevels(ind.Op))
            {
                var main = Get(mainKey);
                if (!main.HLines.Contains(level)) main.HLines.Add(level);
            }

            // alan boyamaları
            foreach (var fill in ind.Fills ?? ChartIndicator.DefaultFills(ind.Op))
            {
                if (fill.Band)
                {
                    Get(mainKey).Bands.Add(new ValueBand
                    {
                        Min = fill.Min, Max = fill.Max, Color = FillColor(fill.UpColor, fill.Opacity, WinColor)
                    });
                    continue;
                }
                if (fill.From < 0 || fill.From >= ops.Count || fill.To >= ops.Count || fill.To == fill.From) continue;
                var fx = outX[fill.From];
                var fa = outY[fill.From];
                double[] fb;
                if (fill.To < 0)
                {
                    fb = Enumerable.Repeat(fill.Level, fa.Length).ToArray();
                }
                else
                {
                    var other = outY[fill.To];
                    if (outX[fill.To].Length > fx.Length) { fx = outX[fill.To]; fa = fa.Concat(Enumerable.Repeat(double.NaN, fx.Length - fa.Length)).ToArray(); }
                    fb = other.Length >= fx.Length ? other : other.Concat(Enumerable.Repeat(double.NaN, fx.Length - other.Length)).ToArray();
                }
                string key = PanelKey(ops[fill.From]) ?? "price";
                Get(key).Fills.Add(new ChartFill
                {
                    X = fx, A = fa, B = fb,
                    Up = FillColor(fill.UpColor, fill.Opacity, WinColor),
                    Down = FillColor(fill.DownColor, fill.Opacity, LossColor)
                });
            }
        }
        if (!panels.ContainsKey("price")) panels["price"] = CreatePanel("price");
        return (OrderPanels(panels), legend);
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
                $"{_settings.ChartIndicators.IndexOf(x)}:{x.Op.Key()}:{x.Visible}:{x.Width}:{string.Join(",", x.Colors)}:{string.Join(",", x.Widths)}:{string.Join(",", x.Opacities)}")) + "|" + Theme.IsDark;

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
        legend.Location = new Point((int)(16 * fp.DisplayScale), 4);   // fiyat ekseni sağda: liste grafiğin en solunda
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

    private bool _applyingOrder;

    private void ApplyColumnOrder()
    {
        var order = _settings.ColumnOrder;
        if (order == null) return;
        _applyingOrder = true;
        try
        {
            int i = 0;
            foreach (var name in order)
                if (_grid.Columns.Contains(name)) _grid.Columns[name]!.DisplayIndex = i++;
        }
        finally { _applyingOrder = false; }
    }

    private void RebuildWatchlist()
    {
        // aynı sembol birden çok grupta olabilir: seçim bulunduğu grupta kalsın
        MarketWatchSettings.Group? selectedGroup = null;
        for (int i = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Index : -1; i >= 0 && selectedGroup == null; i--)
            selectedGroup = _grid.Rows[i].Tag as MarketWatchSettings.Group;
        _grid.Rows.Clear();
        _rowMap.Clear();
        for (int gi = 0; gi < _settings.Groups.Count; gi++)
        {
            var g = _settings.Groups[gi];
            int hi = _grid.Rows.Add("", "", "", "");   // yazı RowPostPaint'te tüm satıra çizilir
            var hr = _grid.Rows[hi];
            hr.Tag = g;   // grup satırı
            hr.DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
            hr.DefaultCellStyle.ForeColor = Theme.Muted;
            _rowMap.Add((gi, -1));
            for (int si = 0; si < g.Symbols.Count; si++)
            {
                var s = g.Symbols[si];
                int ri = _grid.Rows.Add(s, "", "", "");
                _grid.Rows[ri].Tag = s;
                _rowMap.Add((gi, si));
            }
        }
        RefreshTickerCells();
        SelectRow(_settings.Symbol, selectedGroup);
    }

    private void SelectRow(string symbol, MarketWatchSettings.Group? preferred = null)
    {
        if (preferred == null && _grid.SelectedRows.Count > 0 && _grid.SelectedRows[0].Tag is string cur && cur == symbol) return;
        _grid.ClearSelection();
        int at = preferred?.Symbols.IndexOf(symbol) ?? -1;
        int row = at < 0 ? -1 : _rowMap.IndexOf((_settings.Groups.IndexOf(preferred!), at));
        if (row >= 0) { _grid.Rows[row].Selected = true; return; }
        foreach (DataGridViewRow r in _grid.Rows)
            if (r.Tag is string s && s == symbol) { r.Selected = true; break; }
    }

    private async Task PollTickersAsync()
    {
        if (_tickerBusy) return;
        _tickerBusy = true;
        try
        {
            var symbols = _settings.Groups.SelectMany(g => g.Symbols).Append(_settings.Symbol)
                .Concat(_wallet.Select(h => h.Symbol)).Distinct().ToList();
            var list = await _market.GetTickersAsync(symbols);
            foreach (var t in list) _tickers[t.Symbol] = t;
            RefreshTickerCells();
            UpdateDetail();
            UpdateWalletViews();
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
        _detSub.Text = SourceDescription(s);
        UpdateWalletDetail();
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
        if (AssetCatalog.Classify(s) == AssetSource.Dominance)
        {
            _detRange.Text = $"Gün içi en yüksek: {FormatPrice(t.HighPrice)}    en düşük: {FormatPrice(t.LowPrice)}";
            _detVol.Text = "";
            return;
        }
        if (AssetCatalog.Classify(s) == AssetSource.Yahoo)
        {
            _detChange.Text = $"{(t.PriceChange > 0 ? "+" : "")}{FormatPrice(t.PriceChange)}   {(t.PriceChangePercent > 0 ? "+" : "")}{t.PriceChangePercent:0.00}%  (günlük)";
            _detRange.Text = $"Gün içi en yüksek: {FormatPrice(t.HighPrice)}    en düşük: {FormatPrice(t.LowPrice)}";
            _detVol.Text = $"Günlük hacim: {t.Volume.ToString("#,0", CultureInfo.CurrentCulture)}";
            return;
        }
        _detVol.Text = $"24s hacim: {t.Volume.ToString("#,0.##", CultureInfo.CurrentCulture)}  (karşı varlık: {t.QuoteVolume.ToString("#,0", CultureInfo.CurrentCulture)})";
    }

    /// <summary>Seçili satır, cüzdan doluyken CÜZDAN grubunda mı? (boş kalan grup normal grup gibi silinebilir)</summary>
    private bool InWalletGroup =>
        _wallet.Count > 0 && SelectedWatchItem() is { } sel && WalletGroup.Is(_settings.Groups[sel.G]);

    /// <summary>Elle sembol eklenecek grup: seçili grup; CÜZDAN seçiliyse ya da seçim yoksa ilk normal grup.</summary>
    private MarketWatchSettings.Group SelectedGroup()
    {
        int idx = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Index : -1;
        for (int i = idx; i >= 0; i--)
            if (_grid.Rows[i].Tag is MarketWatchSettings.Group g)
            {
                if (!WalletGroup.Is(g)) return g;
                break;
            }
        var first = _settings.Groups.FirstOrDefault(g => !WalletGroup.Is(g));
        if (first == null) _settings.Groups.Add(first = new MarketWatchSettings.Group { Name = "LİSTE" });
        return first;
    }

    private async Task AddCurrentSymbolAsync()
    {
        string sym = _settings.Symbol;
        var group = SelectedGroup();
        if (group.Symbols.Contains(sym)) { _lblStatus.Text = $"{sym} zaten '{group.Name}' grubunda."; return; }
        var t = await _market.GetTickerAsync(sym);
        if (t == null) { ShowError($"{sym} için fiyat bulunamadı ({AssetCatalog.SourceName(AssetCatalog.Classify(sym))})."); return; }
        _tickers[sym] = t;
        group.Symbols.Add(sym);
        _settings.Save();
        RebuildWatchlist();
    }

    private void RemoveSelectedSymbol()
    {
        if (_grid.SelectedRows.Count == 0) return;
        if (InWalletGroup)
        {
            _lblStatus.Text = "CÜZDAN grubu cüzdanla birlikte değişir; varlığı cüzdandan silin.";
            ShowWallet();
            return;
        }
        var row = _grid.SelectedRows[0];
        if (row.Tag is MarketWatchSettings.Group g)
        {
            if (MessageBox.Show(this, $"'{g.Name}' grubu ve içindeki {g.Symbols.Count} sembol listeden çıkarılsın mı?",
                    "Grubu sil", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _settings.Groups.Remove(g);
        }
        else if (row.Tag is string s)
        {
            foreach (var grp in _settings.Groups.Where(x => !WalletGroup.Is(x))) grp.Symbols.Remove(s);
        }
        _settings.Save();
        RebuildWatchlist();
    }

    private void AddGroup()
    {
        string? name = Prompt.Ask(this, "Yeni grup", "Grup adı:");
        if (string.IsNullOrWhiteSpace(name)) return;
        var group = new MarketWatchSettings.Group { Name = name.Trim().ToUpper(CultureInfo.CurrentCulture) };
        if (WalletGroup.Is(group))
        {
            _lblStatus.Text = "CÜZDAN grubu cüzdana varlık ekleyince kendiliğinden açılır.";
            return;
        }
        _settings.Groups.Add(group);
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
    private const string HiddenSuffix = "  (gizli)";
    private readonly ListBox _list = new() { Height = EditorUi.S(270), IntegralHeight = false, HorizontalScrollbar = true };
    private readonly OperandEditor _editor = new("Gösterge");
    private readonly List<ChartIndicator> _items;

    public List<ChartIndicator> Result => _items;

    public IndicatorPickerForm(IEnumerable<ChartIndicator> current, IReadOnlyList<Candle>? candles = null)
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
        var btnPine = MarketWatchForm.AutoButton("Pine Script ile gösterge yaz...");
        new ToolTip().SetToolTip(btnPine, "TradingView Pine Script kodu yapıştırarak ya da yazarak kendi göstergenizi ekleyin.");
        var btnDel = MarketWatchForm.AutoButton("Kaldır");
        var btnStyle = MarketWatchForm.AutoButton("Ayarlar...");
        var btnOk = MarketWatchForm.AutoButton("Tamam");
        var btnCancel = MarketWatchForm.AutoButton("İptal");
        btnOk.DialogResult = DialogResult.OK;
        btnCancel.DialogResult = DialogResult.Cancel;

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        left.Controls.Add(_editor);
        left.Controls.Add(btnAdd);
        left.Controls.Add(btnPine);
        left.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(EditorUi.S(290), 0), ForeColor = Theme.Muted,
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
        btnPine.Click += (_, _) =>
        {
            void AddPine(string name)
            {
                var o = Operand.PineOf(name);
                if (_items.Any(x => x.Op.Key() == o.Key())) return;
                _items.Add(IndicatorStyleForm.CreateWithDefaults(o, _items.Count));
                RefreshList();
                _list.SelectedIndex = _items.Count - 1;
            }
            using (var pe = new PineEditorForm(candles, AddPine)) pe.ShowDialog(this);
            _editor.ReloadKinds();
            RefreshList();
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

    /// <summary>
    /// Listenin genişliği: adlar "(gizli)" ekiyle birlikte kesilmeden sığar. Tüm yerleşik göstergeler baştan hesaba katılır ki
    /// gösterge ekledikçe pencere büyüyüp kaymasın. Çok uzun Pine adları için üst sınır vardır; onlar yana kaydırılarak okunur.
    /// </summary>
    private void FitListWidth()
    {
        int TextWidth(string s) => TextRenderer.MeasureText(s, Font).Width;
        int widest = IndicatorCatalog.All
            .Select(x => ChartKit.DisplayName(Operand.WithDefaults(x.Kind)) + HiddenSuffix)
            .Concat(_list.Items.Cast<string>())
            .Max(TextWidth);
        int extra = SystemInformation.VerticalScrollBarWidth + EditorUi.S(12);
        _list.Width = Math.Max(_list.Width, Math.Clamp(widest + extra, EditorUi.S(300), EditorUi.S(460)));
        _list.HorizontalExtent = _list.Items.Count == 0 ? 0 : _list.Items.Cast<string>().Max(TextWidth);
    }

    private void RefreshList()
    {
        _list.Items.Clear();
        foreach (var o in _items) _list.Items.Add(ChartKit.DisplayName(o.Op) + (o.Visible ? "" : HiddenSuffix));
        FitListWidth();
    }
}

/// <summary>Bir göstergenin parametreleri, görünürlüğü, çizgi renkleri ve kalınlığı.</summary>
public class IndicatorStyleForm : Form
{
    private readonly ChartIndicator _target;
    private readonly int _index;
    private readonly OperandEditor _editor = new("Gösterge ve parametreler");
    private readonly CheckBox _visible = new() { Text = "Grafikte göster", AutoSize = true };
    private readonly List<decimal> _widths = new();
    private readonly List<int> _opacities = new();
    private readonly FlowLayoutPanel _colorRows = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly List<Color> _colors = new();
    private readonly FlowLayoutPanel _fillRows = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly TableLayoutPanel _bandRows = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
    private readonly List<AreaFill> _fills;
    private string _kind;
    /// <summary>Bir göstergenin en fazla çizgi sayısı (Pine göstergelerinde plot sayısı 16'ya kadar).</summary>
    private const int MaxLines = 16;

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
        _widths.AddRange(Enumerable.Range(0, MaxLines).Select(k => Math.Clamp((decimal)target.WidthOf(k), 0.5m, 8m)));
        _opacities.AddRange(Enumerable.Range(0, MaxLines).Select(target.OpacityOf));
        _colors.AddRange(Enumerable.Range(0, MaxLines).Select(k => ColorFor(target, k, _index)));
        _fills = (target.Fills ?? ChartIndicator.DefaultFills(target.Op)).Select(f => f.Copy()).ToList();
        _kind = KindKey(target.Op);

        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        right.Controls.Add(_visible);
        right.Controls.Add(new Label { Text = "Çizgiler (renk, kalınlık, opaklık %):", AutoSize = true, Margin = new Padding(3, 8, 3, 2) });
        right.Controls.Add(_colorRows);
        right.Controls.Add(new Label { Text = "Alan boyama (iki çizgi arası ya da çizgi ile seviye arası):", AutoSize = true, Margin = new Padding(3, 10, 3, 2) });
        right.Controls.Add(_fillRows);
        var btnAddFill = MarketWatchForm.AutoButton("+ Alan ekle");
        btnAddFill.Click += (_, _) => AddFill();
        right.Controls.Add(btnAddFill);
        right.Controls.Add(new Label { Text = "Değer aralığı boyama (iki değer arası, bir değerin altı ya da üstü):", AutoSize = true, Margin = new Padding(3, 10, 3, 2) });
        right.Controls.Add(_bandRows);
        var btnAddBand = MarketWatchForm.AutoButton("+ Değer aralığı ekle");
        btnAddBand.Click += (_, _) =>
        {
            _fills.Add(AreaFill.NextRange(_fills, MarketWatchSettings.GuideLevels(_editor.Value)));
            BuildBandRows();
        };
        right.Controls.Add(btnAddBand);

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
        _editor.KindChanged += (_, _) => { BuildColorRows(); OnKindMaybeChanged(); };
        BuildFillRows();
        BuildBandRows();

        btnOk.Click += (_, _) => Apply();
        Theme.Attach(this);
    }

    private void BuildColorRows()
    {
        _colorRows.Controls.Clear();
        var ops = ChartKit.ExpandForChart(_editor.Value);
        for (int k = 0; k < ops.Count && k < MaxLines; k++)
        {
            int output = k;
            var info = IndicatorCatalog.For(ops[k]);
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
            var width = new NumericUpDown
            {
                Minimum = 0.5m, Maximum = 8, Increment = 0.5m, DecimalPlaces = 1, Width = EditorUi.S(66),
                Value = _widths[output], Margin = new Padding(6, 2, 2, 2)
            };
            width.ValueChanged += (_, _) => _widths[output] = width.Value;
            var opacity = new NumericUpDown
            {
                Minimum = 0, Maximum = 100, Increment = 5, Width = EditorUi.S(66),
                Value = _opacities[output], Margin = new Padding(6, 2, 2, 2)
            };
            opacity.ValueChanged += (_, _) => _opacities[output] = (int)opacity.Value;
            var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            r.Controls.Add(swatch);
            r.Controls.Add(new Label { Text = "Kalınlık", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(6, 6, 0, 0) });
            r.Controls.Add(width);
            r.Controls.Add(new Label { Text = "Opaklık %", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(6, 6, 0, 0) });
            r.Controls.Add(opacity);
            r.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(6, 6, 3, 0) });
            _colorRows.Controls.Add(r);
        }
    }

    private List<string> OutputNames()
    {
        var ops = ChartKit.ExpandForChart(_editor.Value);
        return ops.Select(o =>
        {
            var info = IndicatorCatalog.For(o);
            return o.Output < info.Outputs.Length ? info.Outputs[o.Output] : info.Name;
        }).ToList();
    }

    private static string KindKey(Operand o) => o.Kind == IndicatorKind.Pine ? "pine:" + o.Script : o.Kind.ToString();

    private void OnKindMaybeChanged()
    {
        var op = _editor.Value;
        string kind = KindKey(op);
        if (kind == _kind) return;
        _kind = kind;
        // yeni türün çizgileriyle uyuşmayan alanlar atılır; türün varsayılan alanı (Ichimoku bulutu) eklenir
        int n = ChartKit.ExpandForChart(_editor.Value).Count;
        _fills.RemoveAll(f => f.Band || f.From >= n || f.To >= n);   // değer aralıkları eski göstergenin ölçeğine göreydi
        if (_fills.Count == 0) _fills.AddRange(ChartIndicator.DefaultFills(op));
        BuildFillRows();
        BuildBandRows();
    }

    private void AddFill()
    {
        var names = OutputNames();
        var f = new AreaFill { From = 0, To = names.Count > 1 ? names.Count - 1 : -1 };
        if (f.To < 0)
        {
            var levels = MarketWatchSettings.GuideLevels(_editor.Value).ToList();
            if (levels.Count > 0) f.Level = levels[0];
        }
        _fills.Add(f);
        BuildFillRows();
    }

    /// <summary>Çizgi adı kutusu: ad sığacak kadar geniş; çok uzun adlar liste açılınca tam görünür.</summary>
    private static void FitCombo(ComboBox cb)
    {
        int w = EditorUi.WidestItem(cb);
        cb.Width = Math.Clamp(w, EditorUi.S(110), EditorUi.S(190));
        cb.DropDownWidth = Math.Max(cb.Width, w);
    }

    private void BuildFillRows()
    {
        _fillRows.SuspendLayout();
        foreach (Control c in _fillRows.Controls.Cast<Control>().ToList()) c.Dispose();
        _fillRows.Controls.Clear();
        var names = OutputNames();
        if (_fills.All(x => x.Band))
            _fillRows.Controls.Add(new Label { Text = "Boyalı alan yok.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 2, 3, 2) });

        foreach (var fill in _fills.Where(x => !x.Band))
        {
            var f = fill;
            var cmbFrom = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
            cmbFrom.Items.AddRange(names.ToArray<object>());
            FitCombo(cmbFrom);
            cmbFrom.SelectedIndex = Math.Clamp(f.From, 0, names.Count - 1);

            var cmbTo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
            cmbTo.Items.AddRange(names.ToArray<object>());
            cmbTo.Items.Add("Sabit seviye");
            FitCombo(cmbTo);
            cmbTo.SelectedIndex = f.To >= 0 && f.To < names.Count ? f.To : names.Count;

            var level = new NumericUpDown
            {
                Minimum = -1_000_000_000, Maximum = 1_000_000_000, DecimalPlaces = 2, Width = EditorUi.S(88),
                Value = (decimal)Math.Clamp(f.Level, -1e9, 1e9), Visible = f.To < 0
            };

            var up = ColorSwatch(f.UpColor, "Üstteyken rengi", hex => f.UpColor = hex);
            var down = ColorSwatch(f.DownColor, "Alttayken rengi", hex => f.DownColor = hex);

            var opacity = new NumericUpDown { Minimum = 0, Maximum = 100, Increment = 5, Width = EditorUi.S(66), Value = Math.Clamp(f.Opacity, 0, 100) };
            var btnDel = MarketWatchForm.AutoButton("✕");

            cmbFrom.SelectedIndexChanged += (_, _) => f.From = cmbFrom.SelectedIndex;
            cmbTo.SelectedIndexChanged += (_, _) =>
            {
                f.To = cmbTo.SelectedIndex >= names.Count ? -1 : cmbTo.SelectedIndex;
                level.Visible = f.To < 0;
            };
            level.ValueChanged += (_, _) => f.Level = (double)level.Value;
            opacity.ValueChanged += (_, _) => f.Opacity = (int)opacity.Value;
            btnDel.Click += (_, _) => { _fills.Remove(f); BuildFillRows(); };

            Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(3, 6, 2, 0) };
            var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            row1.Controls.AddRange(new Control[] { cmbFrom, L("ile"), cmbTo, level, btnDel });
            var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
            row2.Controls.AddRange(new Control[] { L("Üstteyken:"), up, L("Alttayken:"), down, L("Opaklık %:"), opacity });
            _fillRows.Controls.Add(row1);
            _fillRows.Controls.Add(row2);
        }
        _fillRows.ResumeLayout();
        Theme.ApplyTo(_fillRows);
    }

    /// <summary>Değer aralığı satırları. Sütunlar sabit: tek değerli satırlarda da renk ve opaklık hizalı kalır.</summary>
    private void BuildBandRows()
    {
        _bandRows.SuspendLayout();
        foreach (Control c in _bandRows.Controls.Cast<Control>().ToList()) c.Dispose();
        _bandRows.Controls.Clear();
        _bandRows.RowStyles.Clear();
        _bandRows.ColumnStyles.Clear();
        _bandRows.ColumnCount = 8;
        _bandRows.RowCount = 0;
        for (int i = 0; i < _bandRows.ColumnCount; i++)
            _bandRows.ColumnStyles.Add(i switch
            {
                2 => new ColumnStyle(SizeType.Absolute, EditorUi.S(18)),
                3 => new ColumnStyle(SizeType.Absolute, EditorUi.S(94)),
                _ => new ColumnStyle(SizeType.AutoSize)
            });

        Label L(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 0, 2, 0) };
        NumericUpDown Num(double v) => new()
        {
            Minimum = -1_000_000_000, Maximum = 1_000_000_000, DecimalPlaces = 2, Width = EditorUi.S(88),
            Value = (decimal)Math.Clamp(v, -1e9, 1e9), Anchor = AnchorStyles.Left
        };

        var bands = _fills.Where(x => x.Band).ToList();
        if (bands.Count == 0)
        {
            var none = new Label { Text = "Boyalı aralık yok.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 2, 3, 2) };
            _bandRows.Controls.Add(none, 0, 0);
            _bandRows.SetColumnSpan(none, _bandRows.ColumnCount);
        }
        for (int i = 0; i < bands.Count; i++)
        {
            var f = bands[i];
            var kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left };
            kind.Items.AddRange(new object[] { "Arası", "Altı", "Üstü" });
            kind.Width = EditorUi.WidestItem(kind);
            kind.SelectedIndex = f.Min == null ? 1 : f.Max == null ? 2 : 0;

            var first = Num(f.Min ?? f.Max ?? 0);
            var second = Num(f.Max ?? f.Min ?? 0);
            var dash = L("–");
            var opacity = new NumericUpDown { Minimum = 0, Maximum = 100, Increment = 5, Width = EditorUi.S(66), Value = Math.Clamp(f.Opacity, 0, 100), Anchor = AnchorStyles.Left };
            var color = ColorSwatch(f.UpColor, "Aralığın rengi", hex => f.UpColor = f.DownColor = hex);
            color.Anchor = AnchorStyles.Left;
            var btnDel = MarketWatchForm.AutoButton("✕");
            btnDel.Anchor = AnchorStyles.Left;

            void Store()
            {
                double a = (double)first.Value, b = (double)second.Value;
                f.Min = kind.SelectedIndex == 1 ? null : a;
                f.Max = kind.SelectedIndex switch { 0 => b, 1 => a, _ => null };
                second.Visible = dash.Visible = kind.SelectedIndex == 0;
            }
            Store();
            kind.SelectedIndexChanged += (_, _) => Store();
            first.ValueChanged += (_, _) => Store();
            second.ValueChanged += (_, _) => Store();
            opacity.ValueChanged += (_, _) => f.Opacity = (int)opacity.Value;
            btnDel.Click += (_, _) => { _fills.Remove(f); BuildBandRows(); };

            var cells = new Control[] { kind, first, dash, second, color, L("Opaklık %:"), opacity, btnDel };
            _bandRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int c = 0; c < cells.Length; c++) _bandRows.Controls.Add(cells[c], c, i);
        }
        _bandRows.ResumeLayout();
        Theme.ApplyTo(_bandRows);
    }

    private Button ColorSwatch(string hex, string tip, Action<string> set)
    {
        Color c;
        try { c = ColorTranslator.FromHtml(hex); } catch { c = Color.Gray; }
        var b = new Button
        {
            Text = "", Width = 40, Height = 22, FlatStyle = FlatStyle.Flat,
            BackColor = c, Tag = Theme.KeepColorTag, Cursor = Cursors.Hand, Margin = new Padding(2, 2, 4, 2)
        };
        new ToolTip().SetToolTip(b, tip);
        b.Click += (_, _) =>
        {
            using var cd = new ColorDialog { Color = b.BackColor, FullOpen = true };
            if (cd.ShowDialog(this) != DialogResult.OK) return;
            b.BackColor = cd.Color;
            set($"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}");
        };
        return b;
    }

    /// <summary>Elle yazılıp kutudan çıkılmadan Tamam'a / Enter'a basılan sayıları da işler (Value okununca metin çözülür).</summary>
    private static void CommitTypedNumbers(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            if (c is NumericUpDown n) _ = n.Value;
            else CommitTypedNumbers(c);
        }
    }

    private void Apply()
    {
        CommitTypedNumbers(this);
        var op = _editor.Value;
        _target.Op = op;
        _target.Visible = _visible.Checked;
        int lines = ChartKit.ExpandForChart(op).Count;
        _target.Widths = _widths.Take(lines).Select(w => (float)w).ToList();
        _target.Opacities = _opacities.Take(lines).ToList();
        _target.Width = (float)_widths[0];
        int n = ChartKit.ExpandForChart(op).Count;
        _target.Colors = _colors.Take(n).Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}").ToList();
        _target.Fills = _fills.Where(f => f.Band || (f.From >= 0 && f.From < n && f.To < n && f.To != f.From)).Select(f => f.Copy()).ToList();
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
        var pine = op.Kind == IndicatorKind.Pine ? PineLibrary.Script(op.Script) : null;
        return new ChartIndicator
        {
            Op = op,
            Fills = ChartIndicator.DefaultFills(op),
            Colors = Enumerable.Range(0, n).Select(k =>
            {
                // Pine: script'te sabit renk verilmişse o renk
                if (pine != null && k < pine.Plots.Count && pine.Plots[k].Color != null) return pine.Plots[k].Color!;
                var c = ChartKit.DefaultColor(index * 3 + k).ToSDColor();
                return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }).ToList()
        };
    }

    public static ChartIndicator Copy(ChartIndicator x) => new()
    {
        Op = x.Op.Clone(),
        Visible = x.Visible,
        Width = x.Width,
        Widths = x.Widths.ToList(),
        Opacities = x.Opacities.ToList(),
        Colors = x.Colors.ToList(),
        Fills = x.Fills?.Select(f => f.Copy()).ToList()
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
