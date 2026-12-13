using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche;

public partial class Form1
{
    private DataGridView gridParams = null!, gridSweep = null!;
    private readonly BindingSource _sweepBs = new();
    private NumericUpDown numTrain = null!;
    private Button btnSweep = null!, btnSweepCancel = null!;
    private Label lblCombos = null!, lblSweepInfo = null!;

    private List<SweepSlot> _slots = new();
    private List<SweepRange> _lastRanges = new();
    private List<SweepResult> _sweepRows = new();
    private StrategyDefinition? _sweepDef;
    private string? _sortProp;
    private bool _sortDesc = true;
    private bool _loadingParams;
    private CancellationTokenSource? _sweepCts;

    // ---------------------------------------------------------------- Sekme kurulumu

    private TabPage BuildSweepTab()
    {
        var page = new TabPage("Parametre Taraması");

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(6)
        };
        numTrain = new NumericUpDown { Minimum = 50, Maximum = 90, Value = 70, Width = 60 };
        var btnReload = new Button { Text = "Parametreleri Yenile", Width = 150, Height = 30 };
        btnSweep = new Button { Text = "Taramayı Başlat", Width = 140, Height = 30 };
        btnSweepCancel = new Button { Text = "İptal", Width = 80, Height = 30, Enabled = false };
        lblCombos = new Label { AutoSize = true, Margin = new Padding(12, 8, 3, 0) };

        top.Controls.Add(new Label { Text = "Eğitim oranı (%), kalanı test:", AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        top.Controls.Add(numTrain);
        top.Controls.Add(btnReload);
        top.Controls.Add(btnSweep);
        top.Controls.Add(btnSweepCancel);
        top.Controls.Add(lblCombos);

        gridParams = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        gridParams.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Tara", FillWeight = 7 });
        gridParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Parametre", ReadOnly = true, FillWeight = 55 });
        gridParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Mevcut", ReadOnly = true, FillWeight = 10 });
        gridParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Başlangıç", FillWeight = 10 });
        gridParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Bitiş", FillWeight = 10 });
        gridParams.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Adım", FillWeight = 10 });
        gridParams.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (gridParams.IsCurrentCellDirty) gridParams.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        gridParams.CellValueChanged += (_, _) => { if (!_loadingParams) UpdateComboCount(); };

        lblSweepInfo = new Label
        {
            AutoSize = true,
            Padding = new Padding(6, 6, 6, 6),
            Text = "Taramak istediğin parametrelerin 'Tara' kutusunu işaretle, aralığı ayarla ve 'Taramayı Başlat'a bas."
        };

        gridSweep = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            RowHeadersVisible = false,
            AutoGenerateColumns = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false
        };
        AddCol(gridSweep, "Id", "#", 5, "0");
        AddCol(gridSweep, "ParamsText", "Parametreler", 40);
        AddCol(gridSweep, "TrainTrades", "Eğ. İşlem", 7, "0");
        AddCol(gridSweep, "TrainReturn", "Eğ. Getiri %", 8, "F2");
        AddCol(gridSweep, "TrainDD", "Eğ. MaxDD %", 8, "F2");
        AddCol(gridSweep, "TrainSharpe", "Eğ. Sharpe", 7, "F2");
        AddCol(gridSweep, "TrainPF", "Eğ. PF", 6, "F2");
        AddCol(gridSweep, "TestTrades", "Test İşlem", 7, "0", test: true);
        AddCol(gridSweep, "TestReturn", "Test Getiri %", 8, "F2", test: true);
        AddCol(gridSweep, "TestDD", "Test MaxDD %", 8, "F2", test: true);
        AddCol(gridSweep, "TestSharpe", "Test Sharpe", 7, "F2", test: true);
        AddCol(gridSweep, "TestPF", "Test PF", 6, "F2", test: true);
        gridSweep.DataSource = _sweepBs;
        gridSweep.ColumnHeaderMouseClick += GridSweep_ColumnHeaderMouseClick;
        gridSweep.CellDoubleClick += GridSweep_CellDoubleClick;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(gridParams, 0, 1);
        layout.Controls.Add(lblSweepInfo, 0, 2);
        layout.Controls.Add(gridSweep, 0, 3);
        page.Controls.Add(layout);

        btnReload.Click += (_, _) => LoadSweepParams();
        btnSweep.Click += BtnSweep_Click;
        btnSweepCancel.Click += (_, _) => _sweepCts?.Cancel();
        cmbStrategy.SelectedIndexChanged += (_, _) => LoadSweepParams();
        numSl.ValueChanged += (_, _) =>
        {
            if (gridParams.Rows.Count > 0)
                gridParams.Rows[gridParams.Rows.Count - 1].Cells[2].Value = Fmt((double)numSl.Value);
        };

        return page;
    }

