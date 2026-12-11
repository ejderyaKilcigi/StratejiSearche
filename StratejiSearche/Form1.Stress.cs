using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>"Stres Testi" sekmesi. Son testin verisi SetStressContext ile verilir.</summary>
public partial class Form1
{
    private List<Candle>? _sCandles;
    private IStrategy? _sStrategy;
    private BacktestSettings? _sSettings;
    private string _sName = "";
    private DataGridView gridStress = null!;
    private Label lblStress = null!;
    private Button btnStress = null!;
    private NumericUpDown numSeg = null!, numMc = null!;

    private void SetStressContext(List<Candle> candles, IStrategy strategy, BacktestSettings settings, string name)
    {
        _sCandles = candles;
        _sStrategy = strategy;
        _sSettings = settings;
        _sName = name;
        if (lblStress != null) lblStress.Text = $"Hazır: {name}. 'Stres testini çalıştır'a bas.";
    }

    private TabPage BuildStressTab()
    {
        var tab = new TabPage("Stres Testi");

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        btnStress = new Button { Text = "Stres testini çalıştır", AutoSize = true };
        numSeg = new NumericUpDown { Minimum = 2, Maximum = 12, Value = 4, Width = 50 };
        numMc = new NumericUpDown { Minimum = 100, Maximum = 20000, Value = 2000, Increment = 500, Width = 80 };
        top.Controls.Add(btnStress);
        top.Controls.Add(new Label { Text = "Dönem sayısı:", AutoSize = true, Margin = new Padding(12, 6, 3, 0) });
        top.Controls.Add(numSeg);
        top.Controls.Add(new Label { Text = "Monte Carlo deneme:", AutoSize = true, Margin = new Padding(12, 6, 3, 0) });
        top.Controls.Add(numMc);

        lblStress = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 44,
            Padding = new Padding(8, 4, 8, 0),
            Text = "Önce ana ekranda bir test çalıştır; sonra buradan stres testine sok."
        };

        gridStress = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        gridStress.Columns.Add("g", "Grup");
        gridStress.Columns.Add("n", "Test");
        gridStress.Columns.Add("t", "İşlem");
        gridStress.Columns.Add("r", "Getiri %");
        gridStress.Columns.Add("d", "Maks. düşüş %");
        gridStress.Columns.Add("o", "Not");
        gridStress.Columns[1].FillWeight = 200;
        gridStress.Columns[5].FillWeight = 200;

        tab.Controls.Add(gridStress);
        tab.Controls.Add(lblStress);
        tab.Controls.Add(top);

        btnStress.Click += async (_, _) =>
        {
            if (_sCandles == null || _sStrategy == null || _sSettings == null)
            {
                lblStress.Text = "Önce ana ekranda 'Testi Çalıştır' ile bir test yap.";
                return;
            }
            btnStress.Enabled = false;
            lblStress.Text = "Çalışıyor...";
            var candles = _sCandles; var strat = _sStrategy; var set = _sSettings;
            int seg = (int)numSeg.Value, mc = (int)numMc.Value;
            try
            {
                var rows = await Task.Run(() => StressTests.Run(candles, strat, set, seg, mc));
                gridStress.Rows.Clear();
                foreach (var r in rows)
                {
                    int i = gridStress.Rows.Add(r.Group, r.Name, r.Trades, r.ReturnPct.ToString("0.0"),
                        r.MaxDdPct.ToString("0.0"), r.Note);
                    if (r.Name != "Zarar olasılığı")
                        gridStress.Rows[i].Cells[3].Style.ForeColor = r.ReturnPct >= 0 ? Color.DarkGreen : Color.Firebrick;
                }
                var cost = rows.Where(r => r.Group == "Maliyet").ToList();
                var per = rows.Where(r => r.Group == "Dönem").ToList();
                string verdict = $"{_sName}: maliyet x3'te getiri {cost.FirstOrDefault(r => r.Name.EndsWith("x3"))?.ReturnPct:0.0}%; " +
                    $"{per.Count(r => r.ReturnPct > 0)}/{per.Count} dönem kârlı.";
                lblStress.Text = verdict;
            }
            catch (Exception ex) { lblStress.Text = "Hata: " + ex.Message; }
            finally { btnStress.Enabled = true; }
        };
        return tab;
    }
}