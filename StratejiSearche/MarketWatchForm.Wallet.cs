using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Piyasa takibi: cüzdan. Kullanıcı elindeki coinleri miktar ve alış fiyatıyla girer;
/// izleme listesiyle aynı anlık fiyatlarla her coinin ve toplamın kâr/zararı gösterilir.
/// Sadece kayıt tutulur, borsaya emir gönderilmez.
/// </summary>
public partial class MarketWatchForm
{
    private readonly List<WalletHolding> _wallet = WalletStore.Load();
    private WalletForm? _walletForm;
    private Button _btnWallet = null!;
    private readonly Label _detWallet = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), Margin = new Padding(3, 6, 3, 0) };

    internal List<WalletHolding> Wallet => _wallet;

    private Button CreateWalletButton()
    {
        _btnWallet = AutoButton("💼 Cüzdan");
        _tips.SetToolTip(_btnWallet, "Elinizdeki coinler: alış fiyatına göre anlık kâr / zarar");
        _btnWallet.Click += (_, _) => ShowWallet();
        return _btnWallet;
    }

    private void ShowWallet()
    {
        if (_walletForm == null || _walletForm.IsDisposed)
        {
            _walletForm = new WalletForm(this);
            _walletForm.Show(this);
        }
        else
        {
            if (_walletForm.WindowState == FormWindowState.Minimized) _walletForm.WindowState = FormWindowState.Normal;
            _walletForm.Activate();
        }
    }

    /// <summary>İzleme listesinin bildiği son fiyatlar.</summary>
    internal Dictionary<string, decimal> LastPrices() => _tickers.ToDictionary(kv => kv.Key, kv => kv.Value.LastPrice);

    internal decimal? LastPriceOf(string symbol) => _tickers.TryGetValue(symbol, out var t) ? t.LastPrice : null;

    /// <summary>Sembol Binance'te var mı? Varsa fiyatı da hemen alınır (cüzdan beklemeden dolsun).</summary>
    internal async Task<bool> EnsureSymbolAsync(string symbol)
    {
        // cüzdan USDT bazlı kripto içindir: hisse / hakimiyet sembolleri eklenmez
        if (AssetCatalog.Classify(symbol) != AssetSource.Binance) return false;
        if (_tickers.ContainsKey(symbol)) return true;
        try
        {
            var t = await _market.GetTickerAsync(symbol);
            if (t == null) return false;
            _tickers[symbol] = t;
            return true;
        }
        catch (Exception ex)
        {
            ShowError("Fiyat alınamadı: " + ex.Message);
            return false;
        }
    }

    /// <summary>Cüzdan değişti: kaydet, izleme listesindeki CÜZDAN grubunu eşitle ve tüm görünümleri yenile.</summary>
    internal void WalletChanged()
    {
        try { WalletStore.Save(_wallet); } catch (Exception ex) { ShowError("Cüzdan kaydedilemedi: " + ex.Message); }
        if (WalletGroup.Sync(_settings, _wallet))
        {
            _settings.Save();
            int scroll = _grid.FirstDisplayedScrollingRowIndex;
            RebuildWatchlist();
            if (scroll >= 0 && scroll < _grid.Rows.Count) _grid.FirstDisplayedScrollingRowIndex = scroll;
        }
        UpdateWalletViews();
    }

    internal Task OpenSymbolFromWalletAsync(string symbol) => OpenSymbolAsync(symbol);

    internal string CurrentSymbolForWallet => _settings.Symbol;

    /// <summary>Düğmedeki toplam, detay panelindeki satır ve açık cüzdan penceresi yenilenir.</summary>
    private void UpdateWalletViews()
    {
        if (_btnWallet != null)
        {
            var main = WalletCalculator.Totals(WalletCalculator.Evaluate(_wallet, LastPrices())).FirstOrDefault();
            if (main == null || main.Cost == 0)
            {
                _btnWallet.Text = "💼 Cüzdan";
                _btnWallet.ForeColor = Theme.Text;
            }
            else
            {
                _btnWallet.Text = $"💼 Cüzdan {FormatPct(main.PnlPct)}";
                _btnWallet.ForeColor = main.Pnl >= 0 ? Theme.Positive : Theme.Negative;
            }
        }
        UpdateWalletDetail();
        if (_walletForm is { IsDisposed: false }) _walletForm.RefreshRows();
    }

    /// <summary>Seçili sembol cüzdanda varsa detay panelinde miktar ve kâr/zararı yazılır.</summary>
    private void UpdateWalletDetail()
    {
        var mine = _wallet.Where(h => h.Symbol == _settings.Symbol).ToList();
        if (mine.Count == 0) { _detWallet.Text = ""; _detWallet.Visible = false; return; }
        _detWallet.Visible = true;
        string coin = WalletCalculator.BaseOf(_settings.Symbol);
        decimal qty = mine.Sum(h => h.Quantity);
        var t = WalletCalculator.Totals(WalletCalculator.Evaluate(mine, LastPrices())).FirstOrDefault();
        if (t == null || t.Missing > 0)
        {
            _detWallet.Text = $"Cüzdanda: {FormatQty(qty)} {coin}";
            _detWallet.ForeColor = Theme.Text;
            return;
        }
        _detWallet.Text = $"Cüzdanda: {FormatQty(qty)} {coin}   K/Z: {FormatMoney(t.Pnl, true)} {t.Quote} ({FormatPct(t.PnlPct)})";
        _detWallet.ForeColor = t.Pnl >= 0 ? Theme.Positive : Theme.Negative;
    }

    // ------------------------------------------------------------ biçimler

    internal static string FormatQty(decimal q) => q.ToString("#,0.########", CultureInfo.CurrentCulture);

    internal static string FormatMoney(decimal v, bool sign = false)
    {
        string s = Math.Abs(v) >= 1 ? v.ToString("#,0.00", CultureInfo.CurrentCulture) : FormatPrice(v);
        return sign && v > 0 ? "+" + s : s;
    }

    internal static string FormatPct(double? p) =>
        p is not { } x ? "-" : $"{(x > 0 ? "+" : "")}{x.ToString("0.00", CultureInfo.CurrentCulture)}%";
}

