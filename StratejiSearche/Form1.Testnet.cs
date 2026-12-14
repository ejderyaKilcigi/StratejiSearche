using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Paper trading'in Binance TEST ortamı modu: paper oturumunun pozisyon değişiklikleri test hesabına emir olarak gönderilir.
/// Yalnızca test adresleri kullanılır (bkz. <see cref="TestnetHosts"/>); gerçek hesaba emir gidemez.
/// </summary>
public partial class Form1
{
    private CheckBox chkTestnet = null!;
    private Label lblTestnet = null!;
    private DataGridView gridTestnet = null!;
    private TestnetExecutor? _testnet;
    private bool _testnetRefreshing;

    private void AddTestnetControls(FlowLayoutPanel top)
    {
        chkTestnet = new CheckBox { Text = "Binance Testnet'e emir gönder", AutoSize = true, Margin = new Padding(3, 8, 3, 0) };
        var btnSettings = MarketWatchForm.AutoButton("Testnet hesabı...");
        new ToolTip().SetToolTip(chkTestnet, "Paper pozisyonu değiştikçe Binance vadeli TEST hesabına market emri gönderilir. Gerçek para kullanılmaz.");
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
        lblTestnet = new Label { Dock = DockStyle.Top, Height = 22, Padding = new Padding(4, 4, 0, 0), Text = "Testnet kapalı." };
        gridTestnet = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        foreach (var (h, w) in new[] { ("Zaman", 14f), ("İşlem", 8f), ("Yön", 7f), ("Miktar", 10f), ("Testnet fiyatı", 12f),
                     ("Paper fiyatı", 12f), ("Fark %", 8f), ("Emir no", 14f), ("Durum", 9f) })
            gridTestnet.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });
        var p = new Panel { Dock = DockStyle.Fill };
        p.Controls.Add(gridTestnet);
        p.Controls.Add(lblTestnet);
        return p;
    }

    /// <summary>Kutucuk işaretliyse test bağlantısını kurar. Hata olursa istisna fırlatır (oturum başlamaz).</summary>
    private async Task<bool> StartTestnetAsync(string symbol, BacktestSettings settings)
    {
        await StopTestnetAsync(askClose: false);
        if (chkLive.Checked) return await StartLiveAsync(symbol, settings);
        if (!chkTestnet.Checked) { lblTestnet.Text = "Borsaya emir kapalı (yalnızca sanal işlem)."; return true; }

        var o = TestnetSettingsStore.Load();
        if (!o.IsConfigured)
        {
            MessageBox.Show(this, "Önce 'Testnet...' düğmesinden test ortamı API anahtarını gir.", "Binance Testnet");
            return false;
        }
        int lev = (int)Math.Round(settings.Leverage);
        if (MessageBox.Show(this,
                $"Paper pozisyonu değiştikçe Binance TEST hesabına market emri gönderilecek.\n\n" +
                $"Ortam: {o.Host}\nSembol: {symbol}\nKaldıraç: {lev}x\nİşlem başına teminat: {o.MarginUsdt:N2} USDT " +
                $"(pozisyon ≈ {o.MarginUsdt * lev:N2} USDT)\n" +
                (settings.StopLossPct > 0 || settings.TakeProfitPct > 0
                    ? $"Borsaya konacak koruma: stop %{settings.StopLossPct * 100:0.##}, hedef %{settings.TakeProfitPct * 100:0.##} " +
                      "(program kapalıyken de geçerli)\n"
                    : "Stop/hedef ayarlı değil: borsaya koruma emri konmayacak.\n") +
                "\nDevam edilsin mi?",
                "Binance Testnet", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return false;

        var client = new BinanceTestnetClient(o.ApiKey, o.ApiSecret, o.Host);
        var ex = new TestnetExecutor(client, symbol, o.MarginUsdt, lev, settings.StopLossPct, settings.TakeProfitPct);
        ex.EventRaised += e => OnUi(() => AddPaperLog(e));
        ex.Filled += _ => OnUi(RefreshTestnetGrid);
        try
        {
            lblTestnet.Text = $"Testnet'e bağlanılıyor ({o.Host})...";
            await ex.StartAsync(CancellationToken.None);
        }
        catch (Exception err)
        {
            await ex.DisposeAsync();
            lblTestnet.Text = "Testnet bağlantısı kurulamadı: " + err.Message;
            MessageBox.Show(this, "Testnet bağlantısı kurulamadı:\n" + err.Message, "Binance Testnet");
            return false;
        }
        _testnet = ex;
        gridTestnet.Rows.Clear();
        LiveStatus.Set($"Binance Testnet · {symbol}", isReal: false);
        _ = RefreshTestnetStatusAsync();
        return true;
    }

    /// <summary>Paper durumunu test emir yürütücüsüne iletir (runner iş parçacığından çağrılır).</summary>
    private void ForwardToTestnet(PaperStatus st)
    {
        var ex = _testnet;
        if (ex == null) return;
        decimal paperPrice = st.Direction != 0 ? st.EntryPrice : st.LastPrice;
        ex.OnTarget(st.Direction, paperPrice, st.LastPrice);
    }

    /// <summary>Testneti durdurur. askClose: açık test pozisyonu varsa kapatılsın mı diye sorar.</summary>
    private async Task StopTestnetAsync(bool askClose)
    {
        var ex = _testnet;
        if (ex == null) return;
        _testnet = null;
        _liveApi = null;
        _liveOptions = null;
        LiveStatus.Set(null, false);
        try
        {
            if (askClose)
            {
                var pos = await ex.GetPositionAsync(CancellationToken.None);
                if (pos.Amount != 0 && MessageBox.Show(this,
                        $"{ex.Label} hesabında açık pozisyon var: {pos.Amount.ToString(CultureInfo.InvariantCulture)} {ex.Symbol} @ {pos.EntryPrice:0.####}.\nKapatılsın mı?",
                        ex.Label, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    ex.RequestFlat(pos.MarkPrice);
            }
        }
        catch (Exception err) { AddPaperLog(new PaperEvent(DateTime.UtcNow, PaperEventKind.Warning, $"[{ex.Label}] " + err.Message)); }
        await ex.DisposeAsync();
        RefreshTestnetGrid(ex);
        lblTestnet.Text = $"{ex.Label} durduruldu.";
    }

    private void RefreshTestnetGrid() => RefreshTestnetGrid(_testnet);

    private void RefreshTestnetGrid(TestnetExecutor? ex)
    {
        if (ex == null) return;
        gridTestnet.Rows.Clear();
        foreach (var f in ex.Fills.Reverse())
        {
            int i = gridTestnet.Rows.Add(f.TimeUtc.ToLocalTime().ToString("dd.MM HH:mm:ss"), f.Action, f.Side == "BUY" ? "Al" : "Sat",
                f.Quantity.ToString(CultureInfo.CurrentCulture), f.AvgPrice.ToString("0.####"),
                f.PaperPrice > 0 ? f.PaperPrice.ToString("0.####") : "-",
                f.PaperPrice > 0 ? f.SlippagePct.ToString("0.000") : "-", f.OrderId, f.Status);
            if (f.PaperPrice > 0)
                gridTestnet.Rows[i].Cells[6].Style.ForeColor = f.SlippagePct <= 0 ? Theme.Positive : Theme.Negative;
        }
    }

    /// <summary>Test hesabının bakiye ve pozisyonunu gösterir (paper durumu her güncellendiğinde, üst üste binmeden).</summary>
    private async Task RefreshTestnetStatusAsync()
    {
        var ex = _testnet;
        if (ex == null || _testnetRefreshing) return;
        _testnetRefreshing = true;
        ex.RequestCheck();   // borsadaki stop/hedef tetiklendi mi?
        try
        {
            var bal = await ex.GetBalanceAsync(CancellationToken.None);
            var pos = await ex.GetPositionAsync(CancellationToken.None);
            if (_testnet != ex) return;
            string p = pos.Amount == 0 ? "pozisyon yok"
                : $"{(pos.Amount > 0 ? "Long" : "Short")} {Math.Abs(pos.Amount).ToString(CultureInfo.CurrentCulture)} @ {pos.EntryPrice:0.####}, açık K/Z {pos.UnrealizedPnl:N2}";
            string prot = pos.Amount == 0 ? "" :
                (ex.ActiveStop > 0 ? $" | borsada stop {ex.ActiveStop:0.####}" : "") +
                (ex.ActiveTakeProfit > 0 ? $" | borsada hedef {ex.ActiveTakeProfit:0.####}" : "") +
                (ex.Protects && ex.ActiveStop == 0 && ex.ActiveTakeProfit == 0 ? " | koruma emri yok!" : "");
            lblTestnet.Text = $"{ex.Label.ToUpperInvariant()} | bakiye {bal.WalletBalance:N2} USDT (kullanılabilir {bal.AvailableBalance:N2}) | {ex.Symbol}: {p}{prot}";
            lblTestnet.ForeColor = pos.UnrealizedPnl >= 0 ? Theme.Positive : Theme.Negative;
        }
        catch (Exception err)
        {
            lblTestnet.Text = $"{ex.Label} durumu alınamadı: " + err.Message;
            lblTestnet.ForeColor = Theme.Negative;
        }
        finally { _testnetRefreshing = false; }
    }
}
