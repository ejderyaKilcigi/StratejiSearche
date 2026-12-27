using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// "Paper / Canlı" sekmesi: aynı anda birden fazla işlem (her biri kendi coin'i, zaman dilimi, stratejisi ve sanal bakiyesiyle)
/// canlı Binance mumlarıyla çalışır. Üstteki tabloda bütün işlemler görünür; seçilen işlemin grafiği, işlemleri ve borsa
/// emirleri altta açılır. Yeni işlem, üst çubuktaki ayarlarla başlar; borsaya emir isteğe bağlıdır
/// (bkz. Form1.Testnet.cs, Form1.Live.cs).
/// </summary>
public partial class Form1
{
    private const int MaxRunningDeals = 20;
    private const string PaperHint = "Üstteki alanlardan coin, zaman dilimi, strateji, kaldıraç ve stop/hedefi seç, 'Yeni işlem başlat'a bas. " +
                                     "Sonra başka coin ve strateji seçip yenisini ekleyebilirsin; çalışanlar etkilenmez.";

    private Button btnPaperStart = null!, btnPaperStop = null!, btnPaperStopAll = null!, btnPaperRemove = null!;
    private NumericUpDown numPaperCapital = null!;
    private Label lblPaperMsg = null!, lblPaperTotal = null!, lblPaperStatus = null!;
    private DataGridView gridDeals = null!, gridPaperTrades = null!;
    private ListBox lstPaperLog = null!;
    private CheckBox chkLogSelected = null!;
    private TabControl _dealTabs = null!;
    private TabPage _pageLog = null!;
    private const string LogTabText = "Olay günlüğü";

    private readonly List<PaperDeal> _deals = new();
    private readonly List<DealLogItem> _dealLog = new();   // en yeni en başta
    private PaperDeal? _sel;
    private bool _startingDeal;

    private sealed record DealLogItem(PaperDeal Deal, string Text)
    {
        public override string ToString() => Text;
    }

    private static readonly (string Header, float Weight, int Min)[] DealColumns =
    {
        ("Durum", 9, 78), ("Coin", 9, 78), ("Zaman", 5, 50), ("Strateji", 16, 110), ("Kaldıraç", 6, 62), ("Emir", 13, 90),
        ("Pozisyon", 7, 66), ("Giriş", 8, 74), ("Fiyat", 8, 74), ("Açık K/Z", 8, 64), ("Sermaye", 9, 74), ("Getiri %", 7, 62), ("İşlem", 5, 48)
    };

