using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// İşlemlerin borsa bağlantısı (testnet ve canlı ortak kısım) ve Binance TEST ortamı: işlemin paper pozisyonu değiştikçe
/// hesaba emir gönderilir. Her işlemin kendi emir yürütücüsü vardır; aynı hesapta bir coin'i yalnızca bir işlem yönetebilir
/// (bkz. <see cref="ExchangeSlotBook"/>). Testnet yalnızca test adreslerini kullanır (bkz. <see cref="TestnetHosts"/>).
/// </summary>
public partial class Form1
{
    private CheckBox chkTestnet = null!;
    private Label lblTestnet = null!;
    private DataGridView gridTestnet = null!;
    private readonly ExchangeSlotBook _exchangeSlots = new();

    private void AddTestnetControls(FlowLayoutPanel top)
    {
        chkTestnet = new CheckBox { Text = "Binance Testnet'e gönder", AutoSize = true, Margin = new Padding(3, 8, 3, 0) };
        var btnSettings = MarketWatchForm.AutoButton("Testnet hesabı...");
        new ToolTip().SetToolTip(chkTestnet, "Yeni işlemin paper pozisyonu değiştikçe Binance vadeli TEST hesabına market emri gönderilir. Gerçek para kullanılmaz.");
        btnSettings.Click += (_, _) =>
        {
            using var dlg = new TestnetSettingsForm();
            dlg.ShowDialog(this);
        };
        top.Controls.Add(chkTestnet);
        top.Controls.Add(btnSettings);
        top.Controls.Add(new Label { Text = "│", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(10, 8, 10, 0) });
        AddLiveControls(top);
    }

