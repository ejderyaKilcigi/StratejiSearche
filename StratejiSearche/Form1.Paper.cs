using System.Diagnostics;
using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

/// <summary>
/// "Paper Trading" sekmesi: seçili stratejiyi canlı Binance mumlarıyla, sanal bakiyeyle çalıştırır.
/// Ayarlar üst çubuktan alınır. Gerçek hesaba emir göndermez; isteğe bağlı olarak Binance TEST hesabına
/// emir gönderebilir (bkz. Form1.Testnet.cs).
/// </summary>
public partial class Form1
{
    private Button btnPaperStart = null!, btnPaperStop = null!;
    private NumericUpDown numPaperCapital = null!;
    private Label lblPaperStatus = null!;
    private DataGridView gridPaperTrades = null!;
    private ListBox lstPaperLog = null!;

    private PaperTradingSession? _paper;
    private StrategyDefinition? _paperDef;
    private PaperTradingRunner? _paperRunner;
    private CancellationTokenSource? _paperCts;
    private Task? _paperTask;
    private TelegramNotifier? _telegram;

    private TabPage BuildPaperTab()
    {
        var tab = new TabPage("Paper Trading");

        // 1. satır: oturum (başlat / durdur / sanal bakiye)
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 6, 6, 0) };
        btnPaperStart = MarketWatchForm.AutoButton("▶ Başlat");
        btnPaperStop = MarketWatchForm.AutoButton("■ Durdur");
        btnPaperStop.Enabled = false;
        numPaperCapital = new NumericUpDown { Minimum = 100, Maximum = 100_000_000, Value = 10_000, Increment = 1000, Width = 100, ThousandsSeparator = true, Margin = new Padding(3, 6, 3, 3) };
        top.Controls.Add(btnPaperStart);
        top.Controls.Add(btnPaperStop);
        top.Controls.Add(new Label { Text = "Sanal bakiye (USDT):", AutoSize = true, Margin = new Padding(12, 9, 3, 0) });
        top.Controls.Add(numPaperCapital);
        top.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Theme.Muted,
            Margin = new Padding(12, 9, 3, 0),
            Text = "Sembol, zaman dilimi, strateji, kaldıraç, stop/hedef, funding ve yönler üstteki alanlardan alınır. Telegram ve günlük klasörü: ⚙ Ayarlar."
        });

        // 2. satır: borsaya emir (testnet / canlı hesap / acil kapat) ayrı bir kutuda
        var orders = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0), Padding = new Padding(0, 2, 0, 2) };
        AddTestnetControls(orders);
        orders.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Theme.Muted,
            Margin = new Padding(12, 9, 3, 0),
            Text = "İkisi de işaretli değilse hiçbir emir gönderilmez."
        });
        var ordersBox = new GroupBox { Text = "Borsaya emir", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 2, 6, 4) };
        orders.Dock = DockStyle.Fill;
        ordersBox.Controls.Add(orders);
        var ordersHost = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 2, 8, 4) };
        ordersHost.Controls.Add(ordersBox);

        lblPaperStatus = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 76,
            Padding = new Padding(8, 4, 8, 0),
            Font = new Font("Segoe UI", 9.5F),
            Text = "Durdu. Strateji ve ayarları seçip 'Başlat'a bas. İlk karar, başlattıktan sonra kapanan ilk mumda verilir."
        };

        gridPaperTrades = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        lstPaperLog = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false };

        // Alt kısım: solda sanal işlemler, sağda olay günlüğü
        var bottom = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        var tradeTabs = new TabControl { Dock = DockStyle.Fill };
        var pageVirtual = new TabPage("Sanal işlemler");
        pageVirtual.Controls.Add(gridPaperTrades);
        var pageTestnet = new TabPage("Borsa emirleri");
        pageTestnet.Controls.Add(BuildTestnetPanel());
        tradeTabs.TabPages.Add(pageVirtual);
        tradeTabs.TabPages.Add(pageTestnet);
        bottom.Panel1.Controls.Add(tradeTabs);
        bottom.Panel2.Controls.Add(lstPaperLog);
        bottom.Panel2.Controls.Add(new Label { Text = "Olay günlüğü (saatler yerel)", Dock = DockStyle.Top, Height = 20 });

        // Orta: canlı grafik, alt: işlemler + günlük (alt kısım pencere büyüyünce sabit kalır)
        var main = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            FixedPanel = FixedPanel.Panel2
        };
        main.Panel1.Controls.Add(BuildPaperChart());
        main.Panel2.Controls.Add(bottom);
        tab.Layout += (_, _) =>
        {
            // İlk yerleşimde: alt kısım ~230 px, işlemler tablosu genişliğin %60'ı
            if (main.Tag != null || main.Height < 400) return;
            main.Tag = true;
            main.SplitterDistance = main.Height - 230;
            bottom.SplitterDistance = (int)(bottom.Width * 0.6);
        };

        tab.Controls.Add(main);
        tab.Controls.Add(lblPaperStatus);
        tab.Controls.Add(ordersHost);
        tab.Controls.Add(top);

        btnPaperStart.Click += async (_, _) => await StartPaperAsync();
        btnPaperStop.Click += async (_, _) => await StopPaperAsync();
        FormClosing += (_, _) =>
        {
            _paperCts?.Cancel();
            var tn = _testnet;
            _testnet = null;
            if (tn != null) Task.Run(() => tn.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
            var tg = _telegram;
            if (tg != null) Task.Run(() => tg.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
        };

        return tab;
    }

    private async Task StartPaperAsync()
    {
        if (cmbStrategy.SelectedItem is not StrategyDefinition def)
        {
            MessageBox.Show("Önce bir strateji seç.");
            return;
        }

        btnPaperStart.Enabled = false;
        try
        {
            string symbol = CurrentSymbol;
            if (AssetCatalog.Classify(symbol) != AssetSource.Binance)
            {
                lblPaperStatus.Text = $"{symbol}: paper trading canlı Binance fiyatıyla çalışır, yalnızca kripto çiftlerinde (ör. BTCUSDT) kullanılabilir. " +
                                      "Hisseleri Backtest, Tarama ve Walk-forward ile test edebilirsin.";
                btnPaperStart.Enabled = true;
                return;
            }
            string interval = (string)cmbInterval.SelectedItem!;
            var (span, perYear) = Intervals[interval];
            var settings = ReadSettings(perYear);
            settings.InitialCapital = numPaperCapital.Value;

            lblPaperStatus.Text = "Geçmiş veri yükleniyor (göstergeleri ısıtmak için)...";
            var progress = new Progress<string>(msg => lblPaperStatus.Text = msg);
            var history = await _repo.GetCandlesAsync(symbol, interval, DateTime.UtcNow.AddDays(-(int)numDays.Value), progress);
            if (history.Count < 200)
            {
                lblPaperStatus.Text = "Yeterli geçmiş veri yok. Gün sayısını artır.";
                btnPaperStart.Enabled = true;
                return;
            }

            if (!await StartTestnetAsync(symbol, settings))
            {
                lblPaperStatus.Text = "Başlatılmadı (Testnet ayarı / onayı).";
                btnPaperStart.Enabled = true;
                return;
            }

            _paper = new PaperTradingSession(def, symbol, interval, span, settings, history);
            _paperDef = ParameterSweep.Clone(def);
            _paperPanelSignature = -1;
            chkPaperFollow.Checked = true;
            _paper.EventRaised += e => OnUi(() => AddPaperLog(e));
            _paperRunner = new PaperTradingRunner(_paper, new BinanceLiveCandleSource(), span);
            _paperRunner.StatusChanged += st => OnUi(() => ShowPaperStatus(st));
            _paperRunner.StatusChanged += ForwardToTestnet;   // pozisyon değişince test hesabına emir
            _paperRunner.Warning += e => OnUi(() => AddPaperLog(e));

            lstPaperLog.Items.Clear();
            gridPaperTrades.DataSource = null;
            AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info,
                $"Başladı: {def.Name} | {symbol} {interval} | {settings.Leverage}x | bakiye {settings.InitialCapital:N0} | günlük: {_paperRunner.LogPath}"));

            await StartTelegramAsync(def.Name, symbol, interval,
                $"Paper trading başladı. {settings.Leverage}x kaldıraç, sanal bakiye {settings.InitialCapital:N0}.");

            _paperCts = new CancellationTokenSource();
            var runner = _paperRunner;
            var token = _paperCts.Token;
            _paperTask = Task.Run(() => runner.RunAsync(token));
            btnPaperStop.Enabled = true;
            ShowPaperStatus(_paper.GetStatus());
        }
        catch (Exception ex)
        {
            lblPaperStatus.Text = "Hata: " + ex.Message;
            await StopTestnetAsync(askClose: false);
            btnPaperStart.Enabled = true;
        }
    }

    private async Task StopPaperAsync()
    {
        if (_paper == null || _paperCts == null) return;
        btnPaperStop.Enabled = false;
        _paperCts.Cancel();
        if (_paperTask != null)
        {
            try { await _paperTask; } catch { /* iptal */ }
        }
        _paper.Stop(DateTime.UtcNow);
        await StopTestnetAsync(askClose: true);
        var st = _paper.GetStatus();
        ShowPaperStatus(st);
        AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info,
            $"Durduruldu. Son bakiye {st.Cash:N2} (getiri %{(st.Cash / st.InitialCapital - 1) * 100:F2}), {st.TradeCount} işlem."));
        _paperCts.Dispose();
        _paperCts = null;

        if (_telegram != null)
        {
            var tg = _telegram;
            _telegram = null;
            tg.Enqueue(TelegramNotifier.Format(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info,
                $"Paper trading durduruldu. Son bakiye {st.Cash:N2} (getiri %{(st.Cash / st.InitialCapital - 1) * 100:F2}), {st.TradeCount} işlem."),
                _paper.Symbol, _paper.Interval, _paper.StrategyName));
            await tg.DisposeAsync();
        }
        btnPaperStart.Enabled = true;
    }

    /// <summary>Ayarlarda açıksa Telegram göndericisini kurar ve oturum olaylarına bağlar.</summary>
    private async Task StartTelegramAsync(string strategy, string symbol, string interval, string startMessage)
    {
        if (_telegram != null) { await _telegram.DisposeAsync(); _telegram = null; }

        var opts = TelegramSettingsStore.Load();
        if (!opts.Enabled || !opts.IsConfigured || _paper == null || _paperRunner == null)
        {
            AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info,
                "Telegram bildirimleri kapalı (⚙ Ayarlar > Telegram bildirimleri ile açabilirsin)."));
            return;
        }

        var tg = new TelegramNotifier(opts.BotToken, opts.ChatId);
        tg.Error += msg => OnUi(() => AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Warning, msg)));
        void Forward(PaperEvent e)
        {
            if (opts.Wants(e.Kind)) tg.Enqueue(TelegramNotifier.Format(e, symbol, interval, strategy));
        }
        _paper.EventRaised += Forward;
        _paperRunner.Warning += Forward;
        if (_testnet != null) _testnet.EventRaised += Forward;   // testnet emirleri de bildirilir
        _telegram = tg;

        tg.Enqueue(TelegramNotifier.Format(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info, startMessage), symbol, interval, strategy));
        AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Info, "Telegram bildirimleri açık."));
    }

    private void OnUi(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch (InvalidOperationException) { /* form kapanıyor */ }
    }

    private void AddPaperLog(PaperEvent e)
    {
        string icon = e.Kind switch
        {
            PaperEventKind.Signal => "📣",
            PaperEventKind.Open => "▶",
            PaperEventKind.Close => "■",
            PaperEventKind.Warning => "⚠",
            _ => "•"
        };
        lstPaperLog.Items.Insert(0, $"{e.TimeUtc.ToLocalTime():dd.MM HH:mm:ss}  {icon} {e.Message}");
        if (lstPaperLog.Items.Count > 2000) lstPaperLog.Items.RemoveAt(lstPaperLog.Items.Count - 1);

        if (e.Kind == PaperEventKind.Close && _paper != null)
        {
            gridPaperTrades.DataSource = _paper.Trades.Reverse().Select(t => new
            {
                Giriş = t.EntryTime.ToLocalTime(),
                Çıkış = t.ExitTime.ToLocalTime(),
                Yön = t.Direction == 1 ? "Long" : "Short",
                GirişFiyatı = Math.Round(t.EntryPrice, 4),
                ÇıkışFiyatı = Math.Round(t.ExitPrice, 4),
                Kâr = Math.Round(t.Pnl, 2),
                Funding = Math.Round(-t.Funding, 2),
                Sebep = t.ExitReason
            }).ToList();
        }
    }

    private void ShowPaperStatus(PaperStatus st)
    {
        if (_paper == null) return;
        decimal retPct = (st.Equity / st.InitialCapital - 1) * 100;
        string pos = st.Direction == 0
            ? "Pozisyon yok"
            : $"{PaperTradingSession.DirText(st.Direction)} @ {st.EntryPrice:0.####}, açık K/Z {st.Equity - st.Cash:N2}" +
              (st.StopPrice > 0 ? $", stop {st.StopPrice:0.####}" : "") +
              (st.TakeProfitPrice > 0 ? $", hedef {st.TakeProfitPrice:0.####}" : "") +
              (st.LiquidationPrice > 0 && st.Direction != 0 ? $", likidasyon {st.LiquidationPrice:0.####}" : "");
        bool running = _paperCts != null && !_paperCts.IsCancellationRequested;

        lblPaperStatus.Text =
            $"{(running ? "ÇALIŞIYOR" : "DURDU")} | {_paper.StrategyName} | {_paper.Symbol} {_paper.Interval} | son fiyat {st.LastPrice:0.####} " +
            $"| son kapanan mum {(st.LastClosedBar == default ? "-" : st.LastClosedBar.ToLocalTime().ToString("dd.MM HH:mm"))}\n" +
            $"Sermaye {st.Equity:N2} (getiri %{retPct:F2}) | Bakiye {st.Cash:N2} | İşlem {st.TradeCount}\n" +
            $"{pos} | Güncel karar: {PaperTradingSession.DirText(st.PendingTarget)}" +
            (st.Busted ? " | BAKİYE SIFIRLANDI" : "");
        lblPaperStatus.ForeColor = retPct >= 0 ? Theme.Positive : Theme.Negative;

        _ = RefreshTestnetStatusAsync();
        try { RedrawPaperChart(); }
        catch (Exception ex) { plotPaper.Plot.Title("Grafik çizilemedi: " + ex.Message); plotPaper.Refresh(); }
    }
}
