using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Paper trading'in GERÇEK hesap modu (Binance / OKX, spot ya da USDT sürekli vadeli). Paper oturumunun pozisyon
/// değişiklikleri gerçek hesaba market emri olarak gönderilir. Güvenlik: ayarlarda yazılı onayla açılan izin,
/// her başlatmada yazılı onay, kaldıraç / pozisyon değeri / günlük emir sınırları ve ACİL KAPAT düğmesi.
/// </summary>
public partial class Form1
{
    private CheckBox chkLive = null!;
    private Button btnEmergency = null!;
    private GuardedLiveApi? _liveApi;
    /// <summary>Çalışan canlı oturumun başlatıldığı ayarlar (acil kapat, ayarlar sonradan değişse de bu hesaba gider).</summary>
    private LiveOptions? _liveOptions;

    private void AddLiveControls(FlowLayoutPanel top)
    {
        chkLive = new CheckBox { Text = "CANLI hesaba emir gönder", AutoSize = true, Margin = new Padding(3, 8, 3, 0), ForeColor = Theme.Negative, Font = new Font("Segoe UI", 9F, FontStyle.Bold) };
        var btnLiveSettings = MarketWatchForm.AutoButton("Canlı hesap...");
        btnEmergency = MarketWatchForm.AutoButton("ACİL KAPAT");
        btnEmergency.BackColor = Color.FromArgb(190, 30, 30);
        btnEmergency.ForeColor = Color.White;
        btnEmergency.FlatStyle = FlatStyle.Flat;
        btnEmergency.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        btnEmergency.Tag = Theme.KeepColorTag;
        btnEmergency.Margin = new Padding(12, 3, 3, 3);
        var tip = new ToolTip();
        tip.SetToolTip(chkLive, "Paper pozisyonu değiştikçe Binance ya da OKX GERÇEK hesabına market emri gönderilir. GERÇEK PARA kullanılır.");
        tip.SetToolTip(btnEmergency, "Canlı emirleri durdurur; vadelide hesaptaki bütün pozisyonları, spotta programın aldığı miktarı market emriyle kapatır.");

        chkLive.CheckedChanged += (_, _) => { if (chkLive.Checked) chkTestnet.Checked = false; };
        chkTestnet.CheckedChanged += (_, _) => { if (chkTestnet.Checked) chkLive.Checked = false; };
        btnLiveSettings.Click += (_, _) =>
        {
            using var dlg = new LiveSettingsForm();
            dlg.ShowDialog(this);
        };
        btnEmergency.Click += async (_, _) => await EmergencyCloseAsync();

        top.Controls.Add(chkLive);
        top.Controls.Add(btnLiveSettings);
        top.Controls.Add(btnEmergency);
    }