/// <summary>Cüzdan penceresi: coinler, alış fiyatı, güncel fiyat, kâr/zarar ve toplam.</summary>
internal sealed class WalletForm : Form
{
    private readonly MarketWatchForm _owner;
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly Label _total = new()
    {
        Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 6, 8, 8), Font = new Font("Segoe UI", 11F, FontStyle.Bold)
    };

    public WalletForm(MarketWatchForm owner)
    {
        _owner = owner;
        Text = "Cüzdan";
        Font = new Font("Segoe UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1000, 480);
        MinimumSize = new Size(700, 300);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        void Col(string name, string header, float weight, bool right = true)
        {
            var c = new DataGridViewTextBoxColumn { Name = name, HeaderText = header, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (right) c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            _grid.Columns.Add(c);
        }
        Col("coin", "Coin", 12, right: false);
        Col("qty", "Miktar", 12);
        Col("buy", "Alış fiyatı", 12);
        Col("last", "Güncel", 12);
        Col("cost", "Maliyet", 13);
        Col("value", "Değer", 13);
        Col("pnl", "K/Z", 13);
        Col("pct", "K/Z %", 9);
        Col("note", "Not", 14, right: false);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
        var btnAdd = MarketWatchForm.AutoButton("➕ Coin ekle");
        var btnEdit = MarketWatchForm.AutoButton("Düzenle");
        var btnDel = MarketWatchForm.AutoButton("Sil");
        var btnOpen = MarketWatchForm.AutoButton("Grafikte aç");
        bar.Controls.AddRange(new Control[] { btnAdd, btnEdit, btnDel, btnOpen });

        var info = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, ForeColor = Theme.Muted, Padding = new Padding(6, 0, 6, 4),
            Text = "Fiyatlar izleme listesiyle birlikte ~10 sn'de bir güncellenir. Kâr/zarar komisyonsuz hesaplanır; " +
                   "aynı coini farklı fiyatlardan aldıysanız her alımı ayrı satır olarak ekleyebilirsiniz."
        };

        Controls.Add(_grid);
        Controls.Add(_total);
        Controls.Add(info);
        Controls.Add(bar);

        btnAdd.Click += (_, _) => AddHolding();
        btnEdit.Click += (_, _) => EditSelected();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) EditSelected(); };
        btnDel.Click += (_, _) => DeleteSelected();
        _grid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) { e.Handled = true; DeleteSelected(); } };
        btnOpen.Click += async (_, _) => { if (Selected() is { } h) await _owner.OpenSymbolFromWalletAsync(h.Symbol); };

        Theme.Attach(this);
        RefreshRows();
    }

    private WalletHolding? Selected() =>
        _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Tag as WalletHolding : null;

    private void AddHolding()
    {
        string sym = _owner.CurrentSymbolForWallet;
        var h = new WalletHolding { Symbol = sym, BuyPrice = _owner.LastPriceOf(sym) ?? 0 };
        using var dlg = new WalletEditForm(_owner, h, isNew: true);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _owner.Wallet.Add(h);
        _owner.WalletChanged();
        SelectHolding(h);
    }

    private void EditSelected()
    {
        if (Selected() is not { } h) return;
        using var dlg = new WalletEditForm(_owner, h, isNew: false);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _owner.WalletChanged();
        SelectHolding(h);
    }

    private void DeleteSelected()
    {
        if (Selected() is not { } h) return;
        if (MessageBox.Show(this, $"{WalletCalculator.BaseOf(h.Symbol)} ({MarketWatchForm.FormatQty(h.Quantity)} adet) cüzdandan silinsin mi?",
                "Cüzdandan sil", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _owner.Wallet.Remove(h);
        _owner.WalletChanged();
    }

    private void SelectHolding(WalletHolding h)
    {
        _grid.ClearSelection();
        foreach (DataGridViewRow r in _grid.Rows)
            if (ReferenceEquals(r.Tag, h)) { r.Selected = true; break; }
    }

    /// <summary>Satırları ve toplamı güncel fiyatlarla yeniden yazar (seçim ve kaydırma korunur).</summary>
    internal void RefreshRows()
    {
        var selected = Selected();
        int firstRow = _grid.FirstDisplayedScrollingRowIndex;
        var rows = WalletCalculator.Evaluate(_owner.Wallet, _owner.LastPrices());

        if (_grid.Rows.Count != rows.Count)
        {
            _grid.Rows.Clear();
            foreach (var _ in rows) _grid.Rows.Add();
        }
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var gr = _grid.Rows[i];
            string quote = WalletCalculator.QuoteOf(r.Holding.Symbol) ?? "";
            gr.Tag = r.Holding;
            gr.Cells["coin"].Value = WalletCalculator.BaseOf(r.Holding.Symbol) + (quote is "USDT" or "" ? "" : "/" + quote);
            gr.Cells["qty"].Value = MarketWatchForm.FormatQty(r.Holding.Quantity);
            gr.Cells["buy"].Value = MarketWatchForm.FormatPrice(r.Holding.BuyPrice);
            gr.Cells["last"].Value = r.Price is { } p ? MarketWatchForm.FormatPrice(p) : "…";
            gr.Cells["cost"].Value = MarketWatchForm.FormatMoney(r.Cost);
            gr.Cells["value"].Value = r.Value is { } v ? MarketWatchForm.FormatMoney(v) : "-";
            gr.Cells["pnl"].Value = r.Pnl is { } pnl ? MarketWatchForm.FormatMoney(pnl, true) : "-";
            gr.Cells["pct"].Value = MarketWatchForm.FormatPct(r.PnlPct);
            gr.Cells["note"].Value = r.Holding.Note;
            var color = r.Pnl is not { } x ? Theme.Muted : x >= 0 ? Theme.Positive : Theme.Negative;
            gr.Cells["pnl"].Style.ForeColor = color;
            gr.Cells["pct"].Style.ForeColor = color;
        }

        if (selected != null) SelectHolding(selected);
        else _grid.ClearSelection();
        if (firstRow >= 0 && firstRow < _grid.Rows.Count) _grid.FirstDisplayedScrollingRowIndex = firstRow;

        var totals = WalletCalculator.Totals(rows);
        if (totals.Count == 0)
        {
            _total.Text = "Cüzdan boş. \"➕ Coin ekle\" ile elinizdeki coini, miktarını ve alış fiyatını girin.";
            _total.ForeColor = Theme.Muted;
            return;
        }
        _total.Text = string.Join(Environment.NewLine, totals.Select(t =>
            $"Toplam ({t.Quote}):  maliyet {MarketWatchForm.FormatMoney(t.Cost)}   değer {MarketWatchForm.FormatMoney(t.Value)}   " +
            $"K/Z {MarketWatchForm.FormatMoney(t.Pnl, true)} ({MarketWatchForm.FormatPct(t.PnlPct)})" +
            (t.Missing > 0 ? $"   · {t.Missing} coinin fiyatı henüz yok, toplama katılmadı" : "")));
        var main = totals[0];
        _total.ForeColor = main.Cost == 0 ? Theme.Muted : main.Pnl >= 0 ? Theme.Positive : Theme.Negative;
    }
}

