using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>Botlar → "Parametre Taraması": seçilen botun parametrelerini tarar, eğitim/test sonuçlarını sıralar.</summary>
public partial class Form1
{
    private TabControl _botTabs = null!;
    private ComboBox cmbBsBot = null!;
    private DataGridView gridBsParams = null!, gridBsResults = null!;
    private NumericUpDown numBsTrain = null!, numBsMinCount = null!;
    private Label lblBsCount = null!, lblBsSummary = null!;
    private Button btnBs = null!, btnBsCancel = null!;
    private CancellationTokenSource? _bsCts;
    private BotKind _bsKind;
    private List<string> _bsKeys = new();

    private static readonly (string Name, BotKind Kind)[] BotKinds =
    {
        ("Grid Bot", BotKind.Grid), ("DCA Bot", BotKind.Dca), ("Kırılım Botu", BotKind.Breakout), ("Rejim Botu", BotKind.Regime)
    };

    private TabPage BuildBotSweepPage()
    {
        var page = new TabPage("Parametre Taraması");
        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6) };
        cmbBsBot = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        cmbBsBot.Items.AddRange(BotKinds.Select(b => (object)b.Name).ToArray());
        numBsTrain = BotNum(30, 100, 70, 0, 55, 5);
        numBsMinCount = BotNum(0, 10000, 3, 0, 60);
        btnBs = new Button { Text = "Taramayı Başlat", AutoSize = true, Height = 30 };
        btnBsCancel = new Button { Text = "İptal", AutoSize = true, Height = 30, Enabled = false };
        lblBsCount = new Label { AutoSize = true, Margin = new Padding(10, 8, 3, 0), ForeColor = Theme.Muted };
        top.Controls.Add(BotLabel("Bot:")); top.Controls.Add(cmbBsBot);
        top.Controls.Add(BotLabel("Eğitim payı % (100 = test yok):")); top.Controls.Add(numBsTrain);
        top.Controls.Add(BotLabel("En az işlem/döngü:")); top.Controls.Add(numBsMinCount);
        top.Controls.Add(btnBs); top.Controls.Add(btnBsCancel); top.Controls.Add(lblBsCount);

        var hint = new Label
        {
            AutoSize = true, Padding = new Padding(6, 0, 6, 4), ForeColor = Theme.Muted,
            Text = "Taramak istediğin parametrenin 'Tara' kutusunu işaretle ve başlangıç / bitiş / adım değerlerini gir. Diğer ayarlar botun kendi sekmesinden alınır. " +
                   "Veri eğitim ve test olarak ikiye bölünür: en iyi ayarı eğitimde seç, testte de iyi çalışıyorsa daha güvenilirdir. " +
                   "Sonuç satırına çift tıklarsan değerler botun sekmesine yazılır ve test edilir."
        };
        lblBsSummary = new Label { AutoSize = true, Padding = new Padding(6, 4, 6, 4), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold) };

        gridBsParams = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.CellSelect
        };
        gridBsParams.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Tara", FillWeight = 10 });
        gridBsParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Parametre", FillWeight = 40, ReadOnly = true });
        gridBsParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Şu an", FillWeight = 15, ReadOnly = true });
        gridBsParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Başlangıç", FillWeight = 15 });
        gridBsParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Bitiş", FillWeight = 15 });
        gridBsParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Adım", FillWeight = 12 });
        gridBsParams.CurrentCellDirtyStateChanged += (_, _) => { if (gridBsParams.IsCurrentCellDirty) gridBsParams.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        gridBsParams.CellValueChanged += (_, _) => UpdateBsCount();

        gridBsResults = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false
        };
        foreach (var (h, w, num) in new[]
                 {
                     ("#", 5f, true), ("Parametreler", 40f, false), ("Eğitim getiri %", 9f, true), ("Eğitim MaxDD %", 9f, true),
                     ("Eğitim işlem", 7f, true), ("Eğitim getiri/DD", 8f, true), ("Test getiri %", 9f, true), ("Test MaxDD %", 9f, true),
                     ("Test işlem", 7f, true), ("Not", 12f, false)
                 })
        {
            var col = new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.Automatic };
            if (num) { col.ValueType = typeof(double); col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight; col.DefaultCellStyle.Format = "N2"; }
            gridBsResults.Columns.Add(col);
        }
        gridBsResults.Columns[0].DefaultCellStyle.Format = "N0";
        gridBsResults.Columns[4].DefaultCellStyle.Format = "N0";
        gridBsResults.Columns[8].DefaultCellStyle.Format = "N0";
        for (int i = 6; i <= 8; i++) gridBsResults.Columns[i].DefaultCellStyle.BackColor = Theme.ColumnHighlight;
        gridBsResults.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex is 2 or 6 && e.Value is double v)
                e.CellStyle!.ForeColor = v >= 0 ? Theme.Positive : Theme.Negative;
        };
        gridBsResults.CellDoubleClick += GridBsResults_CellDoubleClick;

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(gridBsParams);
        split.Panel2.Controls.Add(gridBsResults);
        page.Controls.Add(BotLayout(top, hint, lblBsSummary, split));
        page.HandleCreated += (_, _) => { try { split.SplitterDistance = Math.Max(120, (int)(split.Height * 0.33)); } catch { } };
        // sekme açılınca güncel bot ayarlarını göster
        page.Enter += (_, _) => { if (cmbBsBot.SelectedIndex >= 0 && !btnBsCancel.Enabled) FillBsParams(); };

        cmbBsBot.SelectedIndexChanged += (_, _) => FillBsParams();
        btnBs.Click += BtnBs_Click;
        btnBsCancel.Click += (_, _) => _bsCts?.Cancel();
        FormClosed += (_, _) => _bsCts?.Cancel();
        cmbBsBot.SelectedIndex = 0;
        return page;
    }

    /// <summary>Botun sekmesindeki ayarlar (grid aralığı boşsa 0).</summary>
    private object CurrentBotSettings(BotKind kind, List<Candle>? candles = null) => kind switch
    {
        BotKind.Grid => candles != null ? ReadGridSettings(candles) : new GridBotSettings
        {
            Lower = PriceText.TryParse(txtGridLower.Text, out var lo) ? lo : 0,
            Upper = PriceText.TryParse(txtGridUpper.Text, out var hi) ? hi : 0,
            Grids = (int)numGridCount.Value,
            Spacing = cmbGridSpacing.SelectedIndex == 1 ? GridSpacing.Geometric : GridSpacing.Arithmetic,
            StopLoss = PriceText.TryParse(txtGridSl.Text, out var sl) ? sl : 0,
            TakeProfit = PriceText.TryParse(txtGridTp.Text, out var tp) ? tp : 0
        },
        BotKind.Dca => ReadDca(),
        BotKind.Breakout => ReadBreakout(),
        _ => ReadRegime()
    };

    private static string Num(double v) => v.ToString("0.########", CultureInfo.CurrentCulture);

    private void FillBsParams()
    {
        _bsKind = BotKinds[Math.Max(0, cmbBsBot.SelectedIndex)].Kind;
        var current = CurrentBotSettings(_bsKind);
        var ps = BotSweep.Params(_bsKind);
        _bsKeys = ps.Select(p => p.Key).ToList();
        gridBsParams.Rows.Clear();
        foreach (var p in ps)
        {
            double v = BotSweep.Get(_bsKind, current, p.Key);
            // fiyat parametrelerinde adım, değerin ~%2'si önerilir
            double step = p.Step > 0 ? p.Step : v > 0 ? RoundNice(v * 0.02) : 0;
            gridBsParams.Rows.Add(false, p.Name, Num(v), Num(v), Num(v), Num(step));
        }
        UpdateBsCount();
    }

    private static double RoundNice(double v)
    {
        if (v <= 0) return 0;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        return Math.Round(v / mag) * mag;
    }

    private List<BotRange>? ReadBsRanges(out string? error)
    {
        error = null;
        var ranges = new List<BotRange>();
        var ps = BotSweep.Params(_bsKind);
        for (int i = 0; i < gridBsParams.Rows.Count; i++)
        {
            var row = gridBsParams.Rows[i];
            if (row.Cells[0].Value is not true) continue;
            if (!PriceText.TryParse(row.Cells[3].Value?.ToString(), out var from) ||
                !PriceText.TryParse(row.Cells[4].Value?.ToString(), out var to) ||
                !PriceText.TryParse(row.Cells[5].Value?.ToString() ?? "0", out var step))
            {
                // adım boşsa 0 kabul edilir
                if (!PriceText.TryParse(row.Cells[3].Value?.ToString(), out from) || !PriceText.TryParse(row.Cells[4].Value?.ToString(), out to))
                {
                    error = $"'{ps[i].Name}' için başlangıç ve bitiş sayı olmalı.";
                    return null;
                }
                step = 0;
            }
            if (to < from) { error = $"'{ps[i].Name}': bitiş başlangıçtan küçük."; return null; }
            if (step <= 0 && to > from) { error = $"'{ps[i].Name}': adım sıfırdan büyük olmalı."; return null; }
            if (from < ps[i].Min || to > ps[i].Max) { error = $"'{ps[i].Name}' {Num(ps[i].Min)} ile {Num(ps[i].Max)} arasında olmalı."; return null; }
            if (ps[i].Integer && step > 0 && step < 1) step = 1;
            ranges.Add(new BotRange(ps[i].Key, from, to, step));
        }
        return ranges;
    }

    private void UpdateBsCount()
    {
        var r = ReadBsRanges(out var err);
        if (r == null) { lblBsCount.Text = err; lblBsCount.ForeColor = Theme.Negative; return; }
        long n = r.Count == 0 ? 0 : BotSweep.CountCombinations(r);
        lblBsCount.ForeColor = n > BotSweep.MaxCombinations ? Theme.Negative : Theme.Muted;
        lblBsCount.Text = r.Count == 0 ? "Taranacak parametre seçilmedi." : $"{n:N0} kombinasyon" + (n > BotSweep.MaxCombinations ? $" (en fazla {BotSweep.MaxCombinations:N0})" : "");
    }

    private async void BtnBs_Click(object? sender, EventArgs e)
    {
        gridBsParams.EndEdit();
        var ranges = ReadBsRanges(out var err);
        if (ranges == null) { MessageBox.Show(err, "Parametre taraması"); return; }
        if (ranges.Count == 0) { MessageBox.Show("En az bir parametrenin 'Tara' kutusunu işaretle.", "Parametre taraması"); return; }
        long n = BotSweep.CountCombinations(ranges);
        if (n > BotSweep.MaxCombinations) { MessageBox.Show($"{n:N0} kombinasyon çok fazla (en fazla {BotSweep.MaxCombinations:N0}).", "Parametre taraması"); return; }

        var kind = _bsKind;
        btnBs.Enabled = false;
        btnBsCancel.Enabled = true;
        cmbBsBot.Enabled = false;
        _bsCts = new CancellationTokenSource();
        var ct = _bsCts.Token;
        try
        {
            var candles = await LoadBotCandlesAsync();
            if (candles == null) return;
            var baseSettings = CurrentBotSettings(kind, candles);
            int[]? targets = null;
            if (kind == BotKind.Dca && ((DcaBotSettings)baseSettings).Start == DcaStart.StrategySignal)
            {
                if (cmbStrategy.SelectedItem is not StrategyDefinition def) { MessageBox.Show("DCA strateji sinyaliyle başlıyor: üstten bir strateji seç."); return; }
                targets = await Task.Run(() => new RuleBasedStrategy(def).GenerateTargets(candles), ct);
            }
            double trainRatio = (double)numBsTrain.Value / 100;
            _op.Begin((int)Math.Min(n, int.MaxValue));
            var progress = new Progress<int>(d => lblStatus.Text = $"Bot taraması: {d:N0} / {n:N0} kombinasyon" + _op.Report(d));
            var rows = await Task.Run(() => BotSweep.Run(kind, baseSettings, candles, ranges, trainRatio, targets, progress, ct), ct);
            ShowBs(kind, rows, ranges, candles, trainRatio);
            lblStatus.Text = $"Bot taraması tamamlandı ({rows.Count:N0} kombinasyon).";
        }
        catch (OperationCanceledException) { lblStatus.Text = "Bot taraması iptal edildi."; }
        catch (Exception ex) { lblStatus.Text = "Hata: " + ex.Message; MessageBox.Show(ex.Message, "Parametre taraması"); }
        finally
        {
            _op.End();
            btnBs.Enabled = true;
            btnBsCancel.Enabled = false;
            cmbBsBot.Enabled = true;
            _bsCts?.Dispose();
            _bsCts = null;
        }
    }

    private List<BotRange> _bsLastRanges = new();
    private BotKind _bsLastKind;

    private void ShowBs(BotKind kind, List<BotSweepRow> rows, List<BotRange> ranges, List<Candle> candles, double trainRatio)
    {
        _bsLastRanges = ranges;
        _bsLastKind = kind;
        int minCount = (int)numBsMinCount.Value;
        var ordered = rows
            .OrderBy(r => r.Error != null ? 2 : r.Train!.Count < minCount ? 1 : 0)
            .ThenByDescending(r => r.Train?.ReturnOverDd ?? double.MinValue)
            .ToList();

        gridBsResults.Rows.Clear();
        foreach (var r in ordered.Take(3000))
        {
            int i = r.Error != null
                ? gridBsResults.Rows.Add((double)r.Id, r.ParamsText, null, null, null, null, null, null, null, r.Error)
                : gridBsResults.Rows.Add((double)r.Id, r.ParamsText, r.Train!.ReturnPct, r.Train.MaxDrawdownPct, (double)r.Train.Count,
                    r.Train.ReturnOverDd, r.Test?.ReturnPct, r.Test?.MaxDrawdownPct, r.Test == null ? null : (double)r.Test.Count,
                    r.Train.Count < minCount ? "az işlem" : "");
            var row = gridBsResults.Rows[i];
            row.Tag = r;
            if (r.Error != null || r.Train!.Count < minCount) row.DefaultCellStyle.ForeColor = Theme.Muted;
        }

        var ok = rows.Where(r => r.Error == null).ToList();
        var inv = CultureInfo.CurrentCulture;
        int split = trainRatio >= 0.999 ? candles.Count : (int)(candles.Count * trainRatio);
        string period = split < candles.Count
            ? $"eğitim {candles[0].OpenTime:yyyy-MM-dd} → {candles[split - 1].OpenTime:yyyy-MM-dd}, test {candles[split].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd}"
            : $"{candles[0].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd} (test yok)";
        var best = ordered.FirstOrDefault(r => r.Error == null && r.Train!.Count >= minCount);
        int withTest = ok.Count(r => r.Test != null);
        lblBsSummary.Text =
            $"{BotKinds.First(b => b.Kind == kind).Name} | {rows.Count:N0} kombinasyon ({rows.Count - ok.Count:N0} geçersiz) | {period}\n" +
            (ok.Count == 0 ? "Geçerli sonuç yok." :
                $"Eğitimde kârlı: {ok.Count(r => r.Train!.ReturnPct > 0)}/{ok.Count}" +
                (withTest > 0 ? $" | Testte kârlı: {ok.Count(r => r.Test != null && r.Test.ReturnPct > 0)}/{withTest}" : "") +
                (best != null ? $" | En iyi (eğitim getiri/DD): {best.ParamsText} → eğitim %{best.Train!.ReturnPct.ToString("0.0", inv)}" +
                                (best.Test != null ? $", test %{best.Test.ReturnPct.ToString("0.0", inv)}" : "") : "")) +
            (ordered.Count > 3000 ? "  (ilk 3000 satır gösteriliyor)" : "");
    }

    private void GridBsResults_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || gridBsResults.Rows[e.RowIndex].Tag is not BotSweepRow r || r.Error != null) return;
        ApplyBotValues(_bsLastKind, _bsLastRanges.Select(x => x.Key).ToList(), r.Values);
        int tab = _bsLastKind switch { BotKind.Grid => 0, BotKind.Dca => 1, BotKind.Breakout => 2, _ => 3 };
        _botTabs.SelectedIndex = tab;
        switch (_bsLastKind)
        {
            case BotKind.Grid: BtnGridRun_Click(this, EventArgs.Empty); break;
            case BotKind.Dca: BtnDcaRun_Click(this, EventArgs.Empty); break;
            case BotKind.Breakout: BtnBrRun_Click(this, EventArgs.Empty); break;
            default: BtnRgRun_Click(this, EventArgs.Empty); break;
        }
    }

    private static void SetNum(NumericUpDown n, double v) => n.Value = Math.Clamp((decimal)v, n.Minimum, n.Maximum);

    /// <summary>Taramada bulunan değerleri botun sekmesindeki kutulara yazar.</summary>
    private void ApplyBotValues(BotKind kind, IReadOnlyList<string> keys, IReadOnlyList<double> values)
    {
        for (int i = 0; i < keys.Count; i++)
        {
            double v = values[i];
            string k = keys[i];
            switch (kind)
            {
                case BotKind.Grid:
                    switch (k)
                    {
                        case "Grids": SetNum(numGridCount, v); break;
                        case "Lower": txtGridLower.Text = PriceText.Format(v); break;
                        case "Upper": txtGridUpper.Text = PriceText.Format(v); break;
                        case "Geometric": cmbGridSpacing.SelectedIndex = v >= 0.5 ? 1 : 0; break;
                        case "StopLoss": txtGridSl.Text = v > 0 ? PriceText.Format(v) : ""; break;
                        case "TakeProfit": txtGridTp.Text = v > 0 ? PriceText.Format(v) : ""; break;
                    }
                    break;
                case BotKind.Dca:
                    var dcaMap = new Dictionary<string, NumericUpDown>
                    {
                        ["SafetyOrder"] = numDcaSo, ["MaxSafetyOrders"] = numDcaMaxSo, ["DeviationPct"] = numDcaDev, ["StepScale"] = numDcaStep,
                        ["VolumeScale"] = numDcaVol, ["TakeProfitPct"] = numDcaTp, ["StopLossPct"] = numDcaSl, ["CooldownBars"] = numDcaCooldown
                    };
                    if (dcaMap.TryGetValue(k, out var dn)) SetNum(dn, v);
                    break;
                default:
                    var map = new Dictionary<string, NumericUpDown>
                    {
                        ["EntryPeriod"] = numBrEntry, ["ExitPeriod"] = numBrExit, ["AtrPeriod"] = numBrAtr, ["AtrMultiplier"] = numBrMult,
                        ["Br.EntryPeriod"] = numBrEntry, ["Br.ExitPeriod"] = numBrExit, ["Br.AtrPeriod"] = numBrAtr, ["Br.AtrMultiplier"] = numBrMult,
                        ["AdxPeriod"] = numRgAdx, ["TrendOn"] = numRgOn, ["TrendOff"] = numRgOff, ["GridLookback"] = numRgLookback,
                        ["Grids"] = numRgGrids, ["GridExitPct"] = numRgExit
                    };
                    if (map.TryGetValue(k, out var n)) SetNum(n, v);
                    break;
            }
        }
    }
}
