using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Sembol arama kutusunun öneri listesi (yazılan harflere göre kripto çiftleri, hakimiyet
/// sembolleri ve Yahoo Finance'teki hisseler) ve grafiğin üstündeki büyük varlık başlığı.
/// </summary>
public partial class MarketWatchForm
{
    private readonly ListBox _suggest = new()
    {
        Visible = false, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed,
        BorderStyle = BorderStyle.FixedSingle, TabStop = false
    };
    private readonly System.Windows.Forms.Timer _suggestTimer = new() { Interval = 300 };
    private CancellationTokenSource? _suggestCts;
    private bool _settingText;
    private string _statusNote = "";
    /// <summary>Önerilerden öğrenilen varlık adları (başlıkta gösterilir).</summary>
    private readonly Dictionary<string, AssetSuggestion> _knownAssets = new(StringComparer.OrdinalIgnoreCase);

    private int Scale(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    private void SetupSymbolSuggestions()
    {
        _suggest.ItemHeight = Scale(36);
        _suggest.Font = new Font("Segoe UI", 9.5F);
        Controls.Add(_suggest);
        _suggest.BringToFront();

        _txtSymbol.TextChanged += (_, _) =>
        {
            if (_settingText) return;
            ShowSuggestions(_txtSymbol.Text, includeRemote: false);   // yerel öneriler hemen
            _suggestTimer.Stop();
            _suggestTimer.Start();                                    // hisse araması yazma bitince
        };
        _suggestTimer.Tick += async (_, _) =>
        {
            _suggestTimer.Stop();
            await ShowRemoteSuggestionsAsync(_txtSymbol.Text);
        };
        _txtSymbol.KeyDown += async (_, e) =>
        {
            switch (e.KeyCode)
            {
                case Keys.Down:
                    e.SuppressKeyPress = true;
                    if (!_suggest.Visible) { ShowSuggestions(_txtSymbol.Text, includeRemote: false); return; }
                    if (_suggest.Items.Count > 0) _suggest.SelectedIndex = Math.Min(_suggest.SelectedIndex + 1, _suggest.Items.Count - 1);
                    break;
                case Keys.Up:
                    e.SuppressKeyPress = true;
                    if (_suggest.Visible && _suggest.Items.Count > 0) _suggest.SelectedIndex = Math.Max(_suggest.SelectedIndex - 1, 0);
                    break;
                case Keys.Escape:
                    e.SuppressKeyPress = true;
                    HideSuggestions();
                    break;
                case Keys.Enter:
                    e.SuppressKeyPress = true;
                    string sym = _suggest.Visible && _suggest.SelectedItem is AssetSuggestion a ? a.Symbol : _txtSymbol.Text;
                    HideSuggestions();
                    await OpenSymbolAsync(sym);
                    break;
            }
        };
        _txtSymbol.GotFocus += (_, _) => BeginInvoke(_txtSymbol.SelectAll);
        _txtSymbol.Leave += (_, _) => BeginInvoke(() => { if (!_suggest.Focused) HideSuggestions(); });
        _suggest.Leave += (_, _) => HideSuggestions();
        _suggest.MouseClick += async (_, e) =>
        {
            int i = _suggest.IndexFromPoint(e.Location);
            if (i < 0 || _suggest.Items[i] is not AssetSuggestion a) return;
            HideSuggestions();
            await OpenSymbolAsync(a.Symbol);
        };
        _suggest.MouseMove += (_, e) =>
        {
            int i = _suggest.IndexFromPoint(e.Location);
            if (i >= 0 && i != _suggest.SelectedIndex) _suggest.SelectedIndex = i;
        };
        _suggest.DrawItem += DrawSuggestion;
        Resize += (_, _) => HideSuggestions();
    }

    private void ShowSuggestions(string text, bool includeRemote, List<AssetSuggestion>? remote = null)
    {
        string q = text.Trim();
        if (q.Length == 0) { HideSuggestions(); return; }
        var items = AssetCatalog.MatchLocal(q, 8);
        if (remote != null)
            foreach (var r in remote)
                if (!items.Any(x => string.Equals(x.Symbol, r.Symbol, StringComparison.OrdinalIgnoreCase))) items.Add(r);
        // daha önce görülen hisseler de yerelde aranır (ağ cevabını beklemeden)
        if (!includeRemote)
        {
            string fq = AssetCatalog.FoldTurkish(q).ToUpperInvariant();
            foreach (var k in _knownAssets.Values.Where(a => a.Source == AssetSource.Yahoo &&
                         (a.Symbol.StartsWith(fq, StringComparison.OrdinalIgnoreCase) ||
                          AssetCatalog.FoldTurkish(a.Name).ToUpperInvariant().Contains(fq))).Take(4))
                if (!items.Any(x => x.Symbol == k.Symbol)) items.Add(k);
        }
        foreach (var a in items) _knownAssets[a.Symbol] = a;

        if (items.Count == 0) { if (includeRemote) HideSuggestions(); return; }

        string? selected = (_suggest.SelectedItem as AssetSuggestion)?.Symbol;
        _suggest.BeginUpdate();
        _suggest.Items.Clear();
        foreach (var a in items.Take(14)) _suggest.Items.Add(a);
        _suggest.EndUpdate();

        // seçim: önceki seçim korunur; yoksa yazılanla başlayan ilk öneri (Enter onu açar)
        int idx = selected == null ? -1 : items.FindIndex(a => a.Symbol == selected);
        if (idx < 0)
        {
            string fq = AssetCatalog.FoldTurkish(q).ToUpperInvariant();
            idx = items.FindIndex(a => a.Symbol.StartsWith(fq, StringComparison.OrdinalIgnoreCase));
        }
        _suggest.SelectedIndex = idx < _suggest.Items.Count ? idx : -1;

        var pt = PointToClient(_txtSymbol.Parent!.PointToScreen(new Point(_txtSymbol.Left, _txtSymbol.Bottom + 1)));
        int rows = Math.Min(_suggest.Items.Count, 10);
        _suggest.SetBounds(pt.X, pt.Y, Math.Max(Scale(480), _txtSymbol.Width), rows * _suggest.ItemHeight + Scale(4));
        _suggest.BackColor = Theme.IsDark ? Color.FromArgb(32, 34, 38) : Color.White;
        _suggest.Visible = true;
        _suggest.BringToFront();
    }

    private async Task ShowRemoteSuggestionsAsync(string text)
    {
        string q = text.Trim();
        _suggestCts?.Cancel();
        if (q.Length < 2 || !_txtSymbol.Focused) return;
        var cts = _suggestCts = new CancellationTokenSource();
        try
        {
            var remote = await _assets.Yahoo.SearchAsync(q, cts.Token);
            if (cts.IsCancellationRequested || _txtSymbol.Text.Trim() != q || !_txtSymbol.Focused) return;
            ShowSuggestions(q, includeRemote: true, remote);
        }
        catch { /* ağ hatası: sadece yerel öneriler kalır */ }
    }

    private void HideSuggestions()
    {
        _suggestTimer.Stop();
        _suggestCts?.Cancel();
        _suggest.Visible = false;
    }

    private void DrawSuggestion(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _suggest.Items[e.Index] is not AssetSuggestion a) return;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        var back = sel ? (Theme.IsDark ? Color.FromArgb(37, 60, 110) : Color.FromArgb(219, 234, 254)) : _suggest.BackColor;
        using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);

        var r = e.Bounds;
        int pad = Scale(8);
        var badgeColor = a.Source switch
        {
            AssetSource.Binance => Color.FromArgb(240, 185, 11),
            AssetSource.Dominance => Color.FromArgb(139, 92, 246),
            _ => a.Symbol.EndsWith(".IS", StringComparison.OrdinalIgnoreCase) ? Color.FromArgb(220, 38, 38) : Color.FromArgb(37, 99, 235)
        };
        using (var b = new SolidBrush(badgeColor))
            e.Graphics.FillRectangle(b, r.X + Scale(3), r.Y + Scale(6), Scale(4), r.Height - Scale(12));

        using var bold = new Font(_suggest.Font, FontStyle.Bold);
        var text = Theme.IsDark ? Color.FromArgb(230, 232, 236) : Color.FromArgb(17, 24, 39);
        int symW = Scale(130);
        TextRenderer.DrawText(e.Graphics, a.Symbol, bold, new Rectangle(r.X + pad + Scale(4), r.Y, symW, r.Height / 2 + Scale(4)),
            text, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, a.Name, _suggest.Font, new Rectangle(r.X + pad + Scale(4), r.Y + r.Height / 2, r.Width - pad * 2, r.Height / 2),
            Theme.Muted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis);
        string where = a.Source == AssetSource.Binance ? "Binance · Kripto" : a.Source == AssetSource.Dominance ? "Hakimiyet · CoinGecko" : a.Exchange;
        TextRenderer.DrawText(e.Graphics, where, _suggest.Font, new Rectangle(r.X + symW, r.Y, r.Width - symW - pad, r.Height / 2 + Scale(4)),
            Theme.Muted, TextFormatFlags.Right | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis);
    }

    // ================================================================= büyük başlık

    /// <summary>Açık varlığın adı / kaynağı: grafiğin üstünde büyük yazılır.</summary>
    private void UpdateHeaderTitle()
    {
        string s = _settings.Symbol;
        if (_lblBigSymbol.Text != s) _lblBigPrice.Text = "";
        _lblBigSymbol.Text = s;
        _lblBigSymbol.ForeColor = Theme.Text;
        _lblAssetName.Text = $"{AssetName(s)}  ·  {SourceDescription(s)}  ·  {_settings.Interval}";
        _lblAssetName.ForeColor = Theme.Muted;
        _settingText = true;
        try { if (!_txtSymbol.Focused) _txtSymbol.Text = s; }
        finally { _settingText = false; }
    }

    private string AssetName(string symbol)
    {
        switch (AssetCatalog.Classify(symbol))
        {
            case AssetSource.Dominance:
                return AssetCatalog.DominanceList.First(d => string.Equals(d.Symbol, symbol, StringComparison.OrdinalIgnoreCase)).Name;
            case AssetSource.Yahoo:
                var meta = YahooFinanceService.CachedMeta(symbol);
                if (meta != null && meta.Name.Length > 0) return meta.Name + (meta.Currency.Length > 0 ? $" ({meta.Currency})" : "");
                return _knownAssets.TryGetValue(symbol, out var k) ? k.Name : symbol;
            default:
                var local = AssetCatalog.MatchLocal(symbol, 1).FirstOrDefault(a => a.Symbol == symbol);
                return local?.Name ?? symbol;
        }
    }

    private static string SourceDescription(string symbol)
    {
        switch (AssetCatalog.Classify(symbol))
        {
            case AssetSource.Dominance:
                return "CoinGecko · Piyasa hakimiyeti";
            case AssetSource.Yahoo:
                var meta = YahooFinanceService.CachedMeta(symbol);
                string ex = meta?.Exchange is { Length: > 0 } e ? e : symbol.EndsWith(".IS", StringComparison.OrdinalIgnoreCase) ? "Istanbul" : "Borsa";
                if (symbol.EndsWith(".IS", StringComparison.OrdinalIgnoreCase)) ex = "Borsa İstanbul";
                return $"Yahoo Finance · {ex}";
            default:
                return "Binance · Spot";
        }
    }

    /// <summary>Kaynağın sınırlaması: durum satırında gösterilir.</summary>
    private static string StatusNoteFor(string symbol) => AssetCatalog.Classify(symbol) switch
    {
        AssetSource.Dominance => "Hakimiyet geçmişi uygulama açıkken yerel olarak birikir",
        AssetSource.Yahoo when symbol.EndsWith(".IS", StringComparison.OrdinalIgnoreCase) => "BIST verisi ~15 dk gecikmeli",
        AssetSource.Yahoo => "Hisse verisi gecikmeli olabilir",
        _ => ""
    };
}