    private static void AddCol(DataGridView g, string prop, string header, float weight, string? fmt = null, bool test = false)
    {
        var col = new DataGridViewTextBoxColumn
        {
            DataPropertyName = prop,
            HeaderText = header,
            FillWeight = weight,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Programmatic
        };
        if (fmt != null) col.DefaultCellStyle.Format = fmt;
        if (test) col.DefaultCellStyle.BackColor = Theme.ColumnHighlight;
        g.Columns.Add(col);
    }

    // ---------------------------------------------------------------- Parametre listesi

    private SweepSlot StopSlot() => new()
    {
        BaseLabel = "Stop-loss (%), fiyat hareketi",
        Short = "Stop-loss%",
        Current = (double)numSl.Value,
        Min = 0.1,
        Max = 50,
        Integer = false,
        IsStopLoss = true
    };

    private static string Fmt(double v) => v.ToString("0.####", CultureInfo.CurrentCulture);

    private void LoadSweepParams()
    {
        _loadingParams = true;
        gridParams.Rows.Clear();
        _slots = new List<SweepSlot>();

        if (cmbStrategy.SelectedItem is StrategyDefinition def)
        {
            _slots = ParameterSweep.GetSlots(def);
            _slots.Add(StopSlot());
            foreach (var s in _slots)
            {
                var (from, to, step) = DefaultRange(s);
                gridParams.Rows.Add(false, s.Label, Fmt(s.Current), Fmt(from), Fmt(to), Fmt(step));
            }
        }
        _loadingParams = false;
        UpdateComboCount();
    }

    private static (double From, double To, double Step) DefaultRange(SweepSlot s)
    {
        if (s.IsStopLoss) return (1, 6, 1);
        if (s.Choices != null) return (s.Min, s.Max, 1);   // seçim (ör. MA tipi): tüm seçenekler
        double cur = s.Current;
        if (s.Integer)
        {
            double step = Math.Max(1, Math.Round(cur / 5));
            return (Math.Max(s.Min, Math.Round(cur - 2 * step)), Math.Min(s.Max, Math.Round(cur + 2 * step)), step);
        }
        double st = Math.Abs(cur) < 1e-9 ? 0.1 : Math.Round(Math.Abs(cur) / 10, 2);
        if (st <= 0) st = 0.01;
        return (Math.Max(s.Min, cur - 3 * st), Math.Min(s.Max, cur + 3 * st), st);
    }

    private static bool TryNum(object? cell, out double v)
    {
        string s = Convert.ToString(cell, CultureInfo.CurrentCulture)?.Trim() ?? "";
        return double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v)
            || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    private List<SweepRange>? ReadRanges(out string? error)
    {
        error = null;
        var list = new List<SweepRange>();
        for (int i = 0; i < gridParams.Rows.Count && i < _slots.Count; i++)
        {
            var row = gridParams.Rows[i];
            if (row.Cells[0].Value is not true) continue;
            var slot = _slots[i];

            if (!TryNum(row.Cells[3].Value, out double from) ||
                !TryNum(row.Cells[4].Value, out double to) ||
                !TryNum(row.Cells[5].Value, out double step))
            {
                error = $"'{slot.Label}' için başlangıç, bitiş veya adım geçerli bir sayı değil.";
                return null;
            }
            if (step <= 0) { error = $"'{slot.Label}': adım 0'dan büyük olmalı."; return null; }
            if (to < from) { error = $"'{slot.Label}': bitiş, başlangıçtan küçük olamaz."; return null; }
            if (from < slot.Min || to > slot.Max)
            {
                error = $"'{slot.Label}': değerler {Fmt(slot.Min)} ile {Fmt(slot.Max)} arasında olmalı.";
                return null;
            }
            list.Add(new SweepRange { Slot = slot, From = from, To = to, Step = step });
        }
        return list;
    }

    private void UpdateComboCount()
    {
        if (gridParams.Rows.Count == 0) { lblCombos.Text = ""; return; }
        var ranges = ReadRanges(out _);
        if (ranges == null) { lblCombos.Text = "Kombinasyon sayısı: (geçersiz değer var)"; return; }
        long n = ranges.Count == 0 ? 0 : ParameterSweep.CountCombinations(ranges);
        lblCombos.Text = $"Kombinasyon sayısı: {n:N0}  (en fazla {ParameterSweep.MaxCombinations:N0})";
    }

    // ---------------------------------------------------------------- Taramayı çalıştır

