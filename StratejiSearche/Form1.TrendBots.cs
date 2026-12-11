using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>Botlar sekmesi: kırılım botu (Donchian + ATR iz süren stop) ve rejime göre bot (ADX: grid ↔ kırılım).</summary>
public partial class Form1
{
    // ---- kırılım
    private NumericUpDown numBrEntry = null!, numBrExit = null!, numBrAtr = null!, numBrMult = null!, numBrCapital = null!, numBrFee = null!;
    private CheckBox chkBrLong = null!, chkBrShort = null!;
    private Label lblBrSummary = null!;
    private DataGridView gridBrTrades = null!;
    private ScottPlot.WinForms.FormsPlot plotBrPrice = null!, plotBrEquity = null!;
    private Button btnBrRun = null!;
    private Action? _brRedraw;

    // ---- rejim
    private NumericUpDown numRgAdx = null!, numRgOn = null!, numRgOff = null!, numRgLookback = null!, numRgGrids = null!, numRgExit = null!;
    private Label lblRgSummary = null!;
    private DataGridView gridRgEvents = null!;
    private ScottPlot.WinForms.FormsPlot plotRgPrice = null!, plotRgEquity = null!;
    private Button btnRgRun = null!;
    private Action? _rgRedraw;

    private void AddTrendBotPages(TabControl tabs)
    {
        tabs.TabPages.Add(BuildBreakoutPage());
        tabs.TabPages.Add(BuildRegimePage());
    }

    private void RedrawTrendBots() { _brRedraw?.Invoke(); _rgRedraw?.Invoke(); }

    // ================================================================= kırılım botu

    private TabPage BuildBreakoutPage()
    {
        var page = new TabPage("Kırılım Botu");
        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };
        numBrEntry = BotNum(2, 1000, 20, 0, 60);
        numBrExit = BotNum(0, 1000, 10, 0, 60);
        numBrAtr = BotNum(1, 500, 14, 0, 60);
        numBrMult = BotNum(0.5m, 20, 3, 1, 60, 0.5m);
        numBrCapital = BotNum(10, 10_000_000, 1000, 0, 90, 100);
        numBrFee = BotNum(0, 1, 0.1m, 3, 60, 0.01m);
        chkBrLong = new CheckBox { Text = "Long", Checked = true, AutoSize = true, Margin = new Padding(8, 7, 3, 0) };
        chkBrShort = new CheckBox { Text = "Short", AutoSize = true, Margin = new Padding(3, 7, 3, 0) };
        btnBrRun = new Button { Text = "Kırılım Botunu Test Et", AutoSize = true, Height = 30 };

        top.Controls.Add(BotLabel("Giriş kanalı (mum):")); top.Controls.Add(numBrEntry);
        top.Controls.Add(BotLabel("Çıkış kanalı (0 = yok):")); top.Controls.Add(numBrExit);
        top.Controls.Add(BotLabel("ATR periyodu:")); top.Controls.Add(numBrAtr);
        top.Controls.Add(BotLabel("Stop = ATR ×")); top.Controls.Add(numBrMult);
        top.Controls.Add(chkBrLong); top.Controls.Add(chkBrShort);
        top.Controls.Add(BotLabel("Sermaye:")); top.Controls.Add(numBrCapital);
        top.Controls.Add(BotLabel("Komisyon %:")); top.Controls.Add(numBrFee);
        top.Controls.Add(btnBrRun);