/// <summary>Cüzdana coin ekleme / düzenleme penceresi.</summary>
internal sealed class WalletEditForm : Form
{
    private readonly MarketWatchForm _owner;
    private readonly WalletHolding _target;
    private readonly TextBox _coin = new() { Width = 140, CharacterCasing = CharacterCasing.Upper };
    private readonly TextBox _qty = new() { Width = 140 };
    private readonly TextBox _buy = new() { Width = 140 };
    private readonly TextBox _note = new() { Width = 300 };
    private readonly Label _preview = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 8, 3, 3) };

    public WalletEditForm(MarketWatchForm owner, WalletHolding target, bool isNew)
    {
        _owner = owner;
        _target = target;
        Text = isNew ? "Cüzdana coin ekle" : "Cüzdan kaydını düzenle";
        Font = new Font("Segoe UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);

        _coin.Text = target.Symbol;
        _qty.Text = target.Quantity > 0 ? target.Quantity.ToString("0.##########", CultureInfo.CurrentCulture) : "";
        _buy.Text = target.BuyPrice > 0 ? target.BuyPrice.ToString("0.##########", CultureInfo.CurrentCulture) : "";
        _note.Text = target.Note;

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        void Row(string label, Control c, string? hint = null)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 8, 3) });
            if (hint == null) { grid.Controls.Add(c); return; }
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            p.Controls.Add(c);
            p.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(6, 7, 3, 3) });
            grid.Controls.Add(p);
        }
        Row("Coin:", _coin, "ör. BTC, ETH, SOLUSDT, BTCTRY");
        Row("Miktar:", _qty, "elinizdeki adet");
        Row("Alış fiyatı:", _buy, "bir coin için ödediğiniz fiyat");
        Row("Not:", _note);

        var btnOk = MarketWatchForm.AutoButton("Kaydet");
        var btnCancel = MarketWatchForm.AutoButton("İptal");
        btnCancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.Add(btnOk);
        buttons.Controls.Add(btnCancel);

        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.Add(grid);
        root.Controls.Add(_preview);
        root.Controls.Add(buttons);
        Controls.Add(root);
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        _coin.TextChanged += (_, _) => UpdatePreview();
        _qty.TextChanged += (_, _) => UpdatePreview();
        _buy.TextChanged += (_, _) => UpdatePreview();
        btnOk.Click += async (_, _) =>
        {
            btnOk.Enabled = false;
            try { if (await ValidateAndApplyAsync()) { DialogResult = DialogResult.OK; Close(); } }
            finally { if (!IsDisposed) btnOk.Enabled = true; }
        };

        Theme.Attach(this);
        UpdatePreview();
        Shown += (_, _) => (isNew && _qty.Text.Length == 0 ? _qty : _coin).Focus();
    }

    /// <summary>Girilen değerlerle anlık kâr/zarar ön izlemesi.</summary>
    private void UpdatePreview()
    {
        string? sym = WalletCalculator.NormalizeSymbol(_coin.Text);
        if (sym == null || !WalletCalculator.TryParseNumber(_qty.Text, out var q) || q <= 0
            || !WalletCalculator.TryParseNumber(_buy.Text, out var b) || b <= 0)
        {
            _preview.Text = "Coin, miktar ve alış fiyatını girin.";
            _preview.ForeColor = Theme.Muted;
            return;
        }
        var r = WalletCalculator.Evaluate(new WalletHolding { Symbol = sym, Quantity = q, BuyPrice = b }, _owner.LastPriceOf(sym));
        string quote = WalletCalculator.QuoteOf(sym) ?? "";
        if (r.Pnl is not { } pnl)
        {
            _preview.Text = $"{sym} · maliyet {MarketWatchForm.FormatMoney(r.Cost)} {quote} (güncel fiyat kaydedince alınır)";
            _preview.ForeColor = Theme.Muted;
            return;
        }
        _preview.Text = $"{sym} · maliyet {MarketWatchForm.FormatMoney(r.Cost)}  →  şu an {MarketWatchForm.FormatMoney(r.Value!.Value)} {quote}   " +
                        $"K/Z {MarketWatchForm.FormatMoney(pnl, true)} ({MarketWatchForm.FormatPct(r.PnlPct)})";
        _preview.ForeColor = pnl >= 0 ? Theme.Positive : Theme.Negative;
    }

    private async Task<bool> ValidateAndApplyAsync()
    {
        string? sym = WalletCalculator.NormalizeSymbol(_coin.Text);
        if (sym == null) { Warn("Coin adını girin (ör. BTC).", _coin); return false; }
        if (!WalletCalculator.TryParseNumber(_qty.Text, out var q) || q <= 0) { Warn("Miktar sıfırdan büyük bir sayı olmalı.", _qty); return false; }
        if (!WalletCalculator.TryParseNumber(_buy.Text, out var b) || b <= 0) { Warn("Alış fiyatı sıfırdan büyük bir sayı olmalı.", _buy); return false; }
        if (!await _owner.EnsureSymbolAsync(sym)) { Warn($"{sym} Binance'te bulunamadı. Coin adını kontrol edin.", _coin); return false; }

        _target.Symbol = sym;
        _target.Quantity = q;
        _target.BuyPrice = b;
        _target.Note = _note.Text.Trim();
        return true;
    }

    private void Warn(string msg, Control focus)
    {
        MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        focus.Focus();
    }
}
