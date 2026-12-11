using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// "Botlar" sekmesi: Grid bot ve DCA bot backtestleri. Sembol, zaman dilimi ve gün sayısı üst çubuktan alınır.
/// Botlar spot gibi çalışır (kaldıraç, funding, short yok).
/// </summary>
public partial class Form1
{
    // ---- grid
    private TextBox txtGridLower = null!, txtGridUpper = null!, txtGridSl = null!, txtGridTp = null!;
    private NumericUpDown numGridCount = null!, numGridInvest = null!, numGridFee = null!;
    private ComboBox cmbGridSpacing = null!;
    private Label lblGridSummary = null!, lblGridHint = null!;
    private DataGridView gridGridFills = null!, gridGridCompare = null!;
    private ScottPlot.WinForms.FormsPlot plotGridPrice = null!, plotGridEquity = null!;
    private Button btnGridRun = null!;

    // ---- dca
    private NumericUpDown numDcaBase = null!, numDcaSo = null!, numDcaMaxSo = null!, numDcaDev = null!, numDcaStep = null!,
        numDcaVol = null!, numDcaTp = null!, numDcaSl = null!, numDcaCooldown = null!, numDcaFee = null!;
    private ComboBox cmbDcaStart = null!;
    private Label lblDcaSummary = null!, lblDcaPlan = null!;
    private DataGridView gridDcaDeals = null!;
    private ScottPlot.WinForms.FormsPlot plotDcaPrice = null!, plotDcaEquity = null!;
    private Button btnDcaRun = null!;

    private TabPage BuildBotsTab()
    {
        var page = new TabPage("Botlar");
        var tabs = new TabControl { Dock = DockStyle.Fill };
        _botTabs = tabs;
        tabs.TabPages.Add(BuildGridPage());
        tabs.TabPages.Add(BuildDcaPage());
        AddTrendBotPages(tabs);
        tabs.TabPages.Add(BuildBotSweepPage());
        page.Controls.Add(tabs);
        Action redraw = () => { _gridRedraw?.Invoke(); _dcaRedraw?.Invoke(); RedrawTrendBots(); };
        Theme.Changed += redraw;
        FormClosed += (_, _) => Theme.Changed -= redraw;
        return page;
    }

    private Action? _gridRedraw, _dcaRedraw;

    private static Label BotLabel(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(8, 8, 3, 0) };

    private static NumericUpDown BotNum(decimal min, decimal max, decimal value, int decimals, int width, decimal inc = 1) =>
        new() { Minimum = min, Maximum = max, Value = value, DecimalPlaces = decimals, Width = width, Increment = inc };

