using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Walk-forward analizi sekmesi. Taranacak parametreler ve aralıkları "Parametre Taraması" sekmesinden alınır.
/// </summary>
public partial class Form1
{
    private NumericUpDown numWfWindows = null!, numWfIs = null!, numWfMinTrades = null!;
    private CheckBox chkWfAnchored = null!;
    private ComboBox cmbWfMetric = null!;
    private Button btnWf = null!, btnWfCancel = null!;
    private Label lblWfInfo = null!, lblWfSummary = null!;
    private DataGridView gridWf = null!, gridWfStab = null!;
    private ScottPlot.WinForms.FormsPlot plotWf = null!;
    private CancellationTokenSource? _wfCts;
    private WalkForwardResult? _wfLast;
    private List<Candle>? _wfCandles;
    private StrategyDefinition? _wfDef;
    private List<SweepRange> _wfRanges = new();

    private static readonly (string Name, WalkForwardMetric Metric)[] WfMetrics =
    {
        ("Sharpe", WalkForwardMetric.Sharpe),
        ("Getiri", WalkForwardMetric.Return),
        ("Getiri / Maks. düşüş", WalkForwardMetric.ReturnOverDrawdown),
        ("Profit Factor", WalkForwardMetric.ProfitFactor),
    };

    private TabPage BuildWalkForwardTab()
    {
        var page = new TabPage("Walk-Forward");

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };
        numWfWindows = new NumericUpDown { Minimum = 2, Maximum = 30, Value = 6, Width = 55 };
        numWfIs = new NumericUpDown { Minimum = 50, Maximum = 90, Value = 75, Width = 55 };
        chkWfAnchored = new CheckBox { Text = "Sabit başlangıç (genişleyen eğitim)", AutoSize = true, Margin = new Padding(10, 7, 3, 0) };
        cmbWfMetric = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        cmbWfMetric.Items.AddRange(WfMetrics.Select(m => (object)m.Name).ToArray());
        cmbWfMetric.SelectedIndex = 0;
        numWfMinTrades = new NumericUpDown { Minimum = 0, Maximum = 500, Value = 5, Width = 55 };
        btnWf = new Button { Text = "Walk-Forward Başlat", AutoSize = true, Height = 30 };
        btnWfCancel = new Button { Text = "İptal", AutoSize = true, Height = 30, Enabled = false };

        Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(8, 8, 3, 0) };
        top.Controls.Add(L("Test pencere sayısı:"));
        top.Controls.Add(numWfWindows);
        top.Controls.Add(L("Eğitim payı (%):"));
        top.Controls.Add(numWfIs);
        top.Controls.Add(chkWfAnchored);
        top.Controls.Add(L("Seçim ölçütü:"));
        top.Controls.Add(cmbWfMetric);
        top.Controls.Add(L("Eğitimde en az işlem:"));
        top.Controls.Add(numWfMinTrades);
        top.Controls.Add(btnWf);
        top.Controls.Add(btnWfCancel);

        lblWfInfo = new Label
        {
            AutoSize = true, Padding = new Padding(6, 2, 6, 4),
            Text = "Taranacak parametreler ve aralıkları 'Parametre Taraması' sekmesinden alınır (orada 'Tara' kutusunu işaretle).\n" +
                   "Veri ardışık pencerelere bölünür: her eğitim penceresinde en iyi parametre seçilir ve hemen ardından gelen, " +
                   "hiç görmediği test penceresinde denenir. Test sonuçları birleştirilerek gerçeğe yakın, ileriye dönük performans ölçülür."
        };
        lblWfSummary = new Label { AutoSize = true, Padding = new Padding(6, 4, 6, 4), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold) };

        gridWf = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false
        };
        foreach (var (h, w) in new[] { ("#", 4f), ("Eğitim", 17f), ("Test", 17f), ("Seçilen parametreler", 30f),
                     ("Eğ. İşlem", 6f), ("Eğ. Getiri %", 7f), ("Test İşlem", 6f), ("Test Getiri %", 7f),
                     ("Test MaxDD %", 7f), ("Test PF", 5f), ("Verimlilik %", 7f) })
            gridWf.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });
        for (int i = 6; i <= 10; i++) gridWf.Columns[i].DefaultCellStyle.BackColor = Theme.ColumnHighlight;
        gridWf.CellDoubleClick += GridWf_CellDoubleClick;

        gridWfStab = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        foreach (var (h, w) in new[] { ("Parametre", 40f), ("En az", 12f), ("En çok", 12f), ("Ortalama", 12f), ("Değişkenlik %", 12f), ("Aralık kullanımı %", 12f) })
            gridWfStab.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });

        plotWf = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };

        var bottom = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        bottom.Panel1.Controls.Add(plotWf);
        bottom.Panel2.Controls.Add(gridWfStab);
        var stabTitle = new Label { Dock = DockStyle.Top, Height = 22, Text = "Parametre kararlılığı", Padding = new Padding(4, 4, 0, 0) };
        bottom.Panel2.Controls.Add(stabTitle);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(lblWfInfo, 0, 1);
        layout.Controls.Add(lblWfSummary, 0, 2);
        layout.Controls.Add(gridWf, 0, 3);
        layout.Controls.Add(bottom, 0, 4);
        page.Controls.Add(layout);

        page.HandleCreated += (_, _) => { try { bottom.SplitterDistance = (int)(bottom.Width * 0.62); } catch { } };
        btnWf.Click += BtnWf_Click;
        btnWfCancel.Click += (_, _) => _wfCts?.Cancel();
        Action redraw = () => { if (_wfLast != null && _wfCandles != null) DrawWfChart(); };
        Theme.Changed += redraw;
        FormClosed += (_, _) => { _wfCts?.Cancel(); Theme.Changed -= redraw; };
        return page;
    }

    private async void BtnWf_Click(object? sender, EventArgs e)
    {
        if (cmbStrategy.SelectedItem is not StrategyDefinition def) { MessageBox.Show("Önce bir strateji seç."); return; }
        gridParams.EndEdit();
        var ranges = ReadRanges(out string? error);
        if (ranges == null) { MessageBox.Show(error); return; }
        if (ranges.Count == 0)
        {
            MessageBox.Show("'Parametre Taraması' sekmesinde en az bir parametrenin 'Tara' kutusunu işaretle ve aralığını ayarla.");
            return;
        }
        long combos = ParameterSweep.CountCombinations(ranges);
        if (combos > ParameterSweep.MaxCombinations)
        {
            MessageBox.Show($"{combos:N0} kombinasyon çok fazla (en fazla {ParameterSweep.MaxCombinations:N0}).");
            return;
        }

        var opt = new WalkForwardOptions
        {
            Windows = (int)numWfWindows.Value,
            InSampleRatio = (double)numWfIs.Value / 100.0,
            Anchored = chkWfAnchored.Checked,
            Metric = WfMetrics[Math.Max(0, cmbWfMetric.SelectedIndex)].Metric,
            MinTrades = (int)numWfMinTrades.Value
        };

        btnWf.Enabled = false;
        btnWfCancel.Enabled = true;
        _wfCts = new CancellationTokenSource();
        var ct = _wfCts.Token;
        try
        {
            string symbol = CurrentSymbol;
            string interval = (string)cmbInterval.SelectedItem!;
            var (_, perYear) = Intervals[interval];
            var candles = await LoadTestCandlesAsync(symbol, interval, (int)numDays.Value,
                new Progress<string>(m => lblStatus.Text = m), ct);
            if (candles.Count < 500) { MessageBox.Show("Walk-forward için en az 500 mum gerekir. Gün sayısını artır."); return; }

            var segs = WalkForward.Segments(candles.Count, opt);   // pencere hatası varsa hemen söylensin
            var settings = AdjustForAsset(ReadSettings(perYear), symbol, candles);
            _op.Begin(combos);
            var progress = new Progress<int>(n => lblStatus.Text = $"Walk-forward: {n:N0} / {combos:N0} kombinasyon ({segs.Count} pencere)" + _op.Report(n));
            var result = await Task.Run(() => WalkForward.Run(def, candles, ranges, settings, opt, progress, ct), ct);

            _wfLast = result; _wfCandles = candles; _wfDef = def; _wfRanges = ranges;
            ShowWf(result, symbol, interval, opt, segs, candles);
            lblStatus.Text = "Walk-forward tamamlandı.";
        }
        catch (OperationCanceledException) { lblStatus.Text = "Walk-forward iptal edildi."; }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(ex.Message); }
        finally
        {
            _op.End();
            btnWf.Enabled = true;
            btnWfCancel.Enabled = false;
            _wfCts?.Dispose();
            _wfCts = null;
        }
    }

    private static string Pct(double v) => double.IsFinite(v) ? v.ToString("0.0", CultureInfo.CurrentCulture) : "—";

    private void ShowWf(WalkForwardResult r, string symbol, string interval, WalkForwardOptions opt,
        List<WalkForwardSegment> segs, List<Candle> candles)
    {
        gridWf.Rows.Clear();
        foreach (var w in r.Windows)
        {
            int i = gridWf.Rows.Add(w.No, $"{w.IsFrom:yyyy-MM-dd} → {w.IsTo:yyyy-MM-dd}", $"{w.OosFrom:yyyy-MM-dd} → {w.OosTo:yyyy-MM-dd}",
                w.ParamsText + (w.LowTrades ? "  (az işlem)" : ""), w.IsTrades, w.IsReturn.ToString("F2"), w.OosTrades,
                w.OosReturn.ToString("F2"), w.OosDD.ToString("F2"), FormatPf((decimal)w.OosPF), Pct(w.Efficiency));
            var row = gridWf.Rows[i];
            row.Cells[7].Style.ForeColor = w.OosReturn >= 0 ? Theme.Positive : Theme.Negative;
            row.Cells[5].Style.ForeColor = w.IsReturn >= 0 ? Theme.Positive : Theme.Negative;
        }

        gridWfStab.Rows.Clear();
        foreach (var s in r.Stability)
            gridWfStab.Rows.Add(s.Name, Fmt(s.Min), Fmt(s.Max), Fmt(s.Mean), Pct(s.CvPct), Pct(s.RangeUsePct));

        string verdict = !double.IsFinite(r.Efficiency) ? "Eğitim pencereleri kârlı olmadığı için verimlilik hesaplanamadı."
            : r.Efficiency >= 60 && r.ProfitableWindowsPct >= 60 ? "Sağlam görünüyor: test performansı eğitimin büyük kısmını koruyor."
            : r.Efficiency >= 30 ? "Orta: test performansı eğitimden belirgin şekilde düşük, dikkatli ol."
            : "Zayıf: eğitimdeki başarı teste taşınmıyor, büyük olasılıkla aşırı uyum (overfit).";

        lblWfSummary.Text =
            $"Birleşik test getirisi %{r.OosReturn:F2}  (aynı dönemde al-tut %{r.BuyHoldReturn:F2})   |   Maks. düşüş %{r.OosMaxDD:F2}   |   " +
            $"Test işlem sayısı {r.OosTrades}   |   Kârlı pencere %{r.ProfitableWindowsPct:F0}   |   Walk-forward verimliliği %{Pct(r.Efficiency)}\n" +
            verdict;
        lblWfSummary.ForeColor = r.OosReturn >= 0 ? Theme.Positive : Theme.Negative;

        lblWfInfo.Text =
            $"{_wfDef?.Name} | {symbol} {interval} | {r.Combinations:N0} kombinasyon × {segs.Count} pencere | " +
            $"{(opt.Anchored ? "sabit başlangıçlı" : "kayan")} eğitim, ölçüt: {WfMetrics.First(m => m.Metric == opt.Metric).Name}\n" +
            "Verimlilik: test penceresindeki kazanç hızının eğitimdekine oranı (%50-60 üstü iyi). " +
            "Değişkenlik: seçilen değerin pencereden pencereye ne kadar oynadığı (düşük = kararlı).\n" +
            "Bir satıra çift tıkla: o pencerede seçilen parametrelerle yeni strateji kaydet.";
        DrawWfChart();
    }

    private void DrawWfChart()
    {
        if (_wfLast == null || _wfCandles == null) return;
        var r = _wfLast;
        var p = plotWf.Plot;
        p.Clear();
        var xs = r.EquityTimes.Select(t => t.ToOADate()).ToArray();
        var eq = p.Add.Scatter(xs, r.Equity.Select(v => (double)v).ToArray());
        eq.MarkerSize = 0;
        eq.LineWidth = 2;
        eq.LegendText = "Walk-forward (birleşik test)";

        // al-tut: aynı başlangıç sermayesiyle
        var byTime = _wfCandles.ToDictionary(c => c.OpenTime, c => c.Close);
        decimal first = _wfCandles.First(c => c.OpenTime == r.EquityTimes[0]).Open;
        decimal cap = r.Equity[0];
        var hold = r.EquityTimes.Select(t => byTime.TryGetValue(t, out var cl) ? (double)(cap * cl / first) : double.NaN).ToArray();
        var hs = p.Add.Scatter(xs, hold);
        hs.MarkerSize = 0;
        hs.LineWidth = 1.2f;
        hs.LinePattern = ScottPlot.LinePattern.Dashed;
        hs.Color = ScottPlot.Colors.Gray;
        hs.LegendText = "Al-tut";

        foreach (var w in r.Windows.Skip(1))
        {
            var v = p.Add.VerticalLine(w.OosFrom.ToOADate());
            v.Color = ScottPlot.Colors.Gray.WithAlpha(90);
            v.LineWidth = 1;
            v.LinePattern = ScottPlot.LinePattern.Dotted;
        }
        p.Axes.DateTimeTicksBottom();
        p.YLabel("Sermaye");
        p.ShowLegend(ScottPlot.Alignment.UpperLeft);
        Theme.StylePlot(p);
        p.Axes.AutoScale();
        plotWf.Refresh();
    }

    private void GridWf_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _wfLast == null || _wfDef == null || e.RowIndex >= _wfLast.Windows.Count) return;
        var w = _wfLast.Windows[e.RowIndex];
        var def = ParameterSweep.BuildStrategy(_wfDef, _wfRanges, w.Values, out double? stopPct);
        string baseName = _wfDef.Name.Split(" - wf")[0];
        def.Name = $"{baseName} - wf pencere {w.No} ({DateTime.Now:ddMM HHmm})";
        StrategyStore.Save(def);
        if (stopPct != null)
            numSl.Value = Math.Clamp((decimal)Math.Round(stopPct.Value, 1), numSl.Minimum, numSl.Maximum);
        LoadStrategies(def.Name);
        MessageBox.Show($"'{def.Name}' kaydedildi ve seçildi.\n\n{w.ParamsText}");
    }
}
