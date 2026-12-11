using System.Text.Json;
using StratejiSearche.Core;

using static StratejiSearche.EditorUi;

namespace StratejiSearche;

// ===================================================================== Operand düzenleyici
/// <summary>Bir operand (indikatör / fiyat / sabit) seçmek ve parametrelerini girmek için kutu.</summary>
public class OperandEditor : GroupBox
{
    private readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Left = 12, Top = 26, Width = 270 };
    private readonly ComboBox _output = new() { DropDownStyle = ComboBoxStyle.DropDownList, Left = 12, Top = 60, Width = 270 };
    private readonly Label[] _labels = new Label[3];
    private readonly NumericUpDown[] _nums = new NumericUpDown[3];
    private readonly Label _tfLabel = new() { Left = 12, Top = 197, Width = 120, Height = 23, Text = "Zaman dilimi" };
    private readonly ComboBox _tf = new() { DropDownStyle = ComboBoxStyle.DropDownList, Left = 135, Top = 193, Width = 147 };
    private bool _loading;

    public OperandEditor(string title)
    {
        Text = title;
        Size = new Size(295, 235);

        foreach (var info in IndicatorCatalog.All) _kind.Items.Add(info.Name);
        Controls.Add(_kind);
        Controls.Add(_output);

        for (int i = 0; i < 3; i++)
        {
            _labels[i] = new Label { Left = 12, Top = 98 + i * 33, Width = 120, Height = 23 };
            _nums[i] = new NumericUpDown { Left = 135, Top = 94 + i * 33, Width = 120 };
            Controls.Add(_labels[i]);
            Controls.Add(_nums[i]);
        }

        foreach (var tf in MultiTimeframe.Names) _tf.Items.Add(MultiTimeframe.DisplayName(tf));
        _tf.SelectedIndex = 0;
        Controls.Add(_tfLabel);
        Controls.Add(_tf);
        new ToolTip().SetToolTip(_tf,
            "Göstergeyi daha büyük bir zaman diliminde hesapla (ör. 1s grafikte 4s EMA ile trend filtresi).\n" +
            "Yalnızca kapanmış büyük mumlar kullanılır, ileriye bakılmaz. Grafikten küçük ya da eşit seçilirse grafiğin zaman dilimi kullanılır.");

        _kind.SelectedIndexChanged += (_, _) => { if (!_loading) RefreshFields(null); };
        Value = Operand.Of(IndicatorKind.Price);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Operand Value
    {
        get
        {
            var info = IndicatorCatalog.All[_kind.SelectedIndex];
            var o = new Operand { Kind = info.Kind, Output = Math.Max(0, _output.SelectedIndex) };
            for (int i = 0; i < info.Params.Length; i++) o.SetParam(i, (double)_nums[i].Value);
            if (info.Kind != IndicatorKind.Constant && _tf.SelectedIndex > 0) o.Timeframe = MultiTimeframe.Names[_tf.SelectedIndex];
            return o;
        }
        set
        {
            _loading = true;
            _kind.SelectedIndex = Array.FindIndex(IndicatorCatalog.All, x => x.Kind == value.Kind);
            RefreshFields(value);
            int tfi = Array.IndexOf(MultiTimeframe.Names, value.Timeframe ?? "");
            _tf.SelectedIndex = tfi > 0 ? tfi : 0;
            _loading = false;
        }
    }

    private void RefreshFields(Operand? source)
    {
        var info = IndicatorCatalog.All[_kind.SelectedIndex];

        _output.Items.Clear();
        foreach (var name in info.Outputs) _output.Items.Add(name);
        _output.SelectedIndex = source != null && source.Output >= 0 && source.Output < info.Outputs.Length
            ? source.Output : 0;
        _output.Visible = info.Outputs.Length > 1;
        _tf.Visible = _tfLabel.Visible = info.Kind != IndicatorKind.Constant;

        for (int i = 0; i < 3; i++)
        {
            bool has = i < info.Params.Length;
            _labels[i].Visible = has;
            _nums[i].Visible = has;
            if (!has) continue;

            var p = info.Params[i];
            var n = _nums[i];
            n.DecimalPlaces = p.Integer ? 0 : 4;
            n.Increment = p.Step > 0 ? (decimal)p.Step : p.Integer ? 1 : 0.1m;
            n.Minimum = (decimal)p.Min;
            n.Maximum = (decimal)p.Max;
            double v = source != null ? source.GetParam(i) : p.Default;
            n.Value = Math.Clamp((decimal)v, n.Minimum, n.Maximum);
            _labels[i].Text = p.Name;
        }
    }
}