    /// <summary>Canlı bağlantıyı kurar. Ayar, sınır ya da onay eksikse false döner (oturum başlamaz).</summary>
    private async Task<bool> StartLiveAsync(string symbol, BacktestSettings settings)
    {
        const string title = "Canlı hesap";
        var o = LiveSettingsStore.Load();
        if (!o.IsConfigured)
        {
            MessageBox.Show(this, "Önce 'Canlı hesap...' düğmesinden borsa API bilgilerini gir.", title);
            return false;
        }
        if (!o.LiveEnabled)
        {
            MessageBox.Show(this, "Gerçek hesaba emir izni kapalı. 'Canlı hesap...' penceresinden onaylayarak aç.", title);
            return false;
        }

        bool spot = o.Market == LiveMarket.Spot;
        int lev = spot ? 1 : (int)Math.Round(settings.Leverage);
        if (lev > o.MaxLeverage)
        {
            MessageBox.Show(this, $"Stratejinin kaldıracı {lev}x, canlı hesap sınırı {o.MaxLeverage}x. Kaldıracı düşür ya da sınırı değiştir.", title);
            return false;
        }
        decimal notional = Math.Min(o.MarginUsdt * lev, o.MaxPositionUsdt);
        decimal sl = spot ? 0 : settings.StopLossPct, tp = spot ? 0 : settings.TakeProfitPct;

        string text =
            $"Paper pozisyonu değiştikçe GERÇEK hesaba market emri gönderilecek.\n\n" +
            $"Hesap: {o.Describe()}\nSembol: {symbol}\nKaldıraç: {lev}x\n" +
            $"Pozisyon değeri: ≈ {notional:N2} USDT (teminat {o.MarginUsdt:N2} × {lev}x, üst sınır {o.MaxPositionUsdt:N2})\n" +
            $"Günlük en fazla {o.MaxOrdersPerDay} açılış emri (bugün gönderilen: {Math.Min(LiveOrderCounterStore.Instance.Count(DateTime.UtcNow), o.MaxOrdersPerDay)})\n" +
            (spot
                ? "Spot: yalnızca long. Short sinyali pozisyonu kapatır. Stop/hedef borsaya konmaz; program açıkken sinyalle uygulanır.\n"
                : sl > 0 || tp > 0
                    ? $"Borsaya konacak koruma: stop %{sl * 100:0.##}, hedef %{tp * 100:0.##} (program kapalıyken de geçerli)\n"
                    : "Stop/hedef ayarlı değil: borsaya koruma emri konmayacak!\n") +
            (spot && settings.AllowShort ? "Not: stratejide short açık; spotta short sinyalleri yalnızca kapatma olarak uygulanır.\n" : "") +
            $"\nDevam etmek için {symbol} yaz:";
        if (o.IsRealMoney)
        {
            if (!LiveSettingsForm.ConfirmTyped(this, title + " - GERÇEK PARA", text, symbol)) return false;
        }
        else if (MessageBox.Show(this, text.Replace($"\nDevam etmek için {symbol} yaz:", "\nDevam edilsin mi?"), title,
                     MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return false;

        GuardedLiveApi api;
        try { api = o.CreateClient(symbol); }
        catch (Exception err) { MessageBox.Show(this, err.Message, title); return false; }

        if (api.Inner is ISpotHoldingTracker tracker)
        {
            string key = o.HeldKey(symbol);
            tracker.HeldChanged += (held, entry) =>
            {
                try { LiveSettingsStore.SaveSpotHeld(key, held, entry); }
                catch (Exception err) { OnUi(() => AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Warning, "Spot miktarı kaydedilemedi: " + err.Message))); }
            };
        }

        string label = "CANLI " + api.Name;
        var ex = new TestnetExecutor(api, symbol, o.MarginUsdt, lev, sl, tp, label, longOnly: spot, maxNotionalUsdt: o.MaxPositionUsdt);
        ex.EventRaised += e => OnUi(() => AddPaperLog(e));
        ex.Filled += _ => OnUi(RefreshTestnetGrid);
        try
        {
            LiveKillSwitch.Reset();
            lblTestnet.Text = $"{label}: bağlanılıyor...";
            await api.EnsureReadyAsync(CancellationToken.None);
            await ex.StartAsync(CancellationToken.None);
        }
        catch (Exception err)
        {
            await ex.DisposeAsync();
            lblTestnet.Text = $"{label} bağlantısı kurulamadı: " + err.Message;
            MessageBox.Show(this, "Canlı hesap bağlantısı kurulamadı:\n" + err.Message, title);
            return false;
        }
        _testnet = ex;
        _liveApi = api;
        _liveOptions = o;
        LiveStatus.Set($"{o.Describe()} · {symbol} · {lev}x", isReal: o.IsRealMoney);
        gridTestnet.Rows.Clear();
        AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Warning, $"[{label}] CANLI emir modu açık. Acil durumda 'ACİL KAPAT' düğmesini kullan."));
        _ = RefreshTestnetStatusAsync();
        return true;
    }

    /// <summary>Kırmızı canlı emir şeridindeki ACİL KAPAT: laboratuvar açık değilse çalışan canlı oturum da yoktur.</summary>
    public static async Task EmergencyCloseFromAnywhereAsync(Form? from)
    {
        if (_instance == null || _instance.IsDisposed)
        {
            MessageBox.Show(from, "Çalışan canlı oturum yok.", "ACİL KAPAT");
            return;
        }
        await _instance.EmergencyCloseAsync();
    }

    /// <summary>
    /// Acil kapatma: yeni pozisyon açılmasını engeller, canlı emir yürütücüsünü durdurur, sonra borsadaki pozisyonları
    /// kapatır (vadelide hesabın bütün pozisyonları, spotta programın bu sembolde aldığı miktar). Paper oturumu sürer.
    /// </summary>
    private async Task EmergencyCloseAsync()
    {
        // Canlı oturum varsa onun hesabı kapatılır (ayarlar oturum sırasında başka borsaya çevrilmiş olabilir)
        var saved = LiveSettingsStore.Load();
        var o = _liveApi != null && _liveOptions != null ? _liveOptions : saved;
        string symbol = _testnet?.Symbol ?? NormalizeSymbol(cmbSymbol.Text);
        if (!o.IsConfigured)
        {
            MessageBox.Show(this, "Canlı hesap ayarlı değil.", "Acil kapat");
            return;
        }
        string what = o.Market == LiveMarket.Futures
            ? "hesaptaki BÜTÜN vadeli pozisyonlar market emriyle kapatılacak ve bekleyen koşullu emirler iptal edilecek"
            : $"programın {symbol} için aldığı miktar market emriyle satılacak";
        if (MessageBox.Show(this, $"{o.Describe()}:\n{what}.\nCanlı emir gönderimi durdurulacak.\n\nEmin misin?", "ACİL KAPAT",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        LiveKillSwitch.Engage();
        btnEmergency.Enabled = false;
        try
        {
            if (_liveApi != null)
            {
                chkLive.Checked = false;
                await StopTestnetAsync(askClose: false);   // kuyruktaki emirler biter, yeni pozisyon açılmaz
            }
            o.SpotHeld = LiveSettingsStore.Load().SpotHeld;   // spotta programın tuttuğu güncel miktar (kuyruk bittikten sonra)
            using var api = o.CreateClient(symbol);
            var report = await api.EmergencyCloseAllAsync(symbol, CancellationToken.None);
            foreach (var line in report)
                AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Close, "[ACİL KAPAT] " + line));
            lblTestnet.Text = "ACİL KAPAT: " + string.Join(" | ", report);
            MessageBox.Show(this, string.Join("\n", report) + "\n\nCanlı emir gönderimi durdu. Paper oturumu sanal olarak sürüyor.", "ACİL KAPAT");
        }
        catch (Exception err)
        {
            AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Warning, "[ACİL KAPAT] başarısız: " + err.Message));
            MessageBox.Show(this, "Acil kapatma başarısız:\n" + err.Message + "\n\nPozisyonları borsanın kendi uygulamasından kontrol et!", "ACİL KAPAT",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { btnEmergency.Enabled = true; }
    }
}
