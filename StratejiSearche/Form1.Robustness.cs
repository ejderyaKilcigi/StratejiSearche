using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// "Aşırı Uyum Denetimi" sekmesi: kısa vadeli hazır stratejileri tarar ya da seçili stratejiyi denetler.
/// Gün sayısı, kaldıraç, stop, komisyon, kayma, funding ve yönler üst çubuktan alınır.
/// </summary>
public partial class Form1
{
    private ComboBox cmbRlMode = null!;
    private readonly List<CheckBox> _rlIntervals = new();
    private TextBox txtRlSelect = null!, txtRlUnseen = null!;
    private NumericUpDown numRlHoldout = null!, numRlTrials = null!;
    private Button btnRl = null!, btnRlCancel = null!, btnRlSave = null!;
    private Label lblRlInfo = null!;
    private DataGridView gridRl = null!, gridRlChecks = null!;
    private ScottPlot.WinForms.FormsPlot plotRl = null!;
    private CancellationTokenSource? _rlCts;

    private TabPage BuildRobustnessTab()
    {
        var page = new TabPage("Aşırı Uyum Denetimi");
        var tips = new ToolTip();
        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };

        cmbRlMode = Combo(new[] { "Hazır stratejileri tara", "Seçili stratejimi denetle" }, 190);
        var intervals = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        foreach (var (name, on) in new[] { ("5m", false), ("15m", true), ("30m", true), ("1h", false) })
        {
            var c = new CheckBox { Text = name, Checked = on, AutoSize = true };
            _rlIntervals.Add(c);
            intervals.Controls.Add(c);
        }
        txtRlSelect = new TextBox { Width = 130, Text = "BTC ETH" };
        txtRlUnseen = new TextBox { Width = 130, Text = "SOL" };
        numRlHoldout = Num(5, 50, 20, 0, 55);
        numRlTrials = Num(0, 1_000_000, 0, 0, 80);
        btnRl = MarketWatchForm.AutoButton("Denetimi Başlat");
        btnRlCancel = MarketWatchForm.AutoButton("İptal");
        btnRlCancel.Enabled = false;
        btnRlSave = MarketWatchForm.AutoButton("Stratejiyi kaydet ve seç");
        btnRlSave.Enabled = false;

        tips.SetToolTip(txtRlSelect, "En iyi ayar bu coinlerin ortalama sonucuna göre seçilir.");
        tips.SetToolTip(txtRlUnseen, "Seçimde kullanılmaz; seçilen ayar en son burada denenir. Boş bırakılabilir.");
        tips.SetToolTip(numRlHoldout, "Verinin sonundan ayrılan ve seçimde hiç kullanılmayan pay.");
        tips.SetToolTip(numRlTrials, "Bu stratejiyi bulana kadar denediğin kombinasyon sayısı. Ne kadar çoksa sonucun şans olma olasılığı o kadar yüksek.");

        AddField(top, "Ne yapılsın", cmbRlMode);
        AddField(top, "Zaman dilimleri", intervals);
        AddField(top, "Seçim coinleri", txtRlSelect);
        AddField(top, "Görülmemiş coinler", txtRlUnseen);
        AddField(top, "Kilitli dönem (%)", numRlHoldout);
        AddField(top, "Önceki denemeler", numRlTrials);
        AddField(top, " ", btnRl);
        AddField(top, " ", btnRlCancel);
        AddField(top, " ", btnRlSave);

        lblRlInfo = new Label
        {
            AutoSize = true, Padding = new Padding(6, 2, 6, 6),
            Text = "En az 2-3 yıllık veri önerilir (üstteki gün sayısı). Sonuçlar üst çubuktaki komisyon, kayma, stop ve kaldıraç ile hesaplanır.\n" +
                   "Kilitli dönemi gördükten sonra ayar değiştirip tekrar denersen o dönem artık kilitli sayılmaz."
        };