// ===================================================================== Kural grubu paneli
/// <summary>Bir kural grubunun (ör. Long Giriş) koşul listesini ve VE/VEYA seçimini gösterir.</summary>
public class RuleGroupPanel : Panel
{
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private RuleGroup _group = new();
    private bool _binding;

    public event EventHandler? Changed;

    public RuleGroupPanel(string hint)
    {
        var lblHint = new Label { Text = hint, Dock = DockStyle.Top, Height = 34, Padding = new Padding(2, 6, 2, 0) };
        _mode.Items.Add("Tüm koşullar sağlanmalı (VE)");
        _mode.Items.Add("Koşullardan biri yeterli (VEYA)");
        _mode.SelectedIndex = 0;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(4) };
        var btnAdd = FitButton("Koşul Ekle", 110);
        var btnEdit = FitButton("Düzenle", 110);
        var btnDel = FitButton("Sil", 110);
        buttons.Controls.Add(btnAdd);
        buttons.Controls.Add(btnEdit);
        buttons.Controls.Add(btnDel);

        // Sıra önemli: Fill önce, sonra Bottom, sonra Top'lar
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(_mode);
        Controls.Add(lblHint);

        _mode.SelectedIndexChanged += (_, _) =>
        {
            if (_binding) return;
            _group.MatchAll = _mode.SelectedIndex == 0;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        btnAdd.Click += (_, _) => AddCondition();
        btnEdit.Click += (_, _) => EditCondition();
        _list.DoubleClick += (_, _) => EditCondition();
        btnDel.Click += (_, _) => DeleteCondition();
    }

    public void Bind(RuleGroup group)
    {
        _binding = true;
        _group = group;
        _mode.SelectedIndex = group.MatchAll ? 0 : 1;
        Refill();
        _binding = false;
    }

    private void Refill()
    {
        _list.Items.Clear();
        foreach (var c in _group.Conditions) _list.Items.Add(c.Describe());
    }