    private TabPage BuildPaperTab()
    {
        var tab = new TabPage("Paper Trading");

        // 1. satır: işlem düğmeleri
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 6, 6, 0) };
        btnPaperStart = MarketWatchForm.AutoButton("▶ Yeni işlem başlat");
        btnPaperStart.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        btnPaperStop = MarketWatchForm.AutoButton("■ Seçileni durdur");
        btnPaperStopAll = MarketWatchForm.AutoButton("■ Tümünü durdur");
        btnPaperRemove = MarketWatchForm.AutoButton("Listeden kaldır");
        numPaperCapital = new NumericUpDown { Minimum = 100, Maximum = 100_000_000, Value = 10_000, Increment = 1000, Width = 100, ThousandsSeparator = true, Margin = new Padding(3, 6, 12, 3) };
        lblPaperTotal = new Label { AutoSize = true, Margin = new Padding(12, 9, 3, 0) };
        top.Controls.Add(new Label { Text = "Sanal bakiye (USDT):", AutoSize = true, Margin = new Padding(3, 9, 3, 0) });
        top.Controls.Add(numPaperCapital);
        top.Controls.AddRange(new Control[] { btnPaperStart, btnPaperStop, btnPaperStopAll, btnPaperRemove, lblPaperTotal });
        var tip = new ToolTip();
        tip.SetToolTip(numPaperCapital, "Yeni başlatılacak işlemin kendi sanal bakiyesi. Her işlemin bakiyesi ayrıdır.");
        tip.SetToolTip(btnPaperStart, "Üst çubukta seçili coin, zaman dilimi, strateji ve risk ayarlarıyla yeni bir işlem ekler.");
        tip.SetToolTip(btnPaperRemove, "Durdurulmuş işlemi tablodan siler (günlük dosyası klasörde kalır).");

        // 2. satır: yeni işlemin emirleri nereye gitsin (testnet / canlı hesap / acil kapat)
        var orders = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(6, 0, 6, 0) };
        orders.Controls.Add(new Label { Text = "Yeni işlemin emirleri:", AutoSize = true, Margin = new Padding(3, 9, 6, 0) });
        AddTestnetControls(orders);

        lblPaperMsg = new Label { Dock = DockStyle.Top, AutoSize = false, Height = Font.Height + 8, AutoEllipsis = true, Padding = new Padding(8, 3, 8, 0), ForeColor = Theme.Muted, Text = PaperHint };

        // İşlem tablosu
        gridDeals = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        foreach (var (h, w, min) in DealColumns)
            gridDeals.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, MinimumWidth = LogicalToDeviceUnits(min) });
        gridDeals.SelectionChanged += (_, _) => SelectDeal(gridDeals.SelectedRows.Count > 0 ? gridDeals.SelectedRows[0].Tag as PaperDeal : null);

        lblPaperStatus = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, AutoEllipsis = true, Font = new Font("Segoe UI", 9.5F), Padding = new Padding(8, 4, 8, 0)
        };
        lblPaperStatus.Height = lblPaperStatus.Font.Height * 2 + 8;

        gridPaperTrades = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        lstPaperLog = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false };

        var logBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(3, 2, 3, 2) };
        chkLogSelected = new CheckBox { Text = "Yalnızca seçili işlem", AutoSize = true, Margin = new Padding(3, 2, 3, 0) };
        chkLogSelected.CheckedChanged += (_, _) => RebuildDealLog();
        logBar.Controls.Add(chkLogSelected);
        logBar.Controls.Add(new Label { Text = "Saatler yerel. En yeni olay en üstte.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(12, 3, 3, 3) });

        // Seçili işlemin ayrıntısı sekmelerde: her biri bütün alanı kullanır, küçük ekranda da sıkışmaz
        _dealTabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 4) };
        TabPage Page(string text, params Control[] controls)
        {
            var p = new TabPage(text);
            p.Controls.AddRange(controls);
            _dealTabs.TabPages.Add(p);
            return p;
        }
        Page("Grafik", BuildPaperChart());
        Page("Sanal işlemler", gridPaperTrades);
        Page("Borsa emirleri", BuildTestnetPanel());
        _pageLog = Page(LogTabText, lstPaperLog, logBar);
        _dealTabs.SelectedIndexChanged += (_, _) => { if (_dealTabs.SelectedTab == _pageLog) _pageLog.Text = LogTabText; };

        // Üstte işlem tablosu, altta ayrıntı (aradaki çizgi sürüklenebilir)
        var main = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel1 };
        main.Panel1.Controls.Add(gridDeals);
        main.Panel2.Controls.Add(_dealTabs);
        main.Panel2.Controls.Add(lblPaperStatus);
        tab.Layout += (_, _) =>
        {
            if (main.Tag != null || main.Height < 300) return;
            main.Tag = true;
            main.SplitterDistance = Math.Min(main.Height / 2, gridDeals.ColumnHeadersHeight + gridDeals.RowTemplate.Height * 4 + 6);
        };

        tab.Controls.Add(main);
        tab.Controls.Add(lblPaperMsg);
        tab.Controls.Add(orders);
        tab.Controls.Add(top);

        btnPaperStart.Click += async (_, _) => await StartDealAsync();
        btnPaperStop.Click += async (_, _) => { if (_sel != null) await StopDealAsync(_sel); };
        btnPaperStopAll.Click += async (_, _) => await StopAllDealsAsync();
        btnPaperRemove.Click += (_, _) => { if (_sel is { State: DealState.Stopped }) RemoveDeal(_sel); };
        FormClosing += (_, _) => ShutdownDeals();

        ShowSelectedDeal();
        return tab;
    }

    // ---------------------------------------------------------------- başlat / durdur

    private void PaperMessage(string text, bool error = false)
    {
        lblPaperMsg.Text = text;
        lblPaperMsg.ForeColor = error ? Theme.Negative : Theme.Muted;
    }

    /// <summary>Üst çubuktaki ayarlarla yeni işlem ekler ve başlatır. Çalışan işlemlere dokunmaz.</summary>
    private async Task StartDealAsync()
    {
        if (_startingDeal) return;
        if (cmbStrategy.SelectedItem is not StrategyDefinition def)
        {
            MessageBox.Show(this, "Önce bir strateji seç.");
            return;
        }
        if (_deals.Count(d => d.State != DealState.Stopped) >= MaxRunningDeals)
        {
            PaperMessage($"Aynı anda en fazla {MaxRunningDeals} işlem çalışabilir. Yenisi için birini durdur.", error: true);
            return;
        }

        _startingDeal = true;
        UpdateDealButtons();
        PaperDeal? deal = null;
        try
        {
            // Ayarlar tıklama anında okunur: veri yüklenirken üst çubuk değişse de bu işlem etkilenmez
            var target = chkLive.Checked ? DealTarget.Live : chkTestnet.Checked ? DealTarget.Testnet : DealTarget.Virtual;
            string symbol = CurrentSymbol;
            if (AssetCatalog.Classify(symbol) != AssetSource.Binance)
            {
                PaperMessage($"{symbol}: burada yalnızca kripto çiftleri (ör. BTCUSDT) çalışır. Hisseleri Backtest ve Optimizasyon ile test edebilirsin.", error: true);
                return;
            }
            string interval = (string)cmbInterval.SelectedItem!;
            var (span, perYear) = Intervals[interval];
            var settings = ReadSettings(perYear);
            settings.InitialCapital = numPaperCapital.Value;
            int days = (int)numDays.Value;

            PaperMessage($"{symbol}: geçmiş veri yükleniyor (göstergeleri ısıtmak için)...");
            var progress = new Progress<string>(msg => { if (_startingDeal) PaperMessage($"{symbol}: {msg}"); });
            var history = await _repo.GetCandlesAsync(symbol, interval, DateTime.UtcNow.AddDays(-days), progress);
            if (history.Count < 200)
            {
                PaperMessage($"{symbol}: yeterli geçmiş veri yok. Gün sayısını artır.", error: true);
                return;
            }

            deal = AddDeal(def, symbol, interval, span, settings, history, target);
            PaperMessage($"{symbol}: başlatılıyor...");
            if (!await ConnectExchangeAsync(deal))
            {
                RemoveDeal(deal);
                PaperMessage($"{symbol}: işlem başlatılmadı (borsa ayarı, sınırı ya da onayı).", error: true);
                return;
            }

            var d = deal;
            d.Runner = new PaperTradingRunner(d.Session, new BinanceLiveCandleSource(), span);
            d.Runner.StatusChanged += st => OnUi(() => OnDealStatus(d, st));
            d.Runner.StatusChanged += d.ForwardStatus;   // pozisyon değişince borsaya emir
            d.Runner.Warning += e => OnUi(() => AddDealLog(d, e));
            AddDealLog(d, PaperEventKind.Info, $"Başladı: {def.Name} | {settings.Leverage}x | bakiye {settings.InitialCapital:N0} | günlük: {d.Runner.LogPath}");
            StartTelegram(d, $"Paper trading başladı. {settings.Leverage}x kaldıraç, sanal bakiye {settings.InitialCapital:N0}.");

            d.State = DealState.Running;
            d.RunTask = Task.Run(() => d.Runner.RunAsync(d.Cts.Token));
            OnDealStatus(d, d.Session.GetStatus());
            PaperMessage($"{d.Title} · {def.Name} başladı. İlk karar, bundan sonra kapanan ilk mumda verilir. Yeni işlem için başka coin / strateji seçip tekrar başlat.");
        }
        catch (Exception ex)
        {
            PaperMessage("Hata: " + ex.Message, error: true);
            if (deal != null)
            {
                await StopExchangeAsync(deal, askClose: false);
                RemoveDeal(deal);
            }
        }
        finally
        {
            _startingDeal = false;
            UpdateDealButtons();
        }
    }

    /// <summary>İşlemi oluşturur, tabloya ekler ve seçer (henüz veri döngüsü ve borsa bağlantısı yok).</summary>
    private PaperDeal AddDeal(StrategyDefinition def, string symbol, string interval, TimeSpan span, BacktestSettings settings,
        IEnumerable<Candle> history, DealTarget target)
    {
        var d = new PaperDeal
        {
            Def = ParameterSweep.Clone(def), Settings = settings, Span = span, Target = target,
            Session = new PaperTradingSession(def, symbol, interval, span, settings, history)
        };
        d.Session.EventRaised += e => OnUi(() => AddDealLog(d, e));
        _deals.Add(d);
        var row = gridDeals.Rows[gridDeals.Rows.Add()];   // dizinle alınır: Add'e verilen satır paylaşımlı kalabilir
        row.Tag = d;
        d.Row = row;
        UpdateDealRow(d, d.Session.GetStatus());
        gridDeals.ClearSelection();
        gridDeals.CurrentCell = row.Cells[0];
        row.Selected = true;
        SelectDeal(d);
        return d;
    }

    private async Task StopDealAsync(PaperDeal d)
    {
        if (d.State != DealState.Running) return;
        d.State = DealState.Stopping;
        d.Cts.Cancel();
        RefreshDeal(d);
        if (d.RunTask != null)
        {
            try { await d.RunTask; } catch { /* iptal */ }
        }
        d.Session.Stop(DateTime.UtcNow);
        await StopExchangeAsync(d, askClose: true);

        var st = d.Session.GetStatus();
        d.State = DealState.Stopped;
        string summary = $"Son bakiye {st.Cash:N2} (getiri %{(st.Cash / st.InitialCapital - 1) * 100:F2}), {st.TradeCount} işlem.";
        AddDealLog(d, PaperEventKind.Info, "Durduruldu. " + summary);
        RefreshDeal(d);

        if (d.Telegram is { } tg)
        {
            d.Telegram = null;
            tg.Enqueue(TelegramNotifier.Format(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info, "Paper trading durduruldu. " + summary),
                d.Symbol, d.Interval, d.Def.Name));
            await tg.DisposeAsync();
        }
    }

    private async Task StopAllDealsAsync()
    {
        var running = _deals.Where(d => d.State == DealState.Running).ToList();
        if (running.Count == 0) return;
        if (MessageBox.Show(this, $"Çalışan {running.Count} işlem durdurulacak:\n{string.Join("\n", running.Select(d => $"• {d.Title} · {d.Def.Name}"))}" +
                "\n\nBorsada açık pozisyonu olanlar için kapatılsın mı diye ayrıca sorulur.\nDevam edilsin mi?",
                "Tümünü durdur", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        foreach (var d in running) d.Cts.Cancel();   // sorulara cevap beklenirken hiçbiri yeni işlem açmasın
        foreach (var d in running) await StopDealAsync(d);
    }

    /// <summary>İşlemi tablodan ve günlükten siler (durmuş ya da hiç başlayamamış olmalı).</summary>
    private void RemoveDeal(PaperDeal d)
    {
        _deals.Remove(d);
        if (d.State == DealState.Stopped) _dealLog.RemoveAll(x => x.Deal == d);   // başlayamayanın hata satırları kalsın
        if (d.Row != null) gridDeals.Rows.Remove(d.Row);
        if (_sel == d) SelectDeal(gridDeals.SelectedRows.Count > 0 ? gridDeals.SelectedRows[0].Tag as PaperDeal : null);
        RebuildDealLog();
        UpdateDealTotals();
        UpdateDealButtons();
    }

    /// <summary>Uygulama kapanırken: bütün işlemler durur. Borsadaki koruma emirleri yerinde kalır.</summary>
    private void ShutdownDeals()
    {
        foreach (var d in _deals) { d.Forward = false; d.Cts.Cancel(); }
        var jobs = _deals.Where(d => d.Executor != null && d.ExchangeActive).Select(d => d.Executor!).Select(x => Task.Run(() => x.DisposeAsync().AsTask()))
            .Concat(_deals.Where(d => d.Telegram != null).Select(d => d.Telegram!).Select(x => Task.Run(() => x.DisposeAsync().AsTask()))).ToArray();
        if (jobs.Length == 0) return;
        try { Task.WaitAll(jobs, TimeSpan.FromSeconds(5)); } catch (AggregateException) { /* kapanıyor */ }
    }

    /// <summary>Ayarlarda açıksa işlemin Telegram göndericisini kurar.</summary>
    private void StartTelegram(PaperDeal d, string startMessage)
    {
        var opts = TelegramSettingsStore.Load();
        if (!opts.Enabled || !opts.IsConfigured)
        {
            AddDealLog(d, PaperEventKind.Info, "Telegram bildirimleri kapalı (⚙ Ayarlar > Telegram bildirimleri ile açabilirsin).");
            return;
        }

        var tg = new TelegramNotifier(opts.BotToken, opts.ChatId);
        tg.Error += msg => OnUi(() => AddDealLog(d, PaperEventKind.Warning, msg));
        void Forward(PaperEvent e)
        {
            if (opts.Wants(e.Kind)) tg.Enqueue(TelegramNotifier.Format(e, d.Symbol, d.Interval, d.Def.Name));
        }
        d.Session.EventRaised += Forward;
        d.Runner!.Warning += Forward;
        if (d.Executor != null) d.Executor.EventRaised += Forward;   // borsa emirleri de bildirilir
        d.Telegram = tg;

        tg.Enqueue(TelegramNotifier.Format(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info, startMessage), d.Symbol, d.Interval, d.Def.Name));
        AddDealLog(d, PaperEventKind.Info, "Telegram bildirimleri açık.");
    }

    private void OnUi(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch (InvalidOperationException) { /* form kapanıyor */ }
    }

    // ---------------------------------------------------------------- olay günlüğü

    private void AddDealLog(PaperDeal d, PaperEventKind kind, string message) => AddDealLog(d, new PaperEvent(DateTime.UtcNow, kind, message));

    private void AddDealLog(PaperDeal d, PaperEvent e)
    {
        string icon = e.Kind switch
        {
            PaperEventKind.Signal => "📣",
            PaperEventKind.Open => "▶",
            PaperEventKind.Close => "■",
            PaperEventKind.Warning => "⚠",
            _ => "•"
        };
        var item = new DealLogItem(d, $"{e.TimeUtc.ToLocalTime():dd.MM HH:mm:ss}  {d.Title}  {icon} {e.Message}");
        _dealLog.Insert(0, item);
        if (_dealLog.Count > 2000) _dealLog.RemoveAt(_dealLog.Count - 1);
        if (!chkLogSelected.Checked || d == _sel)
        {
            lstPaperLog.Items.Insert(0, item);
            if (lstPaperLog.Items.Count > 2000) lstPaperLog.Items.RemoveAt(lstPaperLog.Items.Count - 1);
        }
        if (e.Kind == PaperEventKind.Warning && _dealTabs.SelectedTab != _pageLog) _pageLog.Text = LogTabText + " ⚠";   // uyarı gözden kaçmasın
        if (e.Kind == PaperEventKind.Close && d == _sel) ShowDealTrades();
    }

    private void RebuildDealLog()
    {
        lstPaperLog.BeginUpdate();
        lstPaperLog.Items.Clear();
        lstPaperLog.Items.AddRange(_dealLog.Where(x => !chkLogSelected.Checked || x.Deal == _sel).ToArray<object>());
        lstPaperLog.EndUpdate();
    }

    // ---------------------------------------------------------------- tablo ve seçili işlem

    private static string Px(decimal p) => p.ToString(Math.Abs(p) >= 1 ? "0.####" : "0.########");

    private static string StateText(PaperDeal d) => d.State switch
    {
        DealState.Starting => "Başlıyor",
        DealState.Running => "● Çalışıyor",
        DealState.Stopping => "Duruyor",
        _ => "Durdu"
    };

    private void OnDealStatus(PaperDeal d, PaperStatus st)
    {
        if (!_deals.Contains(d)) return;
        UpdateDealRow(d, st);
        UpdateDealTotals();
        _ = RefreshExchangeStatusAsync(d);
        if (d == _sel) { ShowDealStatus(d, st); RedrawPaperChartSafe(); }
        UpdateDealButtons();
    }

    private void RefreshDeal(PaperDeal d) => OnDealStatus(d, d.Session.GetStatus());

    private static void UpdateDealRow(PaperDeal d, PaperStatus st)
    {
        if (d.Row == null) return;
        decimal ret = (st.Equity / st.InitialCapital - 1) * 100, open = st.Equity - st.Cash;
        void Set(int i, string text, Color? color = null)
        {
            var c = d.Row.Cells[i];
            if (!Equals(c.Value, text)) c.Value = text;
            c.Style.ForeColor = color ?? Color.Empty;
        }
        Color? Sign(decimal v) => v > 0 ? Theme.Positive : v < 0 ? Theme.Negative : null;

        Set(0, st.Busted ? "Bakiye bitti" : StateText(d), st.Busted ? Theme.Negative : d.State == DealState.Running ? Theme.Positive : Theme.Muted);
        Set(1, d.Symbol);
        Set(2, d.Interval);
        Set(3, d.Def.Name);
        Set(4, $"{d.Settings.Leverage:0.#}x");
        Set(5, d.TargetText, d.IsRealMoney && d.ExchangeActive ? Theme.Negative : null);
        Set(6, st.Direction == 0 ? "-" : st.Direction > 0 ? "Long" : "Short", Sign(st.Direction));
        Set(7, st.Direction == 0 ? "-" : Px(st.EntryPrice));
        Set(8, Px(st.LastPrice));
        Set(9, st.Direction == 0 ? "-" : open.ToString("N2"), Sign(open));
        Set(10, st.Equity.ToString("N2"));
        Set(11, ret.ToString("0.00"), Sign(ret));
        Set(12, st.TradeCount.ToString());
    }

    private void UpdateDealTotals()
    {
        if (_deals.Count == 0) { lblPaperTotal.Text = ""; return; }
        var all = _deals.Select(d => d.Session.GetStatus()).ToList();
        decimal pnl = all.Sum(s => s.Equity - s.InitialCapital);
        lblPaperTotal.Text = $"{_deals.Count(d => d.State == DealState.Running)} işlem çalışıyor  ·  toplam sanal K/Z {pnl:N2} USDT";
        lblPaperTotal.ForeColor = pnl >= 0 ? Theme.Positive : Theme.Negative;
    }

    private void UpdateDealButtons()
    {
        btnPaperStart.Enabled = !_startingDeal && !_emergencyRunning;
        btnPaperStop.Enabled = _sel is { State: DealState.Running };
        btnPaperStopAll.Enabled = _deals.Any(d => d.State == DealState.Running);
        btnPaperRemove.Enabled = _sel is { State: DealState.Stopped };
    }

    private void SelectDeal(PaperDeal? d)
    {
        if (d == _sel) return;
        _sel = d;
        ShowSelectedDeal();
    }

    /// <summary>Tabloda seçilen işlemin durumunu, grafiğini, işlemlerini ve borsa emirlerini gösterir.</summary>
    private void ShowSelectedDeal()
    {
        ShowDealTrades();
        RefreshTestnetGrid();
        ShowExchangeText();
        if (chkLogSelected.Checked) RebuildDealLog();
        UpdateDealButtons();
        if (_sel == null)
        {
            lblPaperStatus.Text = "Seçili işlem yok. Bir işlem başlatınca ya da tablodan seçince ayrıntısı burada görünür.";
            lblPaperStatus.ForeColor = Theme.Muted;
            ClearPaperChart();
            return;
        }
        ShowDealStatus(_sel, _sel.Session.GetStatus());
        chkPaperFollow.Checked = true;   // yeni seçilen coin'in son mumlarına git
        RedrawPaperChartSafe();
        _ = RefreshExchangeStatusAsync(_sel);
    }

    private void ShowDealTrades()
    {
        gridPaperTrades.DataSource = _sel?.Session.Trades.Reverse().Select(t => new
        {
            Giriş = t.EntryTime.ToLocalTime(),
            Çıkış = t.ExitTime.ToLocalTime(),
            Yön = t.Direction == 1 ? "Long" : "Short",
            GirişFiyatı = Math.Round(t.EntryPrice, t.EntryPrice >= 1 ? 4 : 8),
            ÇıkışFiyatı = Math.Round(t.ExitPrice, t.ExitPrice >= 1 ? 4 : 8),
            Kâr = Math.Round(t.Pnl, 2),
            Funding = Math.Round(-t.Funding, 2),
            Sebep = t.ExitReason
        }).ToList();
    }

    private void ShowDealStatus(PaperDeal d, PaperStatus st)
    {
        var s = d.Settings;
        string pos = st.Direction == 0
            ? "Pozisyon yok"
            : $"{PaperTradingSession.DirText(st.Direction)} @ {Px(st.EntryPrice)}" +
              (st.StopPrice > 0 ? $", stop {Px(st.StopPrice)}" : "") +
              (st.TakeProfitPrice > 0 ? $", hedef {Px(st.TakeProfitPrice)}" : "") +
              (st.LiquidationPrice > 0 ? $", likidasyon {Px(st.LiquidationPrice)}" : "");
        lblPaperStatus.Text =
            $"{d.Title}  ·  {d.Def.Name}  ·  {s.Leverage:0.#}x" +
            (s.StopLossPct > 0 ? $", stop %{s.StopLossPct * 100:0.##}" : "") + (s.TakeProfitPct > 0 ? $", hedef %{s.TakeProfitPct * 100:0.##}" : "") +
            $"  ·  son kapanan mum {(st.LastClosedBar == default ? "-" : st.LastClosedBar.ToLocalTime().ToString("dd.MM HH:mm"))}  ·  bakiye {st.Cash:N2}\n" +
            $"{pos}  ·  güncel karar: {PaperTradingSession.DirText(st.PendingTarget)}" + (st.Busted ? "  ·  BAKİYE SIFIRLANDI" : "");
        lblPaperStatus.ForeColor = st.Equity >= st.InitialCapital ? Theme.Positive : Theme.Negative;
    }

    private void RedrawPaperChartSafe()
    {
        try { RedrawPaperChart(); }
        catch (Exception ex) { plotPaper.Plot.Title("Grafik çizilemedi: " + ex.Message); plotPaper.Refresh(); }
    }
}