    private static DataGridView BotGrid() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false
    };

    private static double ParsePrice(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        if (PriceText.TryParse(text, out var v)) return v;
        throw new FormatException($"'{text.Trim()}' geçerli bir fiyat değil. Örnek: 40016,21");
    }

    private static string P(double v) => DrawingGeometry.FormatPrice(v);

    private async Task<List<Candle>?> LoadBotCandlesAsync()
    {
        string symbol = (string)cmbSymbol.SelectedItem!;
        string interval = (string)cmbInterval.SelectedItem!;
        var candles = await _repo.GetCandlesAsync(symbol, interval, DateTime.UtcNow.AddDays(-(int)numDays.Value),
            new Progress<string>(m => lblStatus.Text = m));
        if (candles.Count < 50) { MessageBox.Show("Yeterli veri yok. Gün sayısını artır."); return null; }
        return candles;
    }

    // ================================================================= Grid bot

    private TabPage BuildGridPage()
    {
        var page = new TabPage("Grid Bot");
        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };
        txtGridLower = new TextBox { Width = 90 };
        txtGridUpper = new TextBox { Width = 90 };
        var btnAuto = new Button { Text = "Aralığı veriden öner", AutoSize = true, Height = 28 };
        numGridCount = BotNum(2, 500, 20, 0, 60);
        cmbGridSpacing = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        cmbGridSpacing.Items.AddRange(new object[] { "Aritmetik", "Geometrik" });
        cmbGridSpacing.SelectedIndex = 0;
        numGridInvest = BotNum(10, 10_000_000, 1000, 0, 90, 100);
        numGridFee = BotNum(0, 1, 0.1m, 3, 60, 0.01m);
        txtGridSl = new TextBox { Width = 80 };
        txtGridTp = new TextBox { Width = 80 };
        btnGridRun = new Button { Text = "Grid Botu Test Et", AutoSize = true, Height = 30 };

        top.Controls.Add(BotLabel("Alt fiyat:")); top.Controls.Add(txtGridLower);
        top.Controls.Add(BotLabel("Üst fiyat:")); top.Controls.Add(txtGridUpper);
        top.Controls.Add(btnAuto);
        top.Controls.Add(BotLabel("Izgara sayısı:")); top.Controls.Add(numGridCount);
        top.Controls.Add(BotLabel("Aralık tipi:")); top.Controls.Add(cmbGridSpacing);
        top.Controls.Add(BotLabel("Yatırım (USDT):")); top.Controls.Add(numGridInvest);
        top.Controls.Add(BotLabel("Komisyon %:")); top.Controls.Add(numGridFee);
        top.Controls.Add(BotLabel("Stop fiyatı:")); top.Controls.Add(txtGridSl);
        top.Controls.Add(BotLabel("Kâr al fiyatı:")); top.Controls.Add(txtGridTp);
        top.Controls.Add(btnGridRun);

        lblGridHint = new Label
        {
            AutoSize = true, Padding = new Padding(6, 0, 6, 4), ForeColor = Theme.Muted,
            Text = "Spot grid bot: fiyat aralığı basamaklara bölünür; her basamakta alt seviyeden alınır, bir üst seviyeden satılır. " +
                   "Yatay piyasada kazandırır; fiyat aralığın altına düşerse elde coin kalır, üstüne çıkarsa bot tamamen nakde geçer. " +
                   "Stop ve kâr al boş bırakılabilir. Sembol, zaman dilimi ve gün sayısı üst çubuktan alınır."
        };
        lblGridSummary = new Label { AutoSize = true, Padding = new Padding(6, 4, 6, 4), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold) };

        plotGridPrice = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        plotGridEquity = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        gridGridFills = BotGrid();
        foreach (var h in new[] { "Zaman", "İşlem", "Fiyat", "Miktar", "Basamak", "Döngü kârı" })
            gridGridFills.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, SortMode = DataGridViewColumnSortMode.NotSortable });
        gridGridCompare = BotGrid();
        foreach (var h in new[] { "Izgara", "Basamak kârı %", "Döngü", "Izgara kârı", "Toplam getiri %", "MaxDD %" })
            gridGridCompare.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, SortMode = DataGridViewColumnSortMode.NotSortable });

        var inner = new TabControl { Dock = DockStyle.Fill };
        var tPrice = new TabPage("Fiyat ve ızgara"); tPrice.Controls.Add(plotGridPrice);
        var tEq = new TabPage("Sermaye eğrisi"); tEq.Controls.Add(plotGridEquity);
        var tFills = new TabPage("Emirler"); tFills.Controls.Add(gridGridFills);
        var tCmp = new TabPage("Izgara sayısı karşılaştırması"); tCmp.Controls.Add(gridGridCompare);
        inner.TabPages.AddRange(new[] { tPrice, tEq, tFills, tCmp });

        page.Controls.Add(BotLayout(top, lblGridHint, lblGridSummary, inner));

        btnAuto.Click += async (_, _) =>
        {
            try
            {
                var c = await LoadBotCandlesAsync();
                if (c == null) return;
                var (lo, hi) = GridBot.SuggestRange(c);
                txtGridLower.Text = PriceText.Format(lo);
                txtGridUpper.Text = PriceText.Format(hi);
                lblStatus.Text = $"Önerilen aralık: verideki en düşük ve en yüksek fiyat (±%2). Son fiyat: {P((double)c[^1].Close)}";
            }
            catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; }
        };
        btnGridRun.Click += BtnGridRun_Click;
        cmbSymbol.SelectedIndexChanged += (_, _) => { txtGridLower.Text = txtGridUpper.Text = txtGridSl.Text = txtGridTp.Text = ""; };
        return page;
    }

    /// <summary>Grid sekmesindeki ayarlar; aralık boşsa veriden önerilir ve kutulara yazılır.</summary>
    private GridBotSettings ReadGridSettings(List<Candle> candles)
    {
        if (txtGridLower.Text.Trim().Length == 0 || txtGridUpper.Text.Trim().Length == 0)
        {
            var (lo, hi) = GridBot.SuggestRange(candles);
            txtGridLower.Text = PriceText.Format(lo);
            txtGridUpper.Text = PriceText.Format(hi);
        }
        return new GridBotSettings
        {
            Lower = ParsePrice(txtGridLower.Text),
            Upper = ParsePrice(txtGridUpper.Text),
            Grids = (int)numGridCount.Value,
            Spacing = cmbGridSpacing.SelectedIndex == 1 ? GridSpacing.Geometric : GridSpacing.Arithmetic,
            Investment = (double)numGridInvest.Value,
            FeeRate = (double)numGridFee.Value / 100,
            StopLoss = ParsePrice(txtGridSl.Text),
            TakeProfit = ParsePrice(txtGridTp.Text)
        };
    }

    private static Control BotLayout(Control top, Control hint, Control summary, Control body)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(hint, 0, 1);
        layout.Controls.Add(summary, 0, 2);
        layout.Controls.Add(body, 0, 3);
        return layout;
    }

    private async void BtnGridRun_Click(object? sender, EventArgs e)
    {
        btnGridRun.Enabled = false;
        try
        {
            var candles = await LoadBotCandlesAsync();
            if (candles == null) return;
            var s = ReadGridSettings(candles);
            GridBot.Validate(s);
            lblStatus.Text = "Grid bot test ediliyor...";
            var (r, compare) = await Task.Run(() =>
            {
                var main = GridBot.Run(candles, s);
                var counts = new[] { 5, 10, 20, 30, 50, 75, 100, 150 }.Append(s.Grids).Distinct().OrderBy(x => x);
                var cmp = counts.Select(n =>
                {
                    var cs = new GridBotSettings
                    {
                        Lower = s.Lower, Upper = s.Upper, Grids = n, Spacing = s.Spacing, Investment = s.Investment,
                        FeeRate = s.FeeRate, StopLoss = s.StopLoss, TakeProfit = s.TakeProfit
                    };
                    return (n, GridBot.ProfitPerGridPct(cs), GridBot.Run(candles, cs));
                }).ToList();
                return (main, cmp);
            });
            ShowGrid(candles, s, r, compare);
            lblStatus.Text = $"Grid bot testi tamamlandı. Veri: {candles[0].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd}";
        }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(ex.Message, "Grid bot"); }
        finally { btnGridRun.Enabled = true; }
    }

    private void ShowGrid(List<Candle> candles, GridBotSettings s, GridBotResult r, List<(int N, double PerGrid, GridBotResult R)> compare)
    {
        var inv = CultureInfo.CurrentCulture;
        string sym = (string)cmbSymbol.SelectedItem!, interval = (string)cmbInterval.SelectedItem!;
        double unrealized = r.Equity[^1] - s.Investment - r.GridProfit;
        lblGridSummary.Text =
            $"{sym} {interval} | {s.Grids} ızgara ({(s.Spacing == GridSpacing.Geometric ? "geometrik" : "aritmetik")}) | aralık {P(s.Lower)} – {P(s.Upper)} | " +
            $"basamak başına kâr ≈ %{r.ProfitPerGridPct.ToString("0.00", inv)}\n" +
            $"Toplam getiri: %{r.ReturnPct.ToString("0.00", inv)} | Al-Tut: %{r.BuyHoldPct.ToString("0.00", inv)} | " +
            $"Izgara kârı: {r.GridProfit.ToString("0.00", inv)} USDT (%{r.GridProfitPct.ToString("0.00", inv)}) | " +
            $"Fiyat farkı (gerçekleşmemiş): {unrealized.ToString("0.00", inv)} USDT | Döngü: {r.RoundTrips} | MaxDD: %{r.MaxDrawdownPct.ToString("0.0", inv)} | " +
            $"Aralıkta kalma: %{r.InRangePct.ToString("0", inv)} | Komisyon: {r.Fees.ToString("0.00", inv)}" +
            (r.StopReason != null ? $" | Bot durdu: {r.StopReason} ({r.StopTime:yyyy-MM-dd HH:mm})" : "");

        gridGridFills.Rows.Clear();
        foreach (var f in r.Fills.TakeLast(5000))
            gridGridFills.Rows.Add(f.Time.ToString("yyyy-MM-dd HH:mm"), f.Side == 1 ? "Al" : "Sat", P(f.Price),
                f.Qty.ToString("0.######", inv), f.Grid < 0 ? (f.Side == 1 ? "başlangıç" : "hepsi") : (f.Grid + 1).ToString(inv),
                f.Side == -1 && f.Grid >= 0 ? f.Profit.ToString("0.00", inv) : "");

        gridGridCompare.Rows.Clear();
        foreach (var (n, per, cr) in compare)
        {
            int i = gridGridCompare.Rows.Add(n, per.ToString("0.00", inv), cr.RoundTrips, cr.GridProfit.ToString("0.00", inv),
                cr.ReturnPct.ToString("0.00", inv), cr.MaxDrawdownPct.ToString("0.0", inv));
            if (n == s.Grids) gridGridCompare.Rows[i].DefaultCellStyle.Font = new Font(gridGridCompare.Font, FontStyle.Bold);
            if (per <= 0) gridGridCompare.Rows[i].Cells[1].Style.ForeColor = Theme.Negative;
        }

        _gridRedraw = () => DrawGridCharts(candles, s, r);
        _gridRedraw();
    }

    private void DrawGridCharts(List<Candle> candles, GridBotSettings s, GridBotResult r)
    {
        var span = BacktestEngine.DetectBarSpan(candles);
        var pp = plotGridPrice.Plot;
        pp.Clear();
        AddPriceSeries(pp, candles, span);
        foreach (var lv in r.Levels)
        {
            var h = pp.Add.HorizontalLine(lv);
            h.Color = ScottPlot.Color.FromHex("#2962FF").WithAlpha(90);
            h.LineWidth = 1;
            h.ExcludeFromLegend = true;
        }
        if (s.StopLoss > 0) { var h = pp.Add.HorizontalLine(s.StopLoss); h.Color = ScottPlot.Colors.Red; h.LinePattern = ScottPlot.LinePattern.Dashed; }
        if (s.TakeProfit > 0) { var h = pp.Add.HorizontalLine(s.TakeProfit); h.Color = ScottPlot.Colors.Green; h.LinePattern = ScottPlot.LinePattern.Dashed; }
        var fills = r.Fills.Count > 4000 ? r.Fills.TakeLast(4000).ToList() : r.Fills;
        AddMarkers(pp, fills.Where(f => f.Side == 1).Select(f => (f.Time, (decimal)f.Price)), ScottPlot.MarkerShape.FilledTriangleUp, ScottPlot.Colors.Green, 7);
        AddMarkers(pp, fills.Where(f => f.Side == -1).Select(f => (f.Time, (decimal)f.Price)), ScottPlot.MarkerShape.FilledTriangleDown, ScottPlot.Colors.Red, 7);
        pp.Axes.DateTimeTicksBottom();
        Theme.StylePlot(pp);
        pp.Title("Izgara seviyeleri (mavi), alışlar ▲, satışlar ▼");
        pp.Axes.AutoScale();
        plotGridPrice.Refresh();

        DrawBotEquity(plotGridEquity, r.Times, r.Equity, candles, s.Investment, "Grid bot");
    }

    private static void AddPriceSeries(ScottPlot.Plot p, List<Candle> candles, TimeSpan span)
    {
        if (candles.Count <= 3000)
        {
            var ohlc = candles.Select(c => new ScottPlot.OHLC((double)c.Open, (double)c.High, (double)c.Low, (double)c.Close, c.OpenTime, span)).ToList();
            p.Add.Candlestick(ohlc);
        }
        else
        {
            var line = p.Add.Scatter(candles.Select(c => c.OpenTime.ToOADate()).ToArray(), candles.Select(c => (double)c.Close).ToArray());
            line.MarkerSize = 0;
            line.Color = ScottPlot.Colors.Gray;
        }
    }

    private static void DrawBotEquity(ScottPlot.WinForms.FormsPlot fp, List<DateTime> times, List<double> equity, List<Candle> candles,
        double capital, string name)
    {
        var p = fp.Plot;
        p.Clear();
        var xs = times.Select(t => t.ToOADate()).ToArray();
        var s1 = p.Add.Scatter(xs, equity.ToArray());
        s1.LegendText = name;
        s1.MarkerSize = 0;
        s1.LineWidth = 2;
        double first = (double)candles[0].Open;
        var s2 = p.Add.Scatter(xs, candles.Select(c => (double)c.Close / first * capital).ToArray());
        s2.LegendText = "Al-Tut";
        s2.MarkerSize = 0;
        s2.Color = ScottPlot.Colors.Gray;
        p.ShowLegend();
        p.Axes.DateTimeTicksBottom();
        p.Title("Sermaye eğrisi (USDT)");
        Theme.StylePlot(p);
        p.Axes.AutoScale();
        fp.Refresh();
    }

    // ================================================================= DCA bot

    private TabPage BuildDcaPage()
    {
        var page = new TabPage("DCA Bot");
        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };
        numDcaBase = BotNum(1, 1_000_000, 100, 0, 80, 10);
        numDcaSo = BotNum(1, 1_000_000, 100, 0, 80, 10);
        numDcaMaxSo = BotNum(0, 50, 5, 0, 50);
        numDcaDev = BotNum(0.1m, 50, 1.5m, 2, 60, 0.1m);
        numDcaStep = BotNum(0.1m, 5, 1.0m, 2, 60, 0.1m);
        numDcaVol = BotNum(0.1m, 5, 1.5m, 2, 60, 0.1m);
        numDcaTp = BotNum(0.1m, 100, 1.5m, 2, 60, 0.1m);
        numDcaSl = BotNum(0, 99, 0, 1, 60, 1);
        numDcaCooldown = BotNum(0, 1000, 0, 0, 60);
        numDcaFee = BotNum(0, 1, 0.1m, 3, 60, 0.01m);
        cmbDcaStart = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
        cmbDcaStart.Items.AddRange(new object[] { "Hemen (işlem kapanınca yeniden)", "Seçili stratejinin long giriş sinyali" });
        cmbDcaStart.SelectedIndex = 0;
        btnDcaRun = new Button { Text = "DCA Botu Test Et", AutoSize = true, Height = 30 };

        top.Controls.Add(BotLabel("İlk alım:")); top.Controls.Add(numDcaBase);
        top.Controls.Add(BotLabel("Güvenlik emri:")); top.Controls.Add(numDcaSo);
        top.Controls.Add(BotLabel("En fazla:")); top.Controls.Add(numDcaMaxSo);
        top.Controls.Add(BotLabel("İlk sapma %:")); top.Controls.Add(numDcaDev);
        top.Controls.Add(BotLabel("Mesafe çarpanı:")); top.Controls.Add(numDcaStep);
        top.Controls.Add(BotLabel("Tutar çarpanı:")); top.Controls.Add(numDcaVol);
        top.Controls.Add(BotLabel("Kâr hedefi %:")); top.Controls.Add(numDcaTp);
        top.Controls.Add(BotLabel("Zarar durdur %:")); top.Controls.Add(numDcaSl);
        top.Controls.Add(BotLabel("Başlatma:")); top.Controls.Add(cmbDcaStart);
        top.Controls.Add(BotLabel("Bekleme (mum):")); top.Controls.Add(numDcaCooldown);
        top.Controls.Add(BotLabel("Komisyon %:")); top.Controls.Add(numDcaFee);
        top.Controls.Add(btnDcaRun);

        lblDcaPlan = new Label { AutoSize = true, Padding = new Padding(6, 0, 6, 4), ForeColor = Theme.Muted };
        lblDcaSummary = new Label { AutoSize = true, Padding = new Padding(6, 4, 6, 4), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold) };

        plotDcaPrice = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        plotDcaEquity = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        gridDcaDeals = BotGrid();
        foreach (var h in new[] { "#", "Başlangıç", "Bitiş", "İlk fiyat", "Güv. emri", "Ort. maliyet", "Yatırılan", "Çıkış fiyatı", "Kâr", "Kâr %", "Sonuç" })
            gridDcaDeals.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, SortMode = DataGridViewColumnSortMode.NotSortable });

        var inner = new TabControl { Dock = DockStyle.Fill };
        var tPrice = new TabPage("Fiyat ve alımlar"); tPrice.Controls.Add(plotDcaPrice);
        var tEq = new TabPage("Sermaye eğrisi"); tEq.Controls.Add(plotDcaEquity);
        var tDeals = new TabPage("İşlemler"); tDeals.Controls.Add(gridDcaDeals);
        inner.TabPages.AddRange(new[] { tPrice, tEq, tDeals });

        page.Controls.Add(BotLayout(top, lblDcaPlan, lblDcaSummary, inner));

        foreach (var n in new[] { numDcaBase, numDcaSo, numDcaMaxSo, numDcaDev, numDcaStep, numDcaVol, numDcaTp, numDcaSl })
            n.ValueChanged += (_, _) => UpdateDcaPlan();
        UpdateDcaPlan();
        btnDcaRun.Click += BtnDcaRun_Click;
        return page;
    }

    private DcaBotSettings ReadDca() => new()
    {
        BaseOrder = (double)numDcaBase.Value,
        SafetyOrder = (double)numDcaSo.Value,
        MaxSafetyOrders = (int)numDcaMaxSo.Value,
        DeviationPct = (double)numDcaDev.Value,
        StepScale = (double)numDcaStep.Value,
        VolumeScale = (double)numDcaVol.Value,
        TakeProfitPct = (double)numDcaTp.Value,
        StopLossPct = (double)numDcaSl.Value,
        Start = cmbDcaStart.SelectedIndex == 1 ? DcaStart.StrategySignal : DcaStart.Immediately,
        CooldownBars = (int)numDcaCooldown.Value,
        FeeRate = (double)numDcaFee.Value / 100
    };

    /// <summary>Güvenlik emirlerinin seviyelerini ve gereken sermayeyi gösterir.</summary>
    private void UpdateDcaPlan()
    {
        var s = ReadDca();
        var inv = CultureInfo.CurrentCulture;
        try
        {
            DcaBot.Validate(s);
            var parts = new List<string>();
            for (int k = 1; k <= s.MaxSafetyOrders; k++)
                parts.Add($"{k}: -%{DcaBot.TotalDeviationPct(s, k).ToString("0.##", inv)} / {DcaBot.SafetyOrderSize(s, k).ToString("0", inv)}");
            string stop = s.StopLossPct > 0 && s.MaxSafetyOrders > 0 && s.StopLossPct <= DcaBot.TotalDeviationPct(s, s.MaxSafetyOrders)
                ? "  ⚠ Zarar durdur son güvenlik emrinden önce geliyor, bazı emirler hiç dolmaz." : "";
            lblDcaPlan.ForeColor = Theme.Muted;
            lblDcaPlan.Text =
                $"Gereken sermaye: {DcaBot.RequiredCapital(s).ToString("0.##", inv)} USDT. Güvenlik emirleri (ilk fiyata göre sapma / tutar): " +
                (parts.Count == 0 ? "yok" : string.Join("   ", parts)) + stop + "\n" +
                "DCA bot: ilk alımdan sonra fiyat düştükçe güvenlik emirleriyle ortalama maliyet düşürülür; fiyat ortalamanın kâr hedefi kadar üstüne çıkınca hepsi satılır. " +
                "Spot, yalnızca long.";
        }
        catch (ArgumentException ex)
        {
            lblDcaPlan.ForeColor = Theme.Negative;
            lblDcaPlan.Text = ex.Message;
        }
    }

    private async void BtnDcaRun_Click(object? sender, EventArgs e)
    {
        btnDcaRun.Enabled = false;
        try
        {
            var s = ReadDca();
            DcaBot.Validate(s);
            StrategyDefinition? def = null;
            if (s.Start == DcaStart.StrategySignal)
            {
                def = cmbStrategy.SelectedItem as StrategyDefinition;
                if (def == null) { MessageBox.Show("Strateji sinyaliyle başlatmak için üstten bir strateji seç."); return; }
            }
            var candles = await LoadBotCandlesAsync();
            if (candles == null) return;
            lblStatus.Text = "DCA bot test ediliyor...";
            var r = await Task.Run(() =>
            {
                int[]? targets = def == null ? null : new RuleBasedStrategy(def).GenerateTargets(candles);
                return DcaBot.Run(candles, s, targets);
            });
            ShowDca(candles, s, r, def?.Name);
            lblStatus.Text = $"DCA bot testi tamamlandı. Veri: {candles[0].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd}";
        }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(ex.Message, "DCA bot"); }
        finally { btnDcaRun.Enabled = true; }
    }

    private void ShowDca(List<Candle> candles, DcaBotSettings s, DcaBotResult r, string? strategy)
    {
        var inv = CultureInfo.CurrentCulture;
        string sym = (string)cmbSymbol.SelectedItem!, interval = (string)cmbInterval.SelectedItem!;
        var open = r.Deals.FirstOrDefault(d => d.End == null);
        lblDcaSummary.Text =
            $"{sym} {interval} | başlatma: {(strategy == null ? "hemen" : "'" + strategy + "' sinyali")} | sermaye {r.RequiredCapital.ToString("0.##", inv)} USDT\n" +
            $"Getiri: %{r.ReturnPct.ToString("0.00", inv)} | Al-Tut: %{r.BuyHoldPct.ToString("0.00", inv)} | MaxDD: %{r.MaxDrawdownPct.ToString("0.0", inv)} | " +
            $"İşlem: {r.Deals.Count} (hedef {r.Completed}, stop {r.Stopped}{(open != null ? ", 1 açık" : "")}) | " +
            $"Ort. süre: {FormatHours(r.AvgDealHours)} | En çok güv. emri: {r.MaxSafetyUsed}/{s.MaxSafetyOrders} | " +
            $"En yüksek yatırılan: {r.MaxInvested.ToString("0", inv)} | Sermaye kullanımı: %{r.CapitalUsePct.ToString("0", inv)} | Komisyon: {r.Fees.ToString("0.00", inv)}";

        gridDcaDeals.Rows.Clear();
        foreach (var d in r.Deals.AsEnumerable().Reverse().Take(5000))
        {
            int i = gridDcaDeals.Rows.Add(d.No, d.Start.ToString("yyyy-MM-dd HH:mm"), d.End?.ToString("yyyy-MM-dd HH:mm") ?? "—",
                P(d.BasePrice), d.SafetyOrders, P(d.AvgPrice), d.Invested.ToString("0.00", inv), P(d.ExitPrice),
                d.Profit.ToString("0.00", inv), d.ProfitPct.ToString("0.00", inv), d.Exit);
            gridDcaDeals.Rows[i].Cells[8].Style.ForeColor = d.Profit >= 0 ? Theme.Positive : Theme.Negative;
        }

        _dcaRedraw = () => DrawDcaCharts(candles, r);
        _dcaRedraw();
    }

    private static string FormatHours(double h) =>
        h >= 48 ? $"{h / 24:0.#} gün" : $"{h:0.#} saat";

    private void DrawDcaCharts(List<Candle> candles, DcaBotResult r)
    {
        var span = BacktestEngine.DetectBarSpan(candles);
        var pp = plotDcaPrice.Plot;
        pp.Clear();
        AddPriceSeries(pp, candles, span);
        var fills = r.Fills.Count > 4000 ? r.Fills.TakeLast(4000).ToList() : r.Fills;
        AddMarkers(pp, fills.Where(f => f.Side == 1 && f.SafetyOrder == 0).Select(f => (f.Time, (decimal)f.Price)), ScottPlot.MarkerShape.FilledTriangleUp, ScottPlot.Colors.Green, 9);
        AddMarkers(pp, fills.Where(f => f.Side == 1 && f.SafetyOrder > 0).Select(f => (f.Time, (decimal)f.Price)), ScottPlot.MarkerShape.FilledCircle, ScottPlot.Colors.Orange, 6);
        AddMarkers(pp, fills.Where(f => f.Side == -1).Select(f => (f.Time, (decimal)f.Price)), ScottPlot.MarkerShape.FilledTriangleDown, ScottPlot.Colors.Red, 9);
        pp.Axes.DateTimeTicksBottom();
        Theme.StylePlot(pp);
        pp.Title("İlk alım ▲, güvenlik emri ●, satış ▼");
        pp.Axes.AutoScale();
        plotDcaPrice.Refresh();

        DrawBotEquity(plotDcaEquity, r.Times, r.Equity, candles, r.RequiredCapital, "DCA bot");
    }
}
