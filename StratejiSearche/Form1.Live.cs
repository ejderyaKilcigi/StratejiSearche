using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// İşlemlerin GERÇEK hesap modu (Binance / OKX, spot ya da USDT sürekli vadeli): paper pozisyonu değiştikçe gerçek hesaba
/// market emri gönderilir. Güvenlik: ayarlarda yazılı onayla açılan izin, her işlemin başlatılmasında yazılı onay, kaldıraç /
/// pozisyon değeri / toplam değer / günlük emir sınırları, aynı coin'de tek işlem kuralı ve ACİL KAPAT düğmesi.
/// </summary>
public partial class Form1
{
    private CheckBox chkLive = null!;
    private Button btnEmergency = null!;
    private bool _emergencyRunning;
    /// <summary>Durdurulup borsada pozisyonu açık kalan işlemlerin hesapları (sonradan kapandı mı diye bakmak için).</summary>
    private readonly Dictionary<ExchangeSlot, LiveOptions> _leftoverOptions = new(ReferenceEqualityComparer.Instance);

    private void AddLiveControls(FlowLayoutPanel top)
    {
        chkLive = new CheckBox { Text = "CANLI hesaba gönder", AutoSize = true, Margin = new Padding(3, 8, 3, 0), ForeColor = Theme.Negative, Font = new Font("Segoe UI", 9F, FontStyle.Bold) };
        var btnLiveSettings = MarketWatchForm.AutoButton("Canlı hesap...");
        btnEmergency = MarketWatchForm.AutoButton("ACİL KAPAT");
        btnEmergency.BackColor = Color.FromArgb(190, 30, 30);
        btnEmergency.ForeColor = Color.White;
        btnEmergency.FlatStyle = FlatStyle.Flat;
        btnEmergency.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        btnEmergency.Tag = Theme.KeepColorTag;
        btnEmergency.Margin = new Padding(12, 3, 3, 3);
        var tip = new ToolTip();
        tip.SetToolTip(chkLive, "Yeni işlemin paper pozisyonu değiştikçe Binance ya da OKX GERÇEK hesabına market emri gönderilir. GERÇEK PARA kullanılır.");
        tip.SetToolTip(btnEmergency, "Bütün işlemlerin canlı emirlerini durdurur; vadelide hesaptaki bütün pozisyonları, spotta programın aldığı miktarları market emriyle kapatır.");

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

    private IEnumerable<PaperDeal> ActiveLiveDeals => _deals.Where(d => d.LiveOptions != null && d.ExchangeActive);

    /// <summary>İşlemin canlı bağlantısını kurar. Ayar, sınır ya da onay eksikse false döner (işlem başlamaz).</summary>
    private async Task<bool> ConnectLiveAsync(PaperDeal d)
    {
        const string title = "Canlı hesap";
        var o = LiveSettingsStore.Load();
        var settings = d.Settings;
        string symbol = d.Symbol;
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

        await ForgetClosedLeftoversAsync();
        try { d.Slot = _exchangeSlots.Take(o.AccountId, symbol, o.IsRealMoney ? "real" : "demo", notional, o.MaxTotalUsdt); }
        catch (InvalidOperationException err)
        {
            MessageBox.Show(this, err.Message, title);
            return false;
        }

        d.LiveOptions = o;
        bool ok = false;
        try
        {
            var slot = d.Slot;
            decimal others = _exchangeSlots.OthersNotional(slot);
            string text =
                $"Paper pozisyonu değiştikçe GERÇEK hesaba market emri gönderilecek.\n\n" +
                $"Hesap: {o.Describe()}\nSembol: {symbol}\nStrateji: {d.Def.Name}\n{AuditStore.Describe(AuditStore.Find(d.Def, d.Interval))}\nKaldıraç: {lev}x\n" +
                $"Pozisyon değeri: ≈ {notional:N2} USDT (teminat {o.MarginUsdt:N2} × {lev}x, üst sınır {o.MaxPositionUsdt:N2})\n" +
                $"Diğer canlı işlemlerle toplam: ≈ {others + notional:N2} USDT (toplam sınır {o.MaxTotalUsdt:N2})\n" +
                $"Günlük en fazla {o.MaxOrdersPerDay} açılış emri, bütün işlemler için ortak (bugün gönderilen: {Math.Min(LiveOrderCounterStore.Instance.Count(DateTime.UtcNow), o.MaxOrdersPerDay)})\n" +
                (spot
                    ? "Spot: yalnızca long. Short sinyali pozisyonu kapatır. Stop/hedef borsaya konmaz; program açıkken sinyalle uygulanır.\n"
                    : sl > 0 || tp > 0
                        ? $"Borsaya konacak koruma: stop %{sl * 100:0.##}, hedef %{tp * 100:0.##} (program kapalıyken de geçerli)\n"
                        : "Stop/hedef ayarlı değil: borsaya koruma emri konmayacak!\n") +
                (spot && settings.AllowShort ? "Not: stratejide short açık; spotta short sinyalleri yalnızca kapatma olarak uygulanır.\n" : "");
            if (o.IsRealMoney)
            {
                if (!LiveSettingsForm.ConfirmTyped(this, title + " - GERÇEK PARA", text + $"\nDevam etmek için {symbol} yaz:", symbol)) return false;
            }
            else if (MessageBox.Show(this, text + "\nDevam edilsin mi?", title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return false;

            GuardedLiveApi api;
            try
            {
                api = o.CreateClient(symbol, () => _exchangeSlots.OthersNotional(slot),
                    msg => OnUi(() => AddDealLog(d, PaperEventKind.Warning, msg)));
            }
            catch (Exception err) { MessageBox.Show(this, err.Message, title); return false; }

            string label = "CANLI " + api.Name;
            var ex = new TestnetExecutor(api, symbol, o.MarginUsdt, lev, sl, tp, label, longOnly: spot, maxNotionalUsdt: o.MaxPositionUsdt);
            HookExecutor(d, ex);
            try
            {
                if (_emergencyRunning) throw new InvalidOperationException("Acil kapatma sürüyor.");
                LiveKillSwitch.Reset();
                SetExchangeText(d, $"{label}: bağlanılıyor...");
                await api.EnsureReadyAsync(CancellationToken.None);
                if (!await ConfirmBalanceAsync(api, o, symbol, notional / lev))
                {
                    await ex.DisposeAsync();
                    return false;
                }
                await ex.StartAsync(CancellationToken.None);
                // bağlanırken ACİL KAPAT'a basıldıysa işlem canlı başlamaz
                if (LiveKillSwitch.Engaged) throw new InvalidOperationException("ACİL KAPAT kullanıldı, canlı işlem başlatılmadı.");
            }
            catch (Exception err)
            {
                await ex.DisposeAsync();
                MessageBox.Show(this, "Canlı hesap bağlantısı kurulamadı:\n" + err.Message, title);
                return false;
            }
            ActivateExchange(d, ex);
            AddDealLog(d, PaperEventKind.Warning, $"[{label}] CANLI emir modu açık. Acil durumda 'ACİL KAPAT' düğmesini kullan.");
            return ok = true;
        }
        finally { if (!ok) ReleaseUnusedSlot(d); }
    }

    /// <summary>
    /// Hesaptaki bakiye ortaktır: bu işlem ve aynı hesapta şu an pozisyonu olmayan canlı işlemler aynı anda açılırsa
    /// yetecek mi? Yetmiyorsa kullanıcıya sorulur.
    /// </summary>
    private async Task<bool> ConfirmBalanceAsync(GuardedLiveApi api, LiveOptions o, string symbol, decimal margin)
    {
        decimal waiting = ActiveLiveDeals.Where(x => x.LiveOptions!.AccountId == o.AccountId && x.ExchangeAmount == 0)
            .Sum(x => x.Slot!.NotionalUsdt / x.Executor!.Leverage);
        decimal available = (await api.GetBalanceAsync(CancellationToken.None)).AvailableBalance;
        if (available >= margin + waiting) return true;
        return MessageBox.Show(this,
            $"Hesapta kullanılabilir bakiye {available:N2} USDT.\n{symbol} için ≈ {margin:N2} USDT" +
            (waiting > 0 ? $", pozisyon bekleyen diğer canlı işlemler için ≈ {waiting:N2} USDT" : "") + " teminat gerekir.\n\n" +
            "Bakiye yetmezse borsa bazı emirleri reddeder. Yine de başlatılsın mı?",
            "Bakiye yetersiz olabilir", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    /// <summary>Durdurulurken borsada açık kalmış pozisyonlar sonradan kapandıysa toplam sınırda artık sayılmaz.</summary>
    private async Task ForgetClosedLeftoversAsync()
    {
        foreach (var slot in _exchangeSlots.LeftOpen)
        {
            var o = _leftoverOptions.GetValueOrDefault(slot);
            if (o == null) continue;
            try
            {
                o.SpotHeld = LiveSettingsStore.Load().SpotHeld;
                using var api = o.CreateClient(slot.Symbol);
                if ((await api.GetPositionAsync(slot.Symbol, CancellationToken.None)).Amount == 0)
                {
                    _exchangeSlots.ForgetLeftOpen(slot);
                    _leftoverOptions.Remove(slot);
                }
            }
            catch { /* okunamadı: temkinli davran, saymaya devam et */ }
        }
    }

    /// <summary>En üstteki uyarı şeridi: borsaya emir gönderen bütün işlemler.</summary>
    private void UpdateLiveStatus()
    {
        var active = _deals.Where(d => d.ExchangeActive).ToList();
        if (active.Count == 0) { LiveStatus.Set(null, false); return; }
        var real = active.Where(d => d.IsRealMoney).ToList();
        var shown = real.Count > 0 ? real : active;
        string coins = string.Join(", ", shown.Take(4).Select(d => $"{d.Symbol} {d.Executor!.Leverage}x")) + (shown.Count > 4 ? $" +{shown.Count - 4}" : "");
        string account = string.Join(" + ", shown.Select(d => d.LiveOptions?.ShortName ?? "Testnet").Distinct());
        LiveStatus.Set($"{account} · {shown.Count} işlem: {coins}", isReal: real.Count > 0);
    }

    /// <summary>Kırmızı canlı emir şeridindeki ACİL KAPAT: laboratuvar açık değilse çalışan canlı işlem de yoktur.</summary>
    public static async Task EmergencyCloseFromAnywhereAsync(Form? from)
    {
        if (_instance == null || _instance.IsDisposed)
        {
            MessageBox.Show(from, "Çalışan canlı işlem yok.", "ACİL KAPAT");
            return;
        }
        await _instance.EmergencyCloseAsync();
    }

    /// <summary>Acil kapatılacak hesaplar: çalışan canlı işlemlerin hesapları; hiç yoksa ayarlarda kayıtlı hesap.</summary>
    private List<LiveOptions> EmergencyAccounts()
    {
        var running = ActiveLiveDeals.Select(d => d.LiveOptions!)
            .GroupBy(o => (o.AccountId, Key: o.Exchange == LiveExchange.Okx ? o.OkxKey : o.BinanceKey)).Select(g => g.First()).ToList();
        if (running.Count > 0) return running;
        var saved = LiveSettingsStore.Load();
        return saved.IsConfigured ? new() { saved } : new();
    }

    /// <summary>Spot hesapta satılacak coin'ler: çalışan işlemlerinkiler ve programın daha önce alıp satmadıkları.</summary>
    private List<string> EmergencySpotSymbols(LiveOptions o)
    {
        o.SpotHeld = LiveSettingsStore.Load().SpotHeld;
        return ActiveLiveDeals.Where(d => d.LiveOptions!.AccountId == o.AccountId).Select(d => d.Symbol).Concat(o.HeldSymbols()).Distinct().ToList();
    }

    /// <summary>
    /// Acil kapatma: yeni pozisyon açılmasını engeller, bütün canlı emir yürütücülerini durdurur, sonra borsadaki pozisyonları
    /// kapatır (vadelide hesabın bütün pozisyonları, spotta programın aldığı miktarlar). İşlemler sanal olarak sürer.
    /// </summary>
    private async Task EmergencyCloseAsync()
    {
        const string title = "ACİL KAPAT";
        if (_emergencyRunning) return;
        var accounts = EmergencyAccounts();
        if (accounts.Count == 0)
        {
            MessageBox.Show(this, "Canlı hesap ayarlı değil.", title);
            return;
        }
        string what = string.Join("\n", accounts.Select(o =>
        {
            if (o.Market == LiveMarket.Futures)
                return $"• {o.Describe()}: hesaptaki BÜTÜN vadeli pozisyonlar market emriyle kapatılacak ve bekleyen koşullu emirler iptal edilecek.";
            var coins = EmergencySpotSymbols(o);
            return $"• {o.Describe()}: " + (coins.Count > 0 ? $"programın aldığı miktarlar market emriyle satılacak ({string.Join(", ", coins)})." : "programın aldığı, satılacak coin yok.");
        }));
        int live = ActiveLiveDeals.Count();
        if (MessageBox.Show(this, $"{what}\n\n" + (live > 0 ? $"{live} işlemin canlı emir gönderimi durdurulacak.\n\n" : "") + "Emin misin?", title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        LiveKillSwitch.Engage();
        _emergencyRunning = true;
        btnEmergency.Enabled = false;
        chkLive.Checked = false;
        UpdateDealButtons();
        var report = new List<string>();
        bool failed = false;
        try
        {
            accounts = EmergencyAccounts();
            var spotCoins = accounts.Where(o => o.Market == LiveMarket.Spot).ToDictionary(o => o, EmergencySpotSymbols);
            var deals = ActiveLiveDeals.ToList();
            // Hepsi aynı anda durur: kuyruktaki emirler biter, yeni pozisyon açılmaz. Birinin hatası diğerlerini engellemez.
            await Task.WhenAll(deals.Select(async d =>
            {
                try { await StopExchangeAsync(d, askClose: false); }
                catch (Exception err) { AddDealLog(d, PaperEventKind.Warning, "[ACİL KAPAT] " + err.Message); }
            }));

            foreach (var o in accounts)
            {
                o.SpotHeld = LiveSettingsStore.Load().SpotHeld;   // kuyruk bittikten sonraki güncel miktarlar
                var symbols = o.Market == LiveMarket.Spot
                    ? spotCoins[o].Union(o.HeldSymbols()).ToList()
                    : new List<string> { "BTCUSDT" };             // vadelide bütün hesap kapatılır, sembol önemsiz
                foreach (string symbol in symbols)
                {
                    try
                    {
                        using var api = o.CreateClient(symbol);
                        foreach (var line in await api.EmergencyCloseAllAsync(symbol, CancellationToken.None))
                        {
                            report.Add($"{o.ShortName}: {line}");
                            if (line.Contains("KAPATILAMADI")) failed = true;
                        }
                    }
                    catch (Exception err)
                    {
                        failed = true;
                        report.Add($"{o.ShortName}{(o.Market == LiveMarket.Spot ? " " + symbol : "")}: BAŞARISIZ: {err.Message}");
                    }
                }
            }
            if (report.Count == 0) report.Add("Satılacak coin yok.");
            foreach (var d in deals)
            {
                AddDealLog(d, failed ? PaperEventKind.Warning : PaperEventKind.Close, "[ACİL KAPAT] " + string.Join(" | ", report));
                SetExchangeText(d, "ACİL KAPAT: " + string.Join(" | ", report), failed ? -1 : 0);
            }
        }
        catch (Exception err)
        {
            failed = true;
            report.Add("BAŞARISIZ: " + err.Message);
        }
        finally
        {
            _emergencyRunning = false;
            btnEmergency.Enabled = true;
            UpdateDealButtons();
        }
        PaperMessage("ACİL KAPAT: " + string.Join(" | ", report), error: failed);
        MessageBox.Show(this, string.Join("\n", report) +
            (failed ? "\n\nBazı pozisyonlar kapatılamadı. Pozisyonları borsanın kendi uygulamasından kontrol et!"
                    : "\n\nCanlı emir gönderimi durdu. İşlemler sanal olarak sürüyor."),
            title, MessageBoxButtons.OK, failed ? MessageBoxIcon.Error : MessageBoxIcon.Information);
    }
}