    private async void BtnSweep_Click(object? sender, EventArgs e)
    {
        if (cmbStrategy.SelectedItem is not StrategyDefinition def)
        {
            MessageBox.Show("Önce bir strateji seç.");
            return;
        }

        gridParams.EndEdit();
        var ranges = ReadRanges(out string? error);
        if (ranges == null) { MessageBox.Show(error); return; }
        if (ranges.Count == 0)
        {
            MessageBox.Show("Taramak için en az bir parametrenin 'Tara' kutusunu işaretle.");
            return;
        }

        long total = ParameterSweep.CountCombinations(ranges);
        if (total > ParameterSweep.MaxCombinations)
        {
            MessageBox.Show($"{total:N0} kombinasyon çok fazla (en fazla {ParameterSweep.MaxCombinations:N0}). " +
                            "Adımı büyüt, aralığı daralt ya da daha az parametre işaretle.");
            return;
        }

        btnSweep.Enabled = false;
        btnSweepCancel.Enabled = true;
        _sweepCts = new CancellationTokenSource();
        var ct = _sweepCts.Token;

        try
        {
            string symbol = (string)cmbSymbol.SelectedItem!;
            string interval = (string)cmbInterval.SelectedItem!;
            int days = (int)numDays.Value;
            var (_, perYear) = Intervals[interval];

            var dataProgress = new Progress<string>(m => lblStatus.Text = m);
            var candles = await _repo.GetCandlesAsync(symbol, interval, DateTime.UtcNow.AddDays(-days), dataProgress);
            if (candles.Count < 500)
            {
                MessageBox.Show("Tarama için en az 500 mum gerekir. Gün sayısını artır.");
                return;
            }

            var settings = ReadSettings(perYear);   // funding dahil, backtest ile aynı ayarlar
            double ratio = (double)numTrain.Value / 100.0;

            var sweepProgress = new Progress<int>(n => lblStatus.Text = $"Tarama: {n:N0} / {total:N0}");
            var results = await Task.Run(
                () => ParameterSweep.Run(def, candles, ranges, settings, ratio, sweepProgress, ct), ct);

            _sweepDef = def;
            _lastRanges = ranges;
            _sweepRows = results;
            ApplySort(nameof(SweepResult.TrainSharpe), true);

            int split = ParameterSweep.SplitIndex(candles.Count, ratio);
            decimal holdTrain = (candles[split - 1].Close / candles[0].Close - 1) * 100;
            decimal holdTest = (candles[^1].Close / candles[split].Close - 1) * 100;
            lblSweepInfo.Text =
                $"{def.Name} | {symbol} {interval} | {settings.Leverage}x | {total:N0} kombinasyon\n" +
                $"Eğitim: {candles[0].OpenTime:yyyy-MM-dd} → {candles[split - 1].OpenTime:yyyy-MM-dd} (al-tut %{holdTrain:F1})   |   " +
                $"Test: {candles[split].OpenTime:yyyy-MM-dd} → {candles[^1].OpenTime:yyyy-MM-dd} (al-tut %{holdTest:F1})\n" +
                "Başlığa tıkla: sırala (tekrar tıkla: ters çevir). Satıra çift tıkla: bu parametrelerle yeni strateji kaydet.\n" +
                "Eğitimde iyi ama testte kötü olanlar overfit'tir; iki dönemde de tutarlı olanlara bak.";
            lblStatus.Text = "Tarama tamamlandı.";
        }
        catch (OperationCanceledException)
        {
            lblStatus.Text = "Tarama iptal edildi.";
        }
        catch (Exception ex)
        {
            lblStatus.Text = "Hata: " + ex.Message;
        }
        finally
        {
            btnSweep.Enabled = true;
            btnSweepCancel.Enabled = false;
            _sweepCts?.Dispose();
            _sweepCts = null;
        }
    }

    // ---------------------------------------------------------------- Sıralama ve seçim

    private void ApplySort(string propName, bool desc)
    {
        var prop = typeof(SweepResult).GetProperty(propName);
        if (prop == null || _sweepRows.Count == 0) return;

        _sortProp = propName;
        _sortDesc = desc;
        _sweepRows = (desc
            ? _sweepRows.OrderByDescending(r => prop.GetValue(r))
            : _sweepRows.OrderBy(r => prop.GetValue(r))).ToList();
        _sweepBs.DataSource = _sweepRows;

        foreach (DataGridViewColumn c in gridSweep.Columns)
            c.HeaderCell.SortGlyphDirection = c.DataPropertyName == propName
                ? (desc ? SortOrder.Descending : SortOrder.Ascending)
                : SortOrder.None;
    }

    private void GridSweep_ColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        string prop = gridSweep.Columns[e.ColumnIndex].DataPropertyName;
        ApplySort(prop, _sortProp == prop ? !_sortDesc : true);
    }

    private void GridSweep_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _sweepDef == null) return;
        if (gridSweep.Rows[e.RowIndex].DataBoundItem is not SweepResult r) return;

        var def = ParameterSweep.BuildStrategy(_sweepDef, _lastRanges, r.Values, out double? stopPct);
        string baseName = _sweepDef.Name.Split(" - tarama #")[0];
        def.Name = $"{baseName} - tarama #{r.Id} ({DateTime.Now:ddMM HHmm})";
        StrategyStore.Save(def);

        if (stopPct != null)
            numSl.Value = Math.Clamp((decimal)Math.Round(stopPct.Value, 1), numSl.Minimum, numSl.Maximum);

        LoadStrategies(def.Name);
        MessageBox.Show($"'{def.Name}' kaydedildi ve seçildi.\n\n{r.ParamsText}\n\n" +
                        "'Testi Çalıştır' ile tüm veride grafik üzerinde görebilirsin.");
    }
}