    private Control BuildTestnetPanel()
    {
        lblTestnet = new Label { Dock = DockStyle.Top, AutoSize = false, Height = Font.Height + 8, AutoEllipsis = true, Padding = new Padding(4, 4, 0, 0) };
        gridTestnet = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        foreach (var (h, w) in new[] { ("Zaman", 14f), ("İşlem", 8f), ("Yön", 7f), ("Miktar", 10f), ("Borsa fiyatı", 12f),
                     ("Paper fiyatı", 12f), ("Fark %", 8f), ("Emir no", 14f), ("Durum", 9f) })
            gridTestnet.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });
        var p = new Panel { Dock = DockStyle.Fill };
        p.Controls.Add(gridTestnet);
        p.Controls.Add(lblTestnet);
        return p;
    }

    private void SetExchangeText(PaperDeal d, string text, int sign = 0)
    {
        d.ExchangeText = text;
        d.ExchangeSign = sign;
        if (d == _sel) ShowExchangeText();
    }

    private void ShowExchangeText()
    {
        lblTestnet.Text = _sel?.ExchangeText ?? "";
        lblTestnet.ForeColor = _sel?.ExchangeSign > 0 ? Theme.Positive : _sel?.ExchangeSign < 0 ? Theme.Negative : Theme.Text;
    }

    /// <summary>İşlem borsaya emir gönderecekse bağlantısını kurar. Ayar, sınır ya da onay eksikse false döner (işlem başlamaz).</summary>
    private Task<bool> ConnectExchangeAsync(PaperDeal d) => d.Target switch
    {
        DealTarget.Live => ConnectLiveAsync(d),
        DealTarget.Testnet => ConnectTestnetAsync(d),
        _ => Task.FromResult(true)
    };

    private async Task<bool> ConnectTestnetAsync(PaperDeal d)
    {
        const string title = "Binance Testnet";
        var o = TestnetSettingsStore.Load();
        if (!o.IsConfigured)
        {
            MessageBox.Show(this, "Önce 'Testnet hesabı...' düğmesinden test ortamı API anahtarını gir.", title);
            return false;
        }
        var settings = d.Settings;
        int lev = (int)Math.Round(settings.Leverage);
        try { d.Slot = _exchangeSlots.Take("testnet:" + o.Host, d.Symbol, "testnet", o.MarginUsdt * lev); }
        catch (InvalidOperationException err) { MessageBox.Show(this, err.Message, title); return false; }

        bool ok = false;
        try
        {
            if (MessageBox.Show(this,
                    $"Paper pozisyonu değiştikçe Binance TEST hesabına market emri gönderilecek.\n\n" +
                    $"Ortam: {o.Host}\nSembol: {d.Symbol}\nStrateji: {d.Def.Name}\nKaldıraç: {lev}x\nİşlem başına teminat: {o.MarginUsdt:N2} USDT " +
                    $"(pozisyon ≈ {o.MarginUsdt * lev:N2} USDT)\n" +
                    (settings.StopLossPct > 0 || settings.TakeProfitPct > 0
                        ? $"Borsaya konacak koruma: stop %{settings.StopLossPct * 100:0.##}, hedef %{settings.TakeProfitPct * 100:0.##} " +
                          "(program kapalıyken de geçerli)\n"
                        : "Stop/hedef ayarlı değil: borsaya koruma emri konmayacak.\n") +
                    "\nDevam edilsin mi?",
                    title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return false;

            var ex = new TestnetExecutor(new BinanceTestnetClient(o.ApiKey, o.ApiSecret, o.Host), d.Symbol, o.MarginUsdt, lev,
                settings.StopLossPct, settings.TakeProfitPct);
            HookExecutor(d, ex);
            try
            {
                SetExchangeText(d, $"Testnet'e bağlanılıyor ({o.Host})...");
                await ex.StartAsync(CancellationToken.None);
            }
            catch (Exception err)
            {
                await ex.DisposeAsync();
                MessageBox.Show(this, "Testnet bağlantısı kurulamadı:\n" + err.Message, title);
                return false;
            }
            ActivateExchange(d, ex);
            return ok = true;
        }
        finally { if (!ok) ReleaseUnusedSlot(d); }
    }

    private void HookExecutor(PaperDeal d, TestnetExecutor ex)
    {
        ex.EventRaised += e => OnUi(() => AddDealLog(d, e));
        ex.Filled += _ => OnUi(() => { if (d == _sel) RefreshTestnetGrid(); });
    }

    private void ActivateExchange(PaperDeal d, TestnetExecutor ex)
    {
        d.Executor = ex;
        d.ExchangeActive = true;
        d.Forward = true;
        UpdateLiveStatus();
    }

    /// <summary>Bağlantı kurulamadıysa ayrılan yer geri verilir (önceden açık kalmış pozisyon varsa o sayılmaya devam eder).</summary>
    private void ReleaseUnusedSlot(PaperDeal d)
    {
        if (d.Slot != null) ReleaseSlot(d, d.Slot.ReplacesLeftOpen);
        d.Slot = null;
    }

    private void ReleaseSlot(PaperDeal d, bool positionLeftOpen)
    {
        _exchangeSlots.Release(d.Slot!, positionLeftOpen);
        if (positionLeftOpen && d.LiveOptions != null) _leftoverOptions[d.Slot!] = d.LiveOptions;
    }

    /// <summary>
    /// İşlemin borsa emirlerini durdurur. askClose: borsada açık pozisyon varsa kapatılsın mı diye sorar.
    /// Aynı işlem için ikinci kez çağrılırsa süren durdurmayı bekler.
    /// </summary>
    private Task StopExchangeAsync(PaperDeal d, bool askClose) =>
        d.ExchangeActive ? d.ExchangeStop ??= StopExchangeCoreAsync(d, d.Executor!, askClose) : Task.CompletedTask;

    private async Task StopExchangeCoreAsync(PaperDeal d, TestnetExecutor ex, bool askClose)
    {
        d.Forward = false;
        bool leftOpen = true;   // öğrenilemezse açık varsayılır
        try
        {
            if (askClose)
            {
                var pos = await ex.GetPositionAsync(CancellationToken.None);
                if (pos.Amount != 0 && MessageBox.Show(this,
                        $"{ex.Label} hesabında açık pozisyon var: {pos.Amount.ToString(CultureInfo.InvariantCulture)} {ex.Symbol} @ {Px(pos.EntryPrice)} ({d.Def.Name}).\nKapatılsın mı?",
                        ex.Label, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    ex.RequestFlat(pos.MarkPrice);
            }
        }
        catch (Exception err) { AddDealLog(d, PaperEventKind.Warning, $"[{ex.Label}] " + err.Message); }
        try
        {
            await ex.DrainAsync();   // kuyruktaki emirler bitsin, sonra gerçek pozisyona bak
            leftOpen = (await ex.GetPositionAsync(CancellationToken.None)).Amount != 0;
        }
        catch (Exception err) { AddDealLog(d, PaperEventKind.Warning, $"[{ex.Label}] son pozisyon okunamadı: " + err.Message); }
        await ex.DisposeAsync();

        if (d.Slot != null) ReleaseSlot(d, leftOpen);
        d.ExchangeActive = false;
        SetExchangeText(d, leftOpen
            ? $"{ex.Label} durduruldu. DİKKAT: borsada {ex.Symbol} pozisyonu açık olabilir, program artık yönetmiyor."
            : $"{ex.Label} durduruldu, borsada açık pozisyon yok.", leftOpen ? -1 : 0);
        if (leftOpen) AddDealLog(d, PaperEventKind.Warning, d.ExchangeText);
        if (d == _sel) RefreshTestnetGrid();
        UpdateDealRow(d, d.Session.GetStatus());
        UpdateLiveStatus();
    }

    private void RefreshTestnetGrid()
    {
        gridTestnet.Rows.Clear();
        if (_sel?.Executor is not { } ex) return;
        foreach (var f in ex.Fills.Reverse())
        {
            int i = gridTestnet.Rows.Add(f.TimeUtc.ToLocalTime().ToString("dd.MM HH:mm:ss"), f.Action, f.Side == "BUY" ? "Al" : "Sat",
                f.Quantity.ToString(CultureInfo.CurrentCulture), Px(f.AvgPrice),
                f.PaperPrice > 0 ? Px(f.PaperPrice) : "-",
                f.PaperPrice > 0 ? f.SlippagePct.ToString("0.000") : "-", f.OrderId, f.Status);
            if (f.PaperPrice > 0)
                gridTestnet.Rows[i].Cells[6].Style.ForeColor = f.SlippagePct <= 0 ? Theme.Positive : Theme.Negative;
        }
    }

    /// <summary>İşlemin borsadaki pozisyonunu (seçiliyse hesap bakiyesini de) okur; işlem başına üst üste binmez.</summary>
    private async Task RefreshExchangeStatusAsync(PaperDeal d)
    {
        var ex = d.Executor;
        if (ex == null || !d.ExchangeActive || !d.Forward || d.ExchangeRefreshing) return;
        d.ExchangeRefreshing = true;
        ex.RequestCheck();   // borsadaki stop/hedef tetiklendi mi?
        try
        {
            var bal = d == _sel ? await ex.GetBalanceAsync(CancellationToken.None) : null;
            var pos = await ex.GetPositionAsync(CancellationToken.None);
            if (!d.Forward) return;   // bu arada durduruldu
            d.ExchangeAmount = pos.Amount;
            string p = pos.Amount == 0 ? "pozisyon yok"
                : $"{(pos.Amount > 0 ? "Long" : "Short")} {Math.Abs(pos.Amount).ToString(CultureInfo.CurrentCulture)} @ {Px(pos.EntryPrice)}, açık K/Z {pos.UnrealizedPnl:N2}";
            string prot = pos.Amount == 0 ? "" :
                (ex.ActiveStop > 0 ? $" | borsada stop {Px(ex.ActiveStop)}" : "") +
                (ex.ActiveTakeProfit > 0 ? $" | borsada hedef {Px(ex.ActiveTakeProfit)}" : "") +
                (ex.Protects && ex.ActiveStop == 0 && ex.ActiveTakeProfit == 0 ? " | koruma emri yok!" : "");
            SetExchangeText(d, $"{ex.Label.ToUpperInvariant()} | {ex.Symbol}: {p}{prot}" +
                (bal != null ? $" | hesap bakiyesi {bal.WalletBalance:N2} USDT (kullanılabilir {bal.AvailableBalance:N2})" : ""),
                pos.UnrealizedPnl >= 0 ? 1 : -1);
        }
        catch (Exception err)
        {
            if (d.Forward) SetExchangeText(d, $"{ex.Label} durumu alınamadı: " + err.Message, -1);
        }
        finally { d.ExchangeRefreshing = false; }
    }
}