        var hint = new Label
        {
            AutoSize = true, Padding = new Padding(6, 0, 6, 4), ForeColor = Theme.Muted,
            Text = "Kapanış önceki N mumun en yükseğini geçerse sonraki açılışta long girilir (short açıksa en düşüğün altı short). " +
                   "Stop, ATR × çarpan kadar geride başlar ve yalnızca kâr yönünde ilerler (iz süren stop). İsteğe bağlı çıkış kanalı: " +
                   "long'da kapanış önceki M mumun en düşüğünün altına inerse çıkılır. Trend piyasada güçlü, yatay piyasada çok sayıda küçük zarar verir."
        };
        lblBrSummary = new Label { AutoSize = true, Padding = new Padding(6, 4, 6, 4), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold) };

        plotBrPrice = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        plotBrEquity = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        gridBrTrades = BotGrid();
        foreach (var h in new[] { "Giriş", "Çıkış", "Yön", "Giriş fiyatı", "Çıkış fiyatı", "Kâr", "Kâr %", "Sebep" })
            gridBrTrades.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, SortMode = DataGridViewColumnSortMode.NotSortable });

        var inner = new TabControl { Dock = DockStyle.Fill };
        var a = new TabPage("Fiyat, kanal ve stop"); a.Controls.Add(plotBrPrice);
        var b = new TabPage("Sermaye eğrisi"); b.Controls.Add(plotBrEquity);
        var t = new TabPage("İşlemler"); t.Controls.Add(gridBrTrades);
        inner.TabPages.AddRange(new[] { a, b, t });
        page.Controls.Add(BotLayout(top, hint, lblBrSummary, inner));
        btnBrRun.Click += BtnBrRun_Click;
        return page;
    }

    private BreakoutSettings ReadBreakout() => new()
    {
        EntryPeriod = (int)numBrEntry.Value,
        ExitPeriod = (int)numBrExit.Value,
        AtrPeriod = (int)numBrAtr.Value,
        AtrMultiplier = (double)numBrMult.Value,
        AllowLong = chkBrLong.Checked,
        AllowShort = chkBrShort.Checked,
        Capital = (double)numBrCapital.Value,
        FeeRate = (double)numBrFee.Value / 100
    };

    private async void BtnBrRun_Click(object? sender, EventArgs e)
    {
        btnBrRun.Enabled = false;
        try
        {
            var s = ReadBreakout();
            s.Validate();
            var candles = await LoadBotCandlesAsync();
            if (candles == null) return;
            lblStatus.Text = "Kırılım botu test ediliyor...";
            var r = await Task.Run(() => BreakoutBot.Run(candles, s));
            ShowBreakout(candles, s, r);
            lblStatus.Text = $"Kırılım botu testi tamamlandı. Veri: {candles[0].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd}";
        }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(ex.Message, "Kırılım botu"); }
        finally { btnBrRun.Enabled = true; }
    }

    private string TradeSummary(BreakoutResult r)
    {
        var inv = CultureInfo.CurrentCulture;
        return $"Getiri: %{r.ReturnPct.ToString("0.00", inv)} | Al-Tut: %{r.BuyHoldPct.ToString("0.00", inv)} | MaxDD: %{r.MaxDrawdownPct.ToString("0.0", inv)} | " +
               $"İşlem: {r.Trades.Count} | Kazanma: %{r.WinRatePct.ToString("0", inv)} | PF: {FormatPf((decimal)r.ProfitFactor)} | " +
               $"Ort. kazanç: %{r.AvgWinPct.ToString("0.0", inv)} | Ort. kayıp: %{r.AvgLossPct.ToString("0.0", inv)} | " +
               $"Pozisyonda: %{r.ExposurePct.ToString("0", inv)} | Komisyon: {r.Fees.ToString("0.00", inv)}";
    }

    private static void FillTradeGrid(DataGridView grid, IEnumerable<Trade> trades)
    {
        var inv = CultureInfo.CurrentCulture;
        grid.Rows.Clear();
        foreach (var t in trades.Reverse().Take(5000))
        {
            double pct = t.EntryPrice == 0 ? 0 : (double)((t.ExitPrice / t.EntryPrice - 1) * t.Direction) * 100;
            int i = grid.Rows.Add(t.EntryTime.ToString("yyyy-MM-dd HH:mm"), t.ExitTime.ToString("yyyy-MM-dd HH:mm"),
                t.Direction == 1 ? "Long" : "Short", P((double)t.EntryPrice), P((double)t.ExitPrice),
                ((double)t.Pnl).ToString("0.00", inv), pct.ToString("0.00", inv), t.ExitReason);
            grid.Rows[i].Cells[5].Style.ForeColor = t.Pnl >= 0 ? Theme.Positive : Theme.Negative;
        }
    }

    private void ShowBreakout(List<Candle> candles, BreakoutSettings s, BreakoutResult r)
    {
        string sym = (string)cmbSymbol.SelectedItem!, interval = (string)cmbInterval.SelectedItem!;
        lblBrSummary.Text = $"{sym} {interval} | giriş {s.EntryPeriod} mum, çıkış {(s.ExitPeriod > 0 ? s.ExitPeriod + " mum" : "yok")}, " +
                            $"stop ATR({s.AtrPeriod}) × {s.AtrMultiplier.ToString("0.#", CultureInfo.CurrentCulture)}\n" + TradeSummary(r);
        FillTradeGrid(gridBrTrades, r.Trades);
        _brRedraw = () =>
        {
            DrawTradesChart(plotBrPrice, candles, r, null, null, "Donchian kanalı (mavi), iz süren stop (turuncu), long ▲ short ▼ çıkış ◆");
            DrawBotEquity(plotBrEquity, r.Times, r.Equity, candles, s.Capital, "Kırılım botu");
        };
        _brRedraw();
    }

    /// <summary>Fiyat, Donchian kanalı, iz süren stop ve işlemler; rejim botunda rejim bantları ve grid aralıkları da çizilir.</summary>
    private static void DrawTradesChart(ScottPlot.WinForms.FormsPlot fp, List<Candle> candles, BreakoutResult r,
        MarketRegime[]? regimes, List<(DateTime From, DateTime To, double Lower, double Upper)>? gridSessions, string title)
    {
        var span = BacktestEngine.DetectBarSpan(candles);
        var p = fp.Plot;
        p.Clear();
        double barDays = span.TotalDays;

        if (regimes != null)
        {
            double lo = (double)candles.Min(c => c.Low), hi = (double)candles.Max(c => c.High);
            int start = 0;
            for (int i = 1; i <= regimes.Length; i++)
            {
                if (i < regimes.Length && regimes[i] == regimes[start]) continue;
                if (regimes[start] == MarketRegime.Trend)
                {
                    var rect = p.Add.Rectangle(candles[start].OpenTime.ToOADate(), candles[i - 1].OpenTime.ToOADate() + barDays, lo, hi);
                    rect.FillColor = ScottPlot.Color.FromHex("#FF9800").WithAlpha(28);
                    rect.LineWidth = 0;
                }
                start = i;
            }
        }
        if (gridSessions != null)
            foreach (var g in gridSessions)
            {
                var rect = p.Add.Rectangle(g.From.ToOADate(), g.To.ToOADate(), g.Lower, g.Upper);
                rect.FillColor = ScottPlot.Color.FromHex("#2962FF").WithAlpha(22);
                rect.LineColor = ScottPlot.Color.FromHex("#2962FF").WithAlpha(120);
                rect.LineWidth = 1;
            }

        AddPriceSeries(p, candles, span);
        var xs = candles.Select(c => c.OpenTime.ToOADate()).ToArray();
        if (regimes == null)
        {
            foreach (var band in new[] { r.Upper, r.Lower })
            {
                var idx = Enumerable.Range(0, Math.Min(xs.Length, band.Length)).Where(i => double.IsFinite(band[i])).ToArray();
                if (idx.Length < 2) continue;
                var sc = p.Add.Scatter(idx.Select(i => xs[i]).ToArray(), idx.Select(i => band[i]).ToArray());
                sc.MarkerSize = 0;
                sc.LineWidth = 1;
                sc.Color = ScottPlot.Color.FromHex("#2962FF").WithAlpha(160);
            }
        }
        // iz süren stop: her işlem için ayrı çizgi
        var trail = r.StopTrail.OrderBy(x => x.Time).ToList();
        foreach (var t in r.Trades)
        {
            var seg = trail.Where(x => x.Time >= t.EntryTime && x.Time <= t.ExitTime).ToList();
            if (seg.Count < 2) continue;
            var sc = p.Add.Scatter(seg.Select(x => x.Time.ToOADate()).ToArray(), seg.Select(x => x.Stop).ToArray());
            sc.MarkerSize = 0;
            sc.LineWidth = 1.5f;
            sc.Color = ScottPlot.Colors.Orange;
            sc.ConnectStyle = ScottPlot.ConnectStyle.StepHorizontal;
        }
        AddMarkers(p, r.Trades.Where(t => t.Direction == 1).Select(t => (t.EntryTime, t.EntryPrice)), ScottPlot.MarkerShape.FilledTriangleUp, ScottPlot.Colors.Green, 10);
        AddMarkers(p, r.Trades.Where(t => t.Direction == -1).Select(t => (t.EntryTime, t.EntryPrice)), ScottPlot.MarkerShape.FilledTriangleDown, ScottPlot.Colors.Red, 10);
        AddMarkers(p, r.Trades.Select(t => (t.ExitTime, t.ExitPrice)), ScottPlot.MarkerShape.FilledDiamond, ScottPlot.Colors.Orange, 7);
        p.Axes.DateTimeTicksBottom();
        Theme.StylePlot(p);
        p.Title(title);
        p.Axes.AutoScale();
        fp.Refresh();
    }

    // ================================================================= rejim botu

    private TabPage BuildRegimePage()
    {
        var page = new TabPage("Rejim Botu");
        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };
        numRgAdx = BotNum(2, 200, 14, 0, 55);
        numRgOn = BotNum(5, 80, 25, 0, 55);
        numRgOff = BotNum(1, 79, 20, 0, 55);
        numRgLookback = BotNum(10, 2000, 100, 0, 65, 10);
        numRgGrids = BotNum(2, 500, 20, 0, 55);
        numRgExit = BotNum(0, 50, 3, 1, 55, 0.5m);
        btnRgRun = new Button { Text = "Rejim Botunu Test Et", AutoSize = true, Height = 30 };

        top.Controls.Add(BotLabel("ADX periyodu:")); top.Controls.Add(numRgAdx);
        top.Controls.Add(BotLabel("Trend eşiği (ADX ≥):")); top.Controls.Add(numRgOn);
        top.Controls.Add(BotLabel("Yatay eşiği (ADX <):")); top.Controls.Add(numRgOff);
        top.Controls.Add(BotLabel("Grid aralığı (son mum):")); top.Controls.Add(numRgLookback);
        top.Controls.Add(BotLabel("Izgara:")); top.Controls.Add(numRgGrids);
        top.Controls.Add(BotLabel("Aralık dışı kapat %:")); top.Controls.Add(numRgExit);
        top.Controls.Add(btnRgRun);

        var hint = new Label
        {
            AutoSize = true, Padding = new Padding(6, 0, 6, 4), ForeColor = Theme.Muted,
            Text = "ADX yatay eşiğin altındayken son mumların en düşük–en yüksek aralığında grid bot çalışır. ADX trend eşiğini geçince grid kapatılır " +
                   "(coinler satılır) ve Kırılım Botu sekmesindeki ayarlarla kırılım botuna geçilir. ADX tekrar düşünce pozisyon kapatılır ve yeni aralıkta grid kurulur. " +
                   "Fiyat grid aralığının belirtilen % kadar dışına çıkarsa grid erken kapatılır. Turuncu bant = trend, mavi kutu = grid aralığı."
        };
        lblRgSummary = new Label { AutoSize = true, Padding = new Padding(6, 4, 6, 4), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold) };

        plotRgPrice = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        plotRgEquity = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };
        gridRgEvents = BotGrid();
        foreach (var h in new[] { "Zaman", "Olay", "ADX", "Fiyat", "Ayrıntı" })
            gridRgEvents.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, SortMode = DataGridViewColumnSortMode.NotSortable });

        var inner = new TabControl { Dock = DockStyle.Fill };
        var a = new TabPage("Fiyat ve rejimler"); a.Controls.Add(plotRgPrice);
        var b = new TabPage("Sermaye eğrisi"); b.Controls.Add(plotRgEquity);
        var t = new TabPage("Olaylar ve işlemler"); t.Controls.Add(gridRgEvents);
        inner.TabPages.AddRange(new[] { a, b, t });
        page.Controls.Add(BotLayout(top, hint, lblRgSummary, inner));
        btnRgRun.Click += BtnRgRun_Click;
        return page;
    }

    private RegimeSettings ReadRegime() => new()
    {
        AdxPeriod = (int)numRgAdx.Value,
        TrendOn = (double)numRgOn.Value,
        TrendOff = (double)numRgOff.Value,
        GridLookback = (int)numRgLookback.Value,
        Grids = (int)numRgGrids.Value,
        GridExitPct = (double)numRgExit.Value,
        Breakout = ReadBreakout()
    };

    private async void BtnRgRun_Click(object? sender, EventArgs e)
    {
        btnRgRun.Enabled = false;
        try
        {
            var s = ReadRegime();
            s.Validate();
            var candles = await LoadBotCandlesAsync();
            if (candles == null) return;
            lblStatus.Text = "Rejim botu test ediliyor...";
            var r = await Task.Run(() => RegimeBot.Run(candles, s));
            ShowRegime(candles, s, r);
            lblStatus.Text = $"Rejim botu testi tamamlandı. Veri: {candles[0].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd}";
        }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(ex.Message, "Rejim botu"); }
        finally { btnRgRun.Enabled = true; }
    }

    private void ShowRegime(List<Candle> candles, RegimeSettings s, RegimeResult r)
    {
        var inv = CultureInfo.CurrentCulture;
        string sym = (string)cmbSymbol.SelectedItem!, interval = (string)cmbInterval.SelectedItem!;
        lblRgSummary.Text =
            $"{sym} {interval} | ADX({s.AdxPeriod}) trend ≥ {s.TrendOn:0}, yatay < {s.TrendOff:0} | zamanın %{r.TrendTimePct:0}'i trend, %{r.RangeTimePct:0}'i yatay | " +
            $"{r.Switches.Count} rejim değişimi, {r.GridSessions.Count} grid oturumu\n" +
            $"Grid sonucu: {r.GridPnl.ToString("0.00", inv)} (döngü kârı {r.GridProfit.ToString("0.00", inv)}, {r.GridRoundTrips} döngü) | " +
            $"Kırılım sonucu: {r.BreakoutPnl.ToString("0.00", inv)} | " + TradeSummary(r);

        // olaylar: rejim değişimleri, grid oturumları ve kırılım işlemleri zamana göre
        var rows = new List<(DateTime T, string Kind, string Adx, string Price, string Detail)>();
        foreach (var sw in r.Switches)
            rows.Add((sw.Time, sw.To == MarketRegime.Trend ? "→ Trend" : "→ Yatay", sw.Adx.ToString("0.0", inv), P(sw.Price),
                sw.To == MarketRegime.Trend ? "grid kapatıldı, kırılım botu" : "kırılım kapatıldı, grid kurulacak"));
        foreach (var g in r.GridSessions)
            rows.Add((g.From, "Grid", "", "", $"{P(g.Lower)} – {P(g.Upper)}, {g.From:yyyy-MM-dd HH:mm} → {g.To:yyyy-MM-dd HH:mm}"));
        foreach (var t in r.Trades)
            rows.Add((t.EntryTime, t.Direction == 1 ? "Long" : "Short", "", P((double)t.EntryPrice),
                $"çıkış {P((double)t.ExitPrice)} ({t.ExitReason}), kâr {((double)t.Pnl).ToString("0.00", inv)}"));
        gridRgEvents.Rows.Clear();
        foreach (var x in rows.OrderByDescending(x => x.T).Take(5000))
            gridRgEvents.Rows.Add(x.T.ToString("yyyy-MM-dd HH:mm"), x.Kind, x.Adx, x.Price, x.Detail);

        _rgRedraw = () =>
        {
            DrawTradesChart(plotRgPrice, candles, r, r.Regimes, r.GridSessions, "Turuncu bant = trend (kırılım), mavi kutu = grid aralığı");
            DrawBotEquity(plotRgEquity, r.Times, r.Equity, candles, s.Breakout.Capital, "Rejim botu");
        };
        _rgRedraw();
    }
}