    private void AddCondition()
    {
        using var dlg = new ConditionDialog(new Condition());
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        _group.Conditions.Add(dlg.Result);
        Refill();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void EditCondition()
    {
        int i = _list.SelectedIndex;
        if (i < 0) return;
        using var dlg = new ConditionDialog(_group.Conditions[i]);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        _group.Conditions[i] = dlg.Result;
        Refill();
        _list.SelectedIndex = i;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void DeleteCondition()
    {
        int i = _list.SelectedIndex;
        if (i < 0) return;
        _group.Conditions.RemoveAt(i);
        Refill();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

// ===================================================================== Koşul penceresi
public class ConditionDialog : Form
{
    private readonly OperandEditor _left = new("Sol taraf");
    private readonly OperandEditor _right = new("Sağ taraf");
    private readonly ComboBox _op = new() { DropDownStyle = ComboBoxStyle.DropDownList, Left = 312, Top = 95, Width = 220 };
    private readonly NumericUpDown _within = new() { Minimum = 1, Maximum = 500, Left = 480, Top = 272, Width = 80 };
    private readonly NumericUpDown _tol = new()
    {
        Minimum = 0,
        Maximum = 10,
        DecimalPlaces = 3,
        Increment = 0.01m,
        Left = 480,
        Top = 310,
        Width = 80
    };

    public Condition Result { get; private set; }

    public ConditionDialog(Condition c)
    {
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        Text = "Koşul";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(850, 440);
        Result = c;

        _left.Location = new Point(10, 10);
        _right.Location = new Point(545, 10);

        foreach (var (_, text) in IndicatorCatalog.Comparators) _op.Items.Add(text);

        var btnOk = new Button { Text = "Tamam", Left = 640, Top = 390, Width = 90, Height = 34, DialogResult = DialogResult.OK };
        var btnCancel = new Button { Text = "İptal", Left = 745, Top = 390, Width = 90, Height = 34, DialogResult = DialogResult.Cancel };
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        Controls.Add(_left);
        Controls.Add(_right);
        Controls.Add(Lbl("Karşılaştırma", 312, 70));
        Controls.Add(_op);

        Controls.Add(Lbl("Koşul son kaç mum içinde gerçekleşmiş olabilir:", 12, 276));
        Controls.Add(_within);
        Controls.Add(Lbl("Eşitlik toleransı (%):", 12, 314));
        Controls.Add(_tol);

        Controls.Add(new Label
        {
            Text = "1 = sadece son kapanan mum. İki kesişimin aynı mumda olması nadirdir; " +
                   "birden fazla koşulu birleştirirken 2-5 gibi bir değer kullanabilirsin.",
            Left = 12,
            Top = 348,
            Width = 610,
            Height = 60
        });
        Controls.Add(btnOk);
        Controls.Add(btnCancel);

        _left.Value = c.Left;
        _right.Value = c.Right;
        _op.SelectedIndexChanged += (_, _) =>
            _tol.Enabled = IndicatorCatalog.Comparators[Math.Max(0, _op.SelectedIndex)].Op == Comparator.EqualTo;
        _op.SelectedIndex = Array.FindIndex(IndicatorCatalog.Comparators, x => x.Op == c.Op);
        _within.Value = Math.Clamp(c.WithinBars, 1, 500);
        _tol.Value = Math.Clamp((decimal)c.TolerancePct, 0m, 10m);

        btnOk.Click += (_, _) => Result = new Condition
        {
            Left = _left.Value,
            Right = _right.Value,
            Op = IndicatorCatalog.Comparators[Math.Max(0, _op.SelectedIndex)].Op,
            WithinBars = (int)_within.Value,
            TolerancePct = (double)_tol.Value
        };
        Theme.Attach(this);
    }

    private static Label Lbl(string text, int x, int y) => new() { Text = text, Left = x, Top = y, AutoSize = true };
}

// ===================================================================== Strateji Editörü
public class StrategyEditorForm : Form
{
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, DisplayMember = "Name", IntegralHeight = false };
    private readonly TextBox _name = new() { Width = 320 };
    private readonly Panel _right = new() { Dock = DockStyle.Fill };
    private readonly RuleGroupPanel _longEntry, _longExit, _shortEntry, _shortExit;
    private readonly TrailingStopPanel _trailing = new();
    private readonly List<StrategyDefinition> _strategies;
    private StrategyDefinition? _current;
    private string? _loadedName;
    private bool _binding;

    /// <summary>Editör kapanırken seçili olan stratejinin adı.</summary>
    public string? SelectedName { get; private set; }

    public StrategyEditorForm(string? initialName)
    {
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        Text = "Strateji Editörü";
        ClientSize = new Size(1150, 720);
        StartPosition = FormStartPosition.CenterParent;

        StrategyStore.EnsureSamples();
        _strategies = StrategyStore.LoadAll();

        _longEntry = new RuleGroupPanel("Bu kurallar sağlandığında LONG pozisyon açılır.");
        _longExit = new RuleGroupPanel("Bu kurallar sağlandığında LONG pozisyon kapanır. Boş bırakırsan, long pozisyon ancak ters (short giriş) sinyaliyle kapanır.");
        _shortEntry = new RuleGroupPanel("Bu kurallar sağlandığında SHORT pozisyon açılır.");
        _shortExit = new RuleGroupPanel("Bu kurallar sağlandığında SHORT pozisyon kapanır. Boş bırakırsan, short pozisyon ancak ters (long giriş) sinyaliyle kapanır.");

        foreach (var p in new[] { _longEntry, _longExit, _shortEntry, _shortExit })
        {
            p.Dock = DockStyle.Fill;
            p.Changed += (_, _) => { if (_current != null) StrategyStore.Save(_current); };
        }

        // --- Sağ taraf
        var tabs = new TabControl { Dock = DockStyle.Fill };
        AddTab(tabs, "Long Giriş", _longEntry);
        AddTab(tabs, "Long Çıkış", _longExit);
        AddTab(tabs, "Short Giriş", _shortEntry);
        AddTab(tabs, "Short Çıkış", _shortExit);

        var bottomHelp = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 50,
            Padding = new Padding(6, 6, 6, 0),
            Text = "Sabit stop-loss, take-profit, kaldıraç ve komisyon ana ekrandan ayarlanır; iz süren stop stratejiye kaydedilir. Her değişiklik otomatik kaydedilir; " +
                   "strateji adını değiştirdiysen 'Adı Kaydet'e bas."
        };

        var topBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(6, 8, 0, 4) };
        var btnSave = FitButton("Adı Kaydet", 110);
        btnSave.Click += (_, _) => PersistName();
        topBar.Controls.Add(new Label { Text = "Strateji adı:", AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
        topBar.Controls.Add(_name);
        topBar.Controls.Add(btnSave);

        _trailing.Changed += (_, _) => { if (_current != null) StrategyStore.Save(_current); };
        _right.Controls.Add(tabs);
        _right.Controls.Add(_trailing);
        _right.Controls.Add(bottomHelp);
        _right.Controls.Add(topBar);

        // --- Sol taraf
        var left = new Panel { Dock = DockStyle.Left, Width = 270, Padding = new Padding(6) };
        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
        var btnNew = FitButton("Yeni", 70);
        var btnCopy = FitButton("Kopyala", 70);
        var btnDelete = FitButton("Sil", 70);
        leftButtons.Controls.Add(btnNew);
        leftButtons.Controls.Add(btnCopy);
        leftButtons.Controls.Add(btnDelete);
        left.Controls.Add(_list);
        left.Controls.Add(leftButtons);
        left.Controls.Add(new Label { Text = "Stratejiler", Dock = DockStyle.Top, Height = 24 });

        Controls.Add(_right);
        Controls.Add(left);

        btnNew.Click += (_, _) => AddStrategy(new StrategyDefinition { Name = UniqueName("Yeni Strateji") });
        btnCopy.Click += (_, _) => CopyStrategy();
        btnDelete.Click += (_, _) => DeleteStrategy();
        _list.SelectedIndexChanged += (_, _) => { if (!_binding) LoadCurrent(); };

        // --- Liste doldur
        _binding = true;
        foreach (var s in _strategies) _list.Items.Add(s);
        int idx = initialName == null ? -1 : _strategies.FindIndex(s => s.Name == initialName);
        if (_strategies.Count > 0) _list.SelectedIndex = idx >= 0 ? idx : 0;
        _binding = false;
        LoadCurrent();
        Theme.Attach(this);
    }

    private static void AddTab(TabControl tabs, string title, Control content)
    {
        var page = new TabPage(title);
        page.Controls.Add(content);
        tabs.TabPages.Add(page);
    }

    private void LoadCurrent()
    {
        _current = _list.SelectedItem as StrategyDefinition;
        _right.Enabled = _current != null;
        if (_current == null)
        {
            _name.Text = "";
            _loadedName = null;
            return;
        }

        _loadedName = _current.Name;
        _name.Text = _current.Name;
        SelectedName = _current.Name;
        _longEntry.Bind(_current.LongEntry);
        _longExit.Bind(_current.LongExit);
        _shortEntry.Bind(_current.ShortEntry);
        _shortExit.Bind(_current.ShortExit);
        _current.Trailing ??= new TrailingStopConfig();
        _trailing.Bind(_current.Trailing);
    }

    private void PersistName()
    {
        if (_current == null) return;
        string name = _name.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show("Strateji adı boş olamaz.");
            return;
        }
        if (_strategies.Any(s => s != _current && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show("Bu isimde başka bir strateji var.");
            return;
        }

        if (_loadedName != null && _loadedName != name) StrategyStore.Delete(_loadedName);
        _current.Name = name;
        StrategyStore.Save(_current);
        _loadedName = name;
        SelectedName = name;

        _binding = true;
        int i = _list.SelectedIndex;
        _list.Items[i] = _current;     // listede yeni adı göster
        _list.SelectedIndex = i;
        _binding = false;
    }

    private void AddStrategy(StrategyDefinition def)
    {
        _strategies.Add(def);
        StrategyStore.Save(def);
        _list.Items.Add(def);
        _list.SelectedItem = def;      // LoadCurrent tetiklenir
    }

    private void CopyStrategy()
    {
        if (_current == null) return;
        var copy = JsonSerializer.Deserialize<StrategyDefinition>(JsonSerializer.Serialize(_current))!;
        copy.Name = UniqueName(_current.Name + " (kopya)");
        AddStrategy(copy);
    }

    private void DeleteStrategy()
    {
        if (_current == null) return;
        if (MessageBox.Show($"'{_current.Name}' silinsin mi?", "Onay", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        StrategyStore.Delete(_loadedName ?? _current.Name);
        var def = _current;
        int idx = _list.SelectedIndex;
        _strategies.Remove(def);
        _list.Items.Remove(def);       // seçim -1 olur, LoadCurrent tetiklenir
        if (_list.Items.Count > 0) _list.SelectedIndex = Math.Min(idx, _list.Items.Count - 1);
        else SelectedName = null;
    }

    private string UniqueName(string baseName)
    {
        string name = baseName;
        for (int n = 2; _strategies.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++)
            name = $"{baseName} {n}";
        return name;
    }
}
/// <summary>Yazıya göre büyüyen düğme: yüksek DPI ya da büyük yazı tipinde metin kesilmez, düğme kaybolmaz.</summary>
internal static class EditorUi
{
    public static Button FitButton(string text, int minWidth) => new()
    {
        Text = text,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(minWidth, 30),
        Padding = new Padding(6, 2, 6, 2),
        Margin = new Padding(3)
    };
}

/// <summary>Stratejinin iz süren stop ayarı (çıkış koşullarına ek; hangisi önce gelirse).</summary>
public class TrailingStopPanel : FlowLayoutPanel
{
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly NumericUpDown _value = new() { Minimum = 0.1m, Maximum = 50, DecimalPlaces = 2, Increment = 0.5m, Width = 70 };
    private readonly Label _valueLabel = new() { AutoSize = true, Margin = new Padding(8, 7, 3, 0) };
    private readonly Label _atrLabel = new() { AutoSize = true, Margin = new Padding(8, 7, 3, 0), Text = "ATR periyodu:" };
    private readonly NumericUpDown _atr = new() { Minimum = 1, Maximum = 500, Value = 14, Width = 60 };
    private readonly CheckBox _long = new() { Text = "Long", AutoSize = true, Margin = new Padding(10, 6, 3, 0) };
    private readonly CheckBox _short = new() { Text = "Short", AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
    private TrailingStopConfig? _cfg;
    private bool _binding;

    public event EventHandler? Changed;

    public TrailingStopPanel()
    {
        Dock = DockStyle.Bottom;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = true;
        Padding = new Padding(4, 6, 4, 2);
        _mode.Items.AddRange(new object[] { "Yok", "Yüzde (%)", "ATR × çarpan" });
        var title = new Label { Text = "Çıkış — iz süren stop:", AutoSize = true, Margin = new Padding(3, 7, 6, 0), Font = new Font(Font, FontStyle.Bold) };
        Controls.AddRange(new Control[] { title, _mode, _valueLabel, _value, _atrLabel, _atr, _long, _short });
        var tip = new ToolTip();
        tip.SetToolTip(_mode,
            "Pozisyon açıldıktan sonra stop, görülen en iyi fiyatın (long'da en yüksek, short'ta en düşük) belirli mesafe gerisinde durur " +
            "ve yalnızca kâr yönünde ilerler. Fiyat stopa değince pozisyon kapanır. Çıkış koşullarıyla birlikte çalışır: hangisi önce gelirse.");

        _mode.SelectedIndexChanged += (_, _) => { UpdateVisibility(); Push(); };
        _value.ValueChanged += (_, _) => Push();
        _atr.ValueChanged += (_, _) => Push();
        _long.CheckedChanged += (_, _) => Push();
        _short.CheckedChanged += (_, _) => Push();
        _mode.SelectedIndex = 0;
    }

    public void Bind(TrailingStopConfig cfg)
    {
        _binding = true;
        _cfg = cfg;
        _mode.SelectedIndex = (int)cfg.Mode;
        _value.Value = Math.Clamp((decimal)cfg.Value, _value.Minimum, _value.Maximum);
        _atr.Value = Math.Clamp(cfg.AtrPeriod, 1, 500);
        _long.Checked = cfg.ForLong;
        _short.Checked = cfg.ForShort;
        UpdateVisibility();
        _binding = false;
    }

    private void UpdateVisibility()
    {
        var m = (TrailingMode)Math.Max(0, _mode.SelectedIndex);
        bool on = m != TrailingMode.None;
        _value.Visible = _valueLabel.Visible = _long.Visible = _short.Visible = on;
        _atr.Visible = _atrLabel.Visible = m == TrailingMode.Atr;
        _valueLabel.Text = m == TrailingMode.Atr ? "Çarpan:" : "Mesafe %:";
    }

    private void Push()
    {
        if (_binding || _cfg == null) return;
        _cfg.Mode = (TrailingMode)Math.Max(0, _mode.SelectedIndex);
        _cfg.Value = (double)_value.Value;
        _cfg.AtrPeriod = (int)_atr.Value;
        _cfg.ForLong = _long.Checked;
        _cfg.ForShort = _short.Checked;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