        gridRl = NewRlGrid(("Karar", 8), ("Strateji", 20), ("Dilim", 5), ("Ayar", 22), ("Geçen", 6), ("Gel. getiri %", 8),
            ("Gel. Sharpe", 7), ("İleri test Sharpe", 8), ("PBO %", 6), ("Kilitli getiri %", 8), ("Kilitli düşüş %", 8), ("İşlem", 6));
        gridRlChecks = NewRlGrid(("Kontrol", 22), ("Sonuç", 9), ("Değer", 20), ("Ne demek", 60));
        gridRlChecks.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        gridRlChecks.Columns[3].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        plotRl = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill };

        var bottom = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        bottom.Panel1.Controls.Add(gridRlChecks);
        bottom.Panel2.Controls.Add(plotRl);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(lblRlInfo, 0, 1);
        layout.Controls.Add(gridRl, 0, 2);
        layout.Controls.Add(bottom, 0, 3);
        page.Controls.Add(layout);

        page.HandleCreated += (_, _) => { try { bottom.SplitterDistance = (int)(bottom.Width * 0.58); } catch { /* pencere çok dar */ } };
        void ModeChanged()
        {
            bool mine = cmbRlMode.SelectedIndex == 1;
            intervals.Enabled = !mine;   // kendi stratejisi üst çubuktaki zaman diliminde denetlenir
            numRlTrials.Value = mine && cmbStrategy.SelectedItem is StrategyDefinition d
                ? Math.Min(numRlTrials.Maximum, RobustnessLab.TrialsFromName(d.Name)) : 0;
        }
        cmbRlMode.SelectedIndexChanged += (_, _) => ModeChanged();
        cmbStrategy.SelectedIndexChanged += (_, _) => ModeChanged();
        gridRl.SelectionChanged += (_, _) => ShowRlDetails();
        gridRl.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) SaveRlStrategy(); };
        btnRlSave.Click += (_, _) => SaveRlStrategy();
        btnRl.Click += BtnRl_Click;
        btnRlCancel.Click += (_, _) => _rlCts?.Cancel();
        Action redraw = ShowRlDetails;
        Theme.Changed += redraw;
        FormClosed += (_, _) => { _rlCts?.Cancel(); Theme.Changed -= redraw; };
        return page;
    }

    private static DataGridView NewRlGrid(params (string Header, float Weight)[] cols)
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false, MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize   // dar pencerede başlık iki satıra iner
        };
        foreach (var (h, w) in cols)
            g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });
        return g;
    }

    private static List<string> ParseRlSymbols(string text) =>
        text.Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(NormalizeSymbol)
            .Where(s => s.Length > 0).Distinct().ToList();

    private async void BtnRl_Click(object? sender, EventArgs e)
    {
        bool mine = cmbRlMode.SelectedIndex == 1;
        var def = cmbStrategy.SelectedItem as StrategyDefinition;
        if (mine && def == null) { MessageBox.Show(this, "Önce üstten bir strateji seç."); return; }
        var intervals = mine ? new List<string> { (string)cmbInterval.SelectedItem! }
            : _rlIntervals.Where(c => c.Checked).Select(c => c.Text).ToList();
        if (intervals.Count == 0) { MessageBox.Show(this, "En az bir zaman dilimi işaretle."); return; }
        var select = ParseRlSymbols(txtRlSelect.Text);
        var unseen = ParseRlSymbols(txtRlUnseen.Text).Except(select).ToList();
        if (select.Count == 0) { MessageBox.Show(this, "En az bir seçim coini yaz (ör. BTC ETH)."); return; }
        var other = select.Concat(unseen).FirstOrDefault(s => AssetCatalog.Classify(s) != AssetSource.Binance);
        if (other != null) { MessageBox.Show(this, $"{other}: bu denetim yalnızca Binance kripto çiftleriyle çalışır."); return; }

        btnRl.Enabled = false;
        btnRlCancel.Enabled = true;
        _rlCts = new CancellationTokenSource();
        var ct = _rlCts.Token;
        try
        {
            var families = mine ? new List<VariantFamily> { VariantFamily.AroundStrategy(def!) }
                : ShortTermStrategies.All.Select(VariantFamily.FromTemplate).ToList();
            int perRun = families.Sum(f => f.Count);
            var opt = new RobustnessOptions
            {
                HoldoutRatio = (double)numRlHoldout.Value / 100,
                ExtraTrials = (int)numRlTrials.Value + perRun * (intervals.Count - 1)
            };
            int days = (int)numDays.Value;
            var allSettings = intervals.ToDictionary(i => i, i => ReadSettings(Intervals[i].PerYear));   // tıklama anındaki ayarlar
            var reports = new List<RobustnessReport>();
            long total = (long)perRun * intervals.Count;
            int finished = 0;
            foreach (var interval in intervals)
            {
                var load = new Progress<string>(m => lblStatus.Text = m);
                async Task<List<RobustnessData>> Load(List<string> symbols)
                {
                    var list = new List<RobustnessData>();
                    foreach (var s in symbols)
                    {
                        var c = await _repo.GetCandlesAsync(s, interval, DateTime.UtcNow.AddDays(-days), load, ct);
                        if (c.Count < 1000) throw new InvalidOperationException($"{s} {interval}: yalnızca {c.Count} mum var, en az 1.000 gerekir.");
                        list.Add(new RobustnessData(s, c));
                    }
                    return list;
                }
                var sel = await Load(select);
                var uns = await Load(unseen);
                _op.Begin(total);
                int before = finished;
                var progress = new Progress<int>(n => lblStatus.Text = $"Denetim {interval}: {before + n:N0} / {total:N0}" + _op.Report(before + n));
                reports.AddRange(await Task.Run(() => RobustnessLab.Run(families, interval, sel, uns, allSettings[interval], opt, progress, ct), ct));
                finished += perRun;
            }
            reports = reports.OrderBy(r => r.Verdict).ThenByDescending(r => r.Passed).ThenByDescending(r => r.WalkForwardSharpe).ToList();
            try { AuditStore.Save(reports); } catch { /* kayıt tutulamazsa sonuç yine gösterilir */ }
            UpdateAuditBadge();
            ShowRl(reports, select, unseen);
            lblStatus.Text = "Denetim tamamlandı.";
        }
        catch (OperationCanceledException) { lblStatus.Text = "Denetim iptal edildi."; }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(this, ex.Message); }
        finally
        {
            _op.End();
            btnRl.Enabled = true;
            btnRlCancel.Enabled = false;
            _rlCts?.Dispose();
            _rlCts = null;
        }
    }

    private static Color VerdictColor(RobustnessVerdict v) => v switch
    {
        RobustnessVerdict.Robust => Theme.Positive, RobustnessVerdict.Doubtful => Theme.Muted, _ => Theme.Negative
    };

    /// <summary>Üst çubukta seçili stratejinin bu zaman dilimindeki denetim sonucunu gösterir; ayrıntılar ipucu metnindedir.</summary>
    private void UpdateAuditBadge()
    {
        if (cmbStrategy.SelectedItem is not StrategyDefinition def || cmbInterval.SelectedItem is not string interval)
        {
            lblAudit.Text = "—";
            lblAudit.ForeColor = Theme.Muted;
            return;
        }
        var a = AuditStore.Find(def, interval);
        lblAudit.Text = a == null ? $"Yapılmadı ({interval})"
            : $"{a.Verdict switch { RobustnessVerdict.Robust => "Sağlam", RobustnessVerdict.Doubtful => "Şüpheli", _ => "Elendi" }} {a.Passed}/{a.Evaluated} ({interval})";
        lblAudit.ForeColor = a == null ? Theme.Muted : VerdictColor(a.Verdict);

        string tip = AuditStore.Describe(a);
        if (a is { BuiltIn: true } && PresetStrategies.Find(def, interval) is { } p)
            tip += $"\n{PresetStrategies.DataFrom:yyyy-MM-dd} – {PresetStrategies.LockedFrom:yyyy-MM-dd}: %{p.DevReturnPct:0.0} getiri, %{p.DevDrawdownPct:0.0} düşüş, {p.DevTrades:N0} işlem" +
                   $"\nKilitli son 12 ay: %{p.LockedReturnPct:0.0} getiri, %{p.LockedDrawdownPct:0.0} düşüş, {p.LockedTrades:N0} işlem" +
                   $"\nKoşullar: {PresetStrategies.AuditConditions}." +
                   "\nÜstteki stop, kaldıraç ya da maliyet farklıysa sonuç da farklı olur.";
        else if (a == null && Intervals.Keys.FirstOrDefault(i => PresetStrategies.Find(def, i) != null) is { } own)
            tip += $"\nBu hazır stratejinin parametreleri {own} grafiği için seçildi; {interval} diliminde denetlenmedi.";
        _auditTip.SetToolTip(lblAudit, tip);
    }

    private void ShowRl(List<RobustnessReport> reports, List<string> select, List<string> unseen)
    {
        static string F(double v, string f) => double.IsFinite(v) ? v.ToString(f, CultureInfo.CurrentCulture) : "—";
        gridRl.Rows.Clear();
        foreach (var r in reports)
        {
            var row = gridRl.Rows[gridRl.Rows.Add(r.VerdictText, r.Name, r.Interval, r.ParamsText, $"{r.Passed}/{r.Evaluated}",
                F(r.Dev.ReturnPct, "0.0"), F(r.Dev.Sharpe, "0.00"), F(r.WalkForwardSharpe, "0.00"), F(r.Pbo * 100, "0"),
                F(r.Holdout.ReturnPct, "0.0"), F(r.Holdout.MaxDrawdownPct, "0.0"), r.Dev.Trades + r.Holdout.Trades)];
            row.Tag = r;
            row.Cells[0].Style.ForeColor = VerdictColor(r.Verdict);
            row.Cells[5].Style.ForeColor = r.Dev.ReturnPct >= 0 ? Theme.Positive : Theme.Negative;
            row.Cells[9].Style.ForeColor = r.Holdout.ReturnPct >= 0 ? Theme.Positive : Theme.Negative;
        }
        int ok = reports.Count(r => r.Verdict == RobustnessVerdict.Robust), maybe = reports.Count(r => r.Verdict == RobustnessVerdict.Doubtful);
        lblRlInfo.Text = $"{reports.Count} sonuç: {ok} sağlam, {maybe} şüpheli, {reports.Count - ok - maybe} elendi.  ·  " +
            $"Seçim: {string.Join(", ", select)}{(unseen.Count > 0 ? "  ·  Görülmemiş: " + string.Join(", ", unseen) : "")}  ·  " +
            $"Kilitli dönem: {reports[0].HoldoutStart:yyyy-MM-dd} sonrası\n" +
            (ok == 0 ? "Hiçbir sonuç bütün kritik kontrolleri rahatça geçmedi: bu ayarlarla gerçek parayla çalıştırmak için kanıt yok."
                     : "Sağlam çıkanları da önce en az birkaç hafta paper trading ile izle. Geçmiş sonuç geleceği garanti etmez.");
        if (gridRl.Rows.Count > 0) { gridRl.ClearSelection(); gridRl.Rows[0].Selected = true; }
        ShowRlDetails();
    }

    private RobustnessReport? SelectedRl => gridRl.SelectedRows.Count > 0 ? gridRl.SelectedRows[0].Tag as RobustnessReport : null;

    private void ShowRlDetails()
    {
        var r = SelectedRl;
        btnRlSave.Enabled = r != null;
        gridRlChecks.Rows.Clear();
        var p = plotRl.Plot;
        p.Clear();
        if (r != null)
        {
            foreach (var c in r.Checks)
            {
                var row = gridRlChecks.Rows[gridRlChecks.Rows.Add(c.Name + (c.Critical ? " (kritik)" : ""),
                    c.Passed switch { true => "Geçti", false => "Kaldı", _ => "—" }, c.Value, c.Meaning)];
                row.Cells[1].Style.ForeColor = c.Passed switch { true => Theme.Positive, false => Theme.Negative, _ => Theme.Muted };
            }
            gridRlChecks.Rows.Add("Fikrin dayanağı", "", "", r.Rationale);
            gridRlChecks.ClearSelection();

            var eq = new double[r.DailyReturns.Length];
            double v = 100;
            for (int i = 0; i < eq.Length; i++) eq[i] = v *= 1 + r.DailyReturns[i];
            var line = p.Add.Scatter(r.Days.Select(d => d.ToOADate()).ToArray(), eq);
            line.MarkerSize = 0;
            line.LineWidth = 2;
            line.LegendText = "Sermaye (başlangıç 100)";
            var hold = p.Add.VerticalLine(r.HoldoutStart.ToOADate());
            hold.Color = ScottPlot.Colors.Orange;
            hold.LineWidth = 2;
            hold.LinePattern = ScottPlot.LinePattern.Dashed;
            hold.LegendText = "Kilitli dönem başlangıcı";
            p.Axes.DateTimeTicksBottom();
            p.ShowLegend(ScottPlot.Alignment.UpperLeft);
            p.Axes.AutoScale();
        }
        Theme.StylePlot(p);
        plotRl.Refresh();
    }

    private void SaveRlStrategy()
    {
        var r = SelectedRl;
        if (r == null) return;
        if (r.FamilyId == "user") { MessageBox.Show(this, "Bu zaten kayıtlı stratejin."); return; }
        if (r.Verdict != RobustnessVerdict.Robust && MessageBox.Show(this,
                $"Bu strateji denetimden geçmedi ({r.VerdictText}, {r.Passed}/{r.Evaluated}).\nYine de incelemek için kaydedilsin mi?",
                "Strateji kaydet", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var def = ParameterSweep.Clone(r.Strategy);
        def.Name = $"{r.Strategy.Name} {r.Interval} [{r.VerdictText}]";
        StrategyStore.Save(def);
        LoadStrategies(def.Name);
        cmbInterval.SelectedItem = r.Interval;
        lblStatus.Text = $"'{def.Name}' kaydedildi ve seçildi. Grafikte görmek için F5.";
    }
}
