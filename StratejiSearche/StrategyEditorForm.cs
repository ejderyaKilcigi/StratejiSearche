using System.Text.Json;
using StratejiSearche.Core;

using static StratejiSearche.EditorUi;

namespace StratejiSearche;

// ===================================================================== Operand düzenleyici
/// <summary>Bir operand (indikatör / fiyat / sabit) seçmek ve parametrelerini girmek için kutu.</summary>
public class OperandEditor : GroupBox
{
    private readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 20 };
    private readonly ComboBox _output = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    /// <summary>En fazla parametre sayısı (PMax, TOTT, SOTT: 4).</summary>
    public const int MaxParams = 4;
    private readonly Label[] _labels = new Label[MaxParams];
    private readonly NumericUpDown[] _nums = new NumericUpDown[MaxParams];
    /// <summary>Seçim parametreleri (ör. MA tipi) için sayı kutusunun yerinde gösterilen liste.</summary>
    private readonly ComboBox[] _choices = new ComboBox[MaxParams];
    private readonly Label _tfLabel = new() { Text = "Zaman dilimi" };
    private readonly ComboBox _tf = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private bool _loading;

    /// <summary>Listedeki seçenekler: yerleşik göstergeler ve kullanıcının Pine Script göstergeleri.</summary>
    private readonly List<(IndicatorKind Kind, string? Script)> _entries = new();

    /// <summary>Gösterge türü (ya da Pine göstergesi) değiştiğinde.</summary>
    public event EventHandler? KindChanged;

    /// <summary>Pine göstergeleri listede bu önekle gösterilir.</summary>
    public const string PinePrefix = "Pine: ";

    /// <summary>
    /// Kutular yazı boyutuna göre yerleşir (tablo düzeni): yüksek DPI ya da büyük yazıda kesilmez. Satır sayısı sabittir;
    /// gösterge değişince kutu boyu değişmez, kullanılmayan parametre satırı boş kalır.
    /// </summary>
    public OperandEditor(string title)
    {
        Text = title;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(6, 4, 6, 6);

        var tbl = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(2)
        };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        FillKinds(null);
        // uzun Pine adları kutuyu büyütüp pencereyi kaydırmasın: liste açılınca tam genişlikte görünür
        _kind.Width = Math.Clamp(WidestItem(_kind), S(270), S(340));
        _output.Width = _kind.Width;
        tbl.Controls.Add(_kind, 0, 0);
        tbl.SetColumnSpan(_kind, 2);
        var outCell = Holder(_output);
        tbl.Controls.Add(outCell, 0, 1);
        tbl.SetColumnSpan(outCell, 2);

        for (int i = 0; i < MaxParams; i++)
        {
            _labels[i] = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 3, 8, 3), MinimumSize = new Size(S(110), 0) };
            _nums[i] = new NumericUpDown { Width = S(120), Margin = new Padding(0) };
            _choices[i] = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(147), Visible = false, Margin = new Padding(0) };
            // sayı kutusu ile seçim listesi aynı hücrede; hücre ikisi gizliyken de yüksekliğini korur
            var cell = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(3),
                MinimumSize = new Size(0, Math.Max(_nums[i].PreferredSize.Height, _choices[i].PreferredSize.Height))
            };
            cell.Controls.Add(_nums[i]);
            cell.Controls.Add(_choices[i]);
            tbl.Controls.Add(_labels[i], 0, 2 + i);
            tbl.Controls.Add(cell, 1, 2 + i);
        }

        foreach (var tf in MultiTimeframe.Names) _tf.Items.Add(MultiTimeframe.DisplayName(tf));
        _tf.SelectedIndex = 0;
        _tf.Width = Math.Max(S(147), WidestItem(_tf));
        _tfLabel.AutoSize = true;
        _tfLabel.Anchor = AnchorStyles.Left;
        _tfLabel.Margin = new Padding(3, 3, 8, 3);
        tbl.Controls.Add(_tfLabel, 0, 2 + MaxParams);
        tbl.Controls.Add(Holder(_tf), 1, 2 + MaxParams);
        Controls.Add(tbl);
        new ToolTip().SetToolTip(_tf,
            "Göstergeyi daha büyük bir zaman diliminde hesapla (ör. 1s grafikte 4s EMA ile trend filtresi).\n" +
            "Yalnızca kapanmış büyük mumlar kullanılır, ileriye bakılmaz. Grafikten küçük ya da eşit seçilirse grafiğin zaman dilimi kullanılır.");

        _kind.SelectedIndexChanged += (_, _) =>
        {
            if (!_loading) RefreshFields(null);
            KindChanged?.Invoke(this, EventArgs.Empty);
        };
        Value = Operand.Of(IndicatorKind.Price);
    }

    /// <summary>Seçenek listesini kurar. <paramref name="keep"/> listede yoksa (silinmiş Pine göstergesi) yine de eklenir.</summary>
    private void FillKinds(Operand? keep)
    {
        _entries.Clear();
        _kind.Items.Clear();
        foreach (var info in IndicatorCatalog.All)
        {
            _entries.Add((info.Kind, null));
            _kind.Items.Add(info.Name);
        }
        var names = PineLibrary.Names();
        if (keep is { Kind: IndicatorKind.Pine, Script: not null } && !names.Contains(keep.Script, StringComparer.OrdinalIgnoreCase))
            names.Add(keep.Script);
        foreach (var n in names)
        {
            _entries.Add((IndicatorKind.Pine, n));
            _kind.Items.Add(PinePrefix + n + (PineLibrary.Get(n) == null ? " (bulunamadı)" : ""));
        }
        _kind.DropDownWidth = Math.Max(_kind.Width, WidestItem(_kind));
    }

    /// <summary>Pine göstergeleri eklendi/silindi: listeyi yeniler, seçili değeri korur.</summary>
    public void ReloadKinds()
    {
        var v = Value;
        _loading = true;
        FillKinds(v);
        _loading = false;
        Value = v;
        KindChanged?.Invoke(this, EventArgs.Empty);
    }

    private int IndexOf(Operand o)
    {
        if (o.Kind == IndicatorKind.Pine)
            return _entries.FindIndex(e => e.Kind == IndicatorKind.Pine && string.Equals(e.Script, o.Script, StringComparison.OrdinalIgnoreCase));
        return _entries.FindIndex(e => e.Kind == o.Kind);
    }

    private Operand CurrentBase()
    {
        var e = _entries[Math.Max(0, _kind.SelectedIndex)];
        return new Operand { Kind = e.Kind, Script = e.Script };
    }

    /// <summary>Kontrol gizlendiğinde de yüksekliğini koruyan hücre (kutu boyu ve satırların yeri değişmez).</summary>
    private static FlowLayoutPanel Holder(Control c)
    {
        c.Margin = new Padding(0);
        var p = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(3),
            MinimumSize = new Size(0, c.PreferredSize.Height)
        };
        p.Controls.Add(c);
        return p;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Operand Value
    {
        get
        {
            var o = CurrentBase();
            var info = IndicatorCatalog.For(o);
            o.Output = Math.Max(0, _output.SelectedIndex);
            for (int i = 0; i < info.Params.Length && i < MaxParams; i++)
                o.SetParam(i, info.Params[i].Choices != null ? Math.Max(0, _choices[i].SelectedIndex) : (double)_nums[i].Value);
            if (info.Kind != IndicatorKind.Constant && _tf.SelectedIndex > 0) o.Timeframe = MultiTimeframe.Names[_tf.SelectedIndex];
            return o;
        }
        set
        {
            _loading = true;
            if (IndexOf(value) < 0) FillKinds(value);
            _kind.SelectedIndex = Math.Max(0, IndexOf(value));
            RefreshFields(value);
            int tfi = Array.IndexOf(MultiTimeframe.Names, value.Timeframe ?? "");
            _tf.SelectedIndex = tfi > 0 ? tfi : 0;
            _loading = false;
        }
    }

    private void RefreshFields(Operand? source)
    {
        var info = IndicatorCatalog.For(CurrentBase());

        _output.Items.Clear();
        foreach (var name in info.Outputs) _output.Items.Add(name);
        _output.DropDownWidth = Math.Max(_output.Width, WidestItem(_output));
        _output.SelectedIndex = source != null && source.Output >= 0 && source.Output < info.Outputs.Length
            ? source.Output : 0;
        // gizlenen kutunun hücresi yerini korur: kutu boyu ve diğer satırların yeri değişmez
        _output.Visible = info.Outputs.Length > 1;
        _tf.Visible = _tfLabel.Visible = info.Kind != IndicatorKind.Constant;

        for (int i = 0; i < MaxParams; i++)
        {
            bool has = i < info.Params.Length;
            var p = has ? info.Params[i] : null;
            _labels[i].Text = has ? p!.Name : "";
            // önce gizle, sonra göster: ikisi bir an bile birlikte görünürse hücre genişler ve pencere kayar
            bool num = has && p!.Choices == null, choice = has && p!.Choices != null;
            if (!num) _nums[i].Visible = false;
            if (!choice) _choices[i].Visible = false;
            if (num) _nums[i].Visible = true;
            if (choice) _choices[i].Visible = true;
            if (!has) continue;
            _labels[i].Text = p!.Name;

            if (p.Choices != null)
            {
                var cb = _choices[i];
                cb.Items.Clear();
                foreach (var ch in p.Choices) cb.Items.Add(ch);
                int sel = (int)Math.Round(source != null ? source.GetParam(i) : p.Default);
                cb.SelectedIndex = Math.Clamp(sel, 0, p.Choices.Length - 1);
                continue;
            }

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
/// <summary>
/// Bir kural grubunu (ör. Long Giriş) ağaç olarak gösterir: koşullar ve iç içe VE/VEYA alt grupları.
/// Seçili grup (ya da seçili koşulun grubu) yeni koşul ve alt grubun ekleneceği yerdir.
/// </summary>
public class RuleGroupPanel : Panel
{
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, FullRowSelect = true, ShowNodeToolTips = true };
    private readonly Label _hint;
    private RuleGroup _group = new();
    private bool _binding;

    public event EventHandler? Changed;

    /// <summary>Panelin üstündeki açıklama (dal değişince güncellenebilir).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Hint { get => _hint.Text; set => _hint.Text = value; }

    public RuleGroupPanel(string hint)
    {
        _hint = new WrapLabel { Text = hint, Padding = new Padding(2, 6, 2, 4) };
        _mode.Items.Add("Tüm koşullar sağlanmalı (VE)");
        _mode.Items.Add("Koşullardan biri yeterli (VEYA)");
        _mode.SelectedIndex = 0;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(4) };
        var btnAdd = FitButton("Koşul Ekle", 100);
        var btnGroup = FitButton("Alt Grup Ekle", 110);
        var btnEdit = FitButton("Düzenle", 90);
        var btnDel = FitButton("Sil", 70);
        var btnUp = FitButton("▲", 40);
        var btnDown = FitButton("▼", 40);
        buttons.Controls.AddRange(new Control[] { btnAdd, btnGroup, btnEdit, btnDel, btnUp, btnDown });

        var tip = new ToolTip();
        tip.SetToolTip(btnGroup,
            "Seçili gruba (ya da seçili koşulun grubuna) iç içe bir VE / VEYA grubu ekler.\n" +
            "Ör. 'RSI < 30 VE (MACD keser VEYA Fiyat > EMA 200)' için ana grup VE, alt grup VEYA olur.\n" +
            "Grubu 'DEĞİL' yaparsan sonucu tersine çevrilir.");
        tip.SetToolTip(btnAdd, "Koşul, ağaçta seçili gruba eklenir. Hiçbir şey seçili değilse ana gruba eklenir.");

        // Sıra önemli: Fill önce, sonra Bottom, sonra Top'lar
        Controls.Add(_tree);
        Controls.Add(buttons);
        Controls.Add(_mode);
        Controls.Add(_hint);

        _mode.SelectedIndexChanged += (_, _) =>
        {
            if (_binding) return;
            _group.MatchAll = _mode.SelectedIndex == 0;
            Refill(_tree.SelectedNode?.Tag);
            Changed?.Invoke(this, EventArgs.Empty);
        };
        btnAdd.Click += (_, _) => AddCondition();
        btnGroup.Click += (_, _) => AddGroup();
        btnEdit.Click += (_, _) => EditSelected();
        _tree.NodeMouseDoubleClick += (_, e) => { _tree.SelectedNode = e.Node; EditSelected(); };
        btnDel.Click += (_, _) => DeleteSelected();
        btnUp.Click += (_, _) => MoveSelected(-1);
        btnDown.Click += (_, _) => MoveSelected(1);
        _tree.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) DeleteSelected(); };
    }

    public void Bind(RuleGroup group)
    {
        _binding = true;
        _group = group;
        _group.Conditions ??= new();
        _group.Groups ??= new();
        _mode.SelectedIndex = group.MatchAll ? 0 : 1;
        Refill(null);
        _binding = false;
    }

    public static string GroupTitle(RuleGroup g)
    {
        string t = g.MatchAll ? "VE grubu: tümü sağlanmalı" : "VEYA grubu: biri yeterli";
        return g.Negate ? "DEĞİL — " + t : t;
    }

    private void Refill(object? select)
    {
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        AddNodes(_tree.Nodes, _group);
        _tree.ExpandAll();
        _tree.EndUpdate();
        if (select != null)
        {
            var node = Find(_tree.Nodes, select);
            if (node != null) _tree.SelectedNode = node;
        }
    }

    private static void AddNodes(TreeNodeCollection nodes, RuleGroup g)
    {
        string join = g.MatchAll ? "VE" : "VEYA";
        bool first = true;
        foreach (var c in g.Conditions)
        {
            nodes.Add(new TreeNode((first ? "" : join + "  ") + c.Describe()) { Tag = c, ToolTipText = c.Describe() });
            first = false;
        }
        foreach (var sub in g.Groups ??= new())
        {
            var node = new TreeNode((first ? "" : join + "  ") + "(" + GroupTitle(sub) + ")") { Tag = sub, ToolTipText = sub.Describe() };
            first = false;
            sub.Conditions ??= new();
            AddNodes(node.Nodes, sub);
            if (sub.IsEmpty) node.Nodes.Add(new TreeNode("(boş grup — koşul ekle; boş grup yok sayılır)") { ForeColor = Color.Gray });
            nodes.Add(node);
        }
    }

    private static TreeNode? Find(TreeNodeCollection nodes, object tag)
    {
        foreach (TreeNode n in nodes)
        {
            if (ReferenceEquals(n.Tag, tag)) return n;
            var r = Find(n.Nodes, tag);
            if (r != null) return r;
        }
        return null;
    }

    /// <summary>Düğümün içinde bulunduğu grup (kök düğümler için ana grup).</summary>
    private RuleGroup ParentGroupOf(TreeNode node) => node.Parent?.Tag as RuleGroup ?? _group;

    /// <summary>Yeni öğenin ekleneceği grup: seçili grup, seçili koşulun grubu ya da ana grup.</summary>
    private RuleGroup TargetGroup()
    {
        var n = _tree.SelectedNode;
        if (n == null) return _group;
        if (n.Tag is RuleGroup g) return g;
        if (n.Tag is Condition) return ParentGroupOf(n);
        return n.Parent?.Tag as RuleGroup ?? _group;   // "boş grup" bilgi satırı
    }

    private void AddCondition()
    {
        var target = TargetGroup();
        using var dlg = new ConditionDialog(new Condition());
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        target.Conditions.Add(dlg.Result);
        Refill(dlg.Result);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void AddGroup()
    {
        var target = TargetGroup();
        // Varsayılan olarak üst grubun tersi: VE içinde VEYA, VEYA içinde VE en sık ihtiyaç duyulan yapıdır
        var g = new RuleGroup { MatchAll = !target.MatchAll };
        using var dlg = new GroupDialog(g);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        (target.Groups ??= new()).Add(g);
        Refill(g);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void EditSelected()
    {
        var n = _tree.SelectedNode;
        if (n == null) return;
        if (n.Tag is Condition c)
        {
            var parent = ParentGroupOf(n);
            int i = parent.Conditions.IndexOf(c);
            if (i < 0) return;
            using var dlg = new ConditionDialog(c);
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            parent.Conditions[i] = dlg.Result;
            Refill(dlg.Result);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        else if (n.Tag is RuleGroup g)
        {
            using var dlg = new GroupDialog(g);
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            Refill(g);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void DeleteSelected()
    {
        var n = _tree.SelectedNode;
        if (n == null) return;
        var parent = ParentGroupOf(n);
        if (n.Tag is Condition c) parent.Conditions.Remove(c);
        else if (n.Tag is RuleGroup g)
        {
            if (!g.IsEmpty && MessageBox.Show(FindForm(), "Alt grup ve içindeki tüm koşullar silinsin mi?", "Onay",
                    MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            parent.Groups.Remove(g);
        }
        else return;
        Refill(null);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void MoveSelected(int delta)
    {
        var n = _tree.SelectedNode;
        if (n == null) return;
        var parent = ParentGroupOf(n);
        bool moved = n.Tag switch
        {
            Condition c => Swap(parent.Conditions, c, delta),
            RuleGroup g => Swap(parent.Groups, g, delta),
            _ => false
        };
        if (!moved) return;
        Refill(n.Tag);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool Swap<T>(List<T> list, T item, int delta)
    {
        int i = list.IndexOf(item), j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return false;
        (list[i], list[j]) = (list[j], list[i]);
        return true;
    }
}

// ===================================================================== Grup penceresi
/// <summary>Alt grubun VE/VEYA kuralını ve DEĞİL seçeneğini düzenler.</summary>
public class GroupDialog : Form
{
    public GroupDialog(RuleGroup g)
    {
        AutoScaleMode = AutoScaleMode.None;   // ölçüler yazı boyutundan hesaplanır
        Text = "Koşul grubu";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(8);

        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        mode.Items.Add("Tüm koşullar sağlanmalı (VE)");
        mode.Items.Add("Koşullardan biri yeterli (VEYA)");
        mode.SelectedIndex = g.MatchAll ? 0 : 1;
        mode.Width = Math.Max(S(430), WidestItem(mode));
        var negate = new CheckBox { Text = "DEĞİL: grubun sonucunu tersine çevir", AutoSize = true, Checked = g.Negate, Margin = new Padding(3, 8, 3, 3) };
        var info = new Label
        {
            Text = "Ör. 'DEĞİL (Fiyat > EMA 200 VE RSI > 70)' bu iki koşul birlikte sağlanmadığında doğrudur.",
            AutoSize = true, MaximumSize = new Size(mode.Width, 0), Margin = new Padding(3, 6, 3, 3)
        };
        var (btnOk, btnCancel, buttons) = DialogButtons();
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        var root = Column();
        root.Location = new Point(Padding.Left, Padding.Top);
        root.Controls.Add(new Label { Text = "Grup kuralı", AutoSize = true });
        root.Controls.Add(mode);
        root.Controls.Add(negate);
        root.Controls.Add(info);
        root.Controls.Add(buttons);
        Controls.Add(root);

        btnOk.Click += (_, _) =>
        {
            g.MatchAll = mode.SelectedIndex == 0;
            g.Negate = negate.Checked;
        };
        Theme.Attach(this);
    }
}

// ===================================================================== Koşul penceresi
public class ConditionDialog : Form
{
    private readonly OperandEditor _left = new("Sol taraf");
    private readonly OperandEditor _right = new("Sağ taraf");
    private readonly ComboBox _op = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _within = new() { Minimum = 1, Maximum = 500 };
    private readonly NumericUpDown _tol = new()
    {
        Minimum = 0,
        Maximum = 10,
        DecimalPlaces = 3,
        Increment = 0.01m
    };

    public Condition Result { get; private set; }

    public ConditionDialog(Condition c)
    {
        AutoScaleMode = AutoScaleMode.None;   // ölçüler yazı boyutundan hesaplanır
        Text = "Koşul";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(8);
        Result = c;

        foreach (var (_, text) in IndicatorCatalog.Comparators) _op.Items.Add(text);
        _op.Width = Math.Max(S(220), WidestItem(_op));
        _within.Width = S(80);
        _tol.Width = S(80);

        // üst sıra: sol operand | karşılaştırma | sağ operand
        var top = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
        for (int i = 0; i < 3; i++) top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var mid = Column();
        mid.Margin = new Padding(10, S(60), 10, 3);
        mid.Controls.Add(new Label { Text = "Karşılaştırma", AutoSize = true });
        mid.Controls.Add(_op);
        _left.Anchor = _right.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        top.Controls.Add(_left, 0, 0);
        top.Controls.Add(mid, 1, 0);
        top.Controls.Add(_right, 2, 0);

        var opts = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = new Padding(0, 8, 0, 0) };
        opts.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        opts.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        opts.Controls.Add(new Label { Text = "Koşul son kaç mum içinde gerçekleşmiş olabilir:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        opts.Controls.Add(_within, 1, 0);
        opts.Controls.Add(new Label { Text = "Eşitlik toleransı (%):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        opts.Controls.Add(_tol, 1, 1);

        var info = new Label
        {
            Text = "1 = sadece son kapanan mum. İki kesişimin aynı mumda olması nadirdir; " +
                   "birden fazla koşulu birleştirirken 2-5 gibi bir değer kullanabilirsin.",
            AutoSize = true,
            MaximumSize = new Size(S(610), 0),
            Margin = new Padding(3, 6, 3, 3)
        };
        var (btnOk, btnCancel, buttons) = DialogButtons();
        AcceptButton = btnOk;
        CancelButton = btnCancel;
        var btnPine = FitButton("Pine Script göstergeleri...", 150);
        btnPine.Margin = new Padding(3, 3, 24, 3);
        new ToolTip().SetToolTip(btnPine, "TradingView Pine Script kodundan gösterge ekleyin; kaydedince listede \"Pine: ad\" olarak çıkar.");
        btnPine.Click += (_, _) =>
        {
            using (var pe = new PineEditorForm()) pe.ShowDialog(this);
            _left.ReloadKinds();
            _right.ReloadKinds();
        };
        buttons.Controls.Add(btnPine);   // sağdan sola dizilir: Tamam / İptal'in solunda

        var root = Column();
        root.Location = new Point(Padding.Left, Padding.Top);
        root.Controls.Add(top);
        root.Controls.Add(opts);
        root.Controls.Add(info);
        root.Controls.Add(buttons);
        Controls.Add(root);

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
}

// ===================================================================== Strateji Editörü
public class StrategyEditorForm : Form
{
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, DisplayMember = "Name", IntegralHeight = false };
    private readonly TextBox _name = new() { Width = S(320) };
    private readonly Panel _right = new() { Dock = DockStyle.Fill };
    private readonly RuleGroupPanel _longEntry, _longExit, _shortEntry, _shortExit;
    private readonly RuleGroupPanel _when;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _whenPage = new("EĞER Koşulu");
    private readonly ListBox _branchList = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox _branchName = new() { Width = S(220) };
    private readonly CheckBox _closeOnChange = new() { Text = "Dal değişince açık pozisyonu kapat", AutoSize = true, Margin = new Padding(14, 9, 3, 0) };
    private readonly Button _btnBranchDel, _btnBranchUp, _btnBranchDown;
    /// <summary>Düzenlenen dal: 0..n-1 = EĞER / DEĞİLSE EĞER dalı, -1 = ana kurallar (DEĞİLSE).</summary>
    private int _branchIndex = -1;
    private readonly string[] _baseHints;
    private readonly TrailingStopPanel _trailing = new();
    private readonly List<StrategyDefinition> _strategies;
    private StrategyDefinition? _current;
    private string? _loadedName;
    private bool _binding;

    /// <summary>Editör kapanırken seçili olan stratejinin adı.</summary>
    public string? SelectedName { get; private set; }

    public StrategyEditorForm(string? initialName)
    {
        AutoScaleMode = AutoScaleMode.None;   // ölçüler yazı boyutundan hesaplanır (yüksek DPI / büyük yazı)
        Text = "Strateji Editörü";
        var work = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1600, 1000);
        ClientSize = new Size(Math.Min(S(1150), work.Width - 40), Math.Min(S(820), work.Height - 60));
        MinimumSize = new Size(Math.Min(S(800), work.Width), Math.Min(S(560), work.Height));
        StartPosition = FormStartPosition.CenterParent;

        StrategyStore.EnsureSamples();
        _strategies = StrategyStore.LoadAll();

        _longEntry = new RuleGroupPanel("Bu kurallar sağlandığında LONG pozisyon açılır.");
        _longExit = new RuleGroupPanel("Bu kurallar sağlandığında LONG pozisyon kapanır. Boş bırakırsan, long pozisyon ancak ters (short giriş) sinyaliyle kapanır.");
        _shortEntry = new RuleGroupPanel("Bu kurallar sağlandığında SHORT pozisyon açılır.");
        _shortExit = new RuleGroupPanel("Bu kurallar sağlandığında SHORT pozisyon kapanır. Boş bırakırsan, short pozisyon ancak ters (long giriş) sinyaliyle kapanır.");

        _when = new RuleGroupPanel("EĞER bu koşul sağlanıyorsa bu dalın Long/Short kuralları kullanılır; sağlanmıyorsa sıradaki dal denenir.");
        _baseHints = new[] { _longEntry.Hint, _longExit.Hint, _shortEntry.Hint, _shortExit.Hint };

        foreach (var p in new[] { _longEntry, _longExit, _shortEntry, _shortExit })
        {
            p.Dock = DockStyle.Fill;
            p.Changed += (_, _) => { if (_current != null) StrategyStore.Save(_current); };
        }
        _when.Dock = DockStyle.Fill;
        _when.Changed += (_, _) =>
        {
            if (_current == null) return;
            StrategyStore.Save(_current);
            RefreshBranchList();
        };
        _whenPage.Controls.Add(_when);

        // --- Sağ taraf
        var tabs = _tabs;
        AddTab(tabs, "Long Giriş", _longEntry);
        AddTab(tabs, "Long Çıkış", _longExit);
        AddTab(tabs, "Short Giriş", _shortEntry);
        AddTab(tabs, "Short Çıkış", _shortExit);

        // --- Koşul dalları (EĞER / DEĞİLSE EĞER / DEĞİLSE)
        var branchBar = new Panel { Dock = DockStyle.Top, Padding = new Padding(6, 2, 6, 4) };
        var branchTitle = new WrapLabel
        {
            Text = "Koşul dalları (EĞER / DEĞİLSE EĞER / DEĞİLSE) — her mumda yukarıdan aşağı denenir, koşulu sağlanan ilk dalın kuralları kullanılır:"
        };
        var branchButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
        var btnBranchAdd = FitButton("EĞER Dalı Ekle", 120);
        _btnBranchDel = FitButton("Dalı Sil", 80);
        _btnBranchUp = FitButton("▲", 40);
        _btnBranchDown = FitButton("▼", 40);
        branchButtons.Controls.Add(btnBranchAdd);
        branchButtons.Controls.Add(_btnBranchDel);
        branchButtons.Controls.Add(_btnBranchUp);
        branchButtons.Controls.Add(_btnBranchDown);
        branchButtons.Controls.Add(new Label { Text = "Dal adı:", AutoSize = true, Margin = new Padding(12, 9, 3, 0) });
        _branchName.Margin = new Padding(3, 6, 3, 0);
        branchButtons.Controls.Add(_branchName);
        branchButtons.Controls.Add(_closeOnChange);
        new ToolTip().SetToolTip(_closeOnChange,
            "Açık: geçerli dal değiştiğinde (ör. trend dalından DEĞİLSE'ye geçince) pozisyon o mumda kapanır,\n" +
            "aynı mumda yeni işlem açılmaz; sonraki mumdan itibaren yeni dalın giriş kuralları çalışır.\n" +
            "Kapalı: pozisyon açık kalır ve o an geçerli dalın çıkış kurallarıyla (ya da iz süren stopla) kapanır.");
        _closeOnChange.CheckedChanged += (_, _) =>
        {
            if (_binding || _current == null) return;
            _current.CloseOnBranchChange = _closeOnChange.Checked;
            StrategyStore.Save(_current);
        };
        branchBar.Controls.Add(_branchList);
        branchBar.Controls.Add(branchButtons);
        branchBar.Controls.Add(branchTitle);
        void FitBranchBar()
        {
            int h = branchTitle.Height + branchButtons.Height + _branchList.ItemHeight * 4 + 8 + branchBar.Padding.Vertical;
            if (branchBar.Height != h) branchBar.Height = h;
        }
        branchTitle.SizeChanged += (_, _) => FitBranchBar();
        branchButtons.SizeChanged += (_, _) => FitBranchBar();
        Load += (_, _) => FitBranchBar();
        new ToolTip().SetToolTip(btnBranchAdd,
            "Koşullu bir dal ekler: EĞER [koşul] sağlanıyorsa bu dalın giriş/çıkış kuralları kullanılır.\n" +
            "Ör. EĞER ADX > 25 (trend) → EMA kesişimi; DEĞİLSE (yatay piyasa) → RSI ortalamaya dönüş.\n" +
            "Hiçbir dalın koşulu sağlanmazsa en alttaki DEĞİLSE (ana kurallar) kullanılır.");

        btnBranchAdd.Click += (_, _) => AddBranch();
        _btnBranchDel.Click += (_, _) => DeleteBranch();
        _btnBranchUp.Click += (_, _) => MoveBranch(-1);
        _btnBranchDown.Click += (_, _) => MoveBranch(1);
        _branchList.SelectedIndexChanged += (_, _) => { if (!_binding) SelectBranch(_branchList.SelectedIndex); };
        _branchName.TextChanged += (_, _) =>
        {
            if (_binding || _current == null || _branchIndex < 0) return;
            _current.Branches[_branchIndex].Name = _branchName.Text;
            StrategyStore.Save(_current);
            RefreshBranchList();
        };

        var bottomHelp = new WrapLabel
        {
            Dock = DockStyle.Bottom,
            Padding = new Padding(6, 6, 6, 6),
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
        _right.Controls.Add(branchBar);
        _right.Controls.Add(topBar);

        // --- Sol taraf
        var left = new Panel { Dock = DockStyle.Left, Width = S(270), Padding = new Padding(6) };
        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
        var btnNew = FitButton("Yeni", 70);
        var btnCopy = FitButton("Kopyala", 70);
        var btnDelete = FitButton("Sil", 70);
        leftButtons.Controls.Add(btnNew);
        leftButtons.Controls.Add(btnCopy);
        leftButtons.Controls.Add(btnDelete);
        left.Controls.Add(_list);
        left.Controls.Add(leftButtons);
        left.Controls.Add(new WrapLabel { Text = "Stratejiler", Padding = new Padding(0, 0, 0, 4) });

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
        _current.Branches ??= new List<StrategyBranch>();
        bool wasBinding = _binding;
        _binding = true;
        _closeOnChange.Checked = _current.CloseOnBranchChange;
        _binding = wasBinding;
        _current.Trailing ??= new TrailingStopConfig();
        _trailing.Bind(_current.Trailing);
        RefreshBranchList();
        SelectBranch(-1);
    }

    // ----------------------------------------------------------------- koşul dalları

    private void RefreshBranchList()
    {
        if (_current == null) return;
        bool was = _binding;
        _binding = true;
        var br = _current.Branches;
        var items = new List<string>();
        for (int i = 0; i < br.Count; i++)
        {
            string kw = i == 0 ? "EĞER" : "DEĞİLSE EĞER";
            string name = string.IsNullOrWhiteSpace(br[i].Name) ? $"Dal {i + 1}" : br[i].Name;
            string cond = br[i].When == null || br[i].When.IsEmpty ? "(koşul yok — bu dal hiç çalışmaz)" : br[i].When.Describe();
            items.Add($"{kw}  {cond}   →  {name}");
        }
        items.Add(br.Count == 0
            ? "Ana kurallar (her zaman geçerli). Koşula bağlı farklı kurallar için 'EĞER Dalı Ekle'."
            : "DEĞİLSE  (hiçbir dal sağlanmazsa)   →  ana kurallar");

        // Yalnızca değişen satırları güncelle: liste titremesin, seçim kaybolmasın
        if (_branchList.Items.Count != items.Count)
        {
            _branchList.Items.Clear();
            foreach (var t in items) _branchList.Items.Add(t);
        }
        else
            for (int i = 0; i < items.Count; i++)
                if ((string)_branchList.Items[i] != items[i]) _branchList.Items[i] = items[i];

        _branchList.SelectedIndex = _branchIndex >= 0 && _branchIndex < br.Count ? _branchIndex : items.Count - 1;
        _binding = was;
    }

    /// <summary>Listede index. satırı seçer (son satır = ana kurallar) ve kural panellerini o dala bağlar.</summary>
    private void SelectBranch(int listIndex)
    {
        if (_current == null) return;
        var br = _current.Branches;
        _branchIndex = listIndex >= 0 && listIndex < br.Count ? listIndex : -1;

        bool was = _binding;
        _binding = true;
        if (_branchIndex >= 0)
        {
            var b = br[_branchIndex];
            b.When ??= new RuleGroup();
            b.LongEntry ??= new RuleGroup();
            b.LongExit ??= new RuleGroup();
            b.ShortEntry ??= new RuleGroup();
            b.ShortExit ??= new RuleGroup();
            _when.Bind(b.When);
            _longEntry.Bind(b.LongEntry);
            _longExit.Bind(b.LongExit);
            _shortEntry.Bind(b.ShortEntry);
            _shortExit.Bind(b.ShortExit);
            _branchName.Text = b.Name;
            if (!_tabs.TabPages.Contains(_whenPage)) _tabs.TabPages.Insert(0, _whenPage);
        }
        else
        {
            _longEntry.Bind(_current.LongEntry);
            _longExit.Bind(_current.LongExit);
            _shortEntry.Bind(_current.ShortEntry);
            _shortExit.Bind(_current.ShortExit);
            _branchName.Text = "";
            if (_tabs.TabPages.Contains(_whenPage)) _tabs.TabPages.Remove(_whenPage);
        }

        string prefix = _branchIndex < 0
            ? (br.Count > 0 ? "DEĞİLSE (hiçbir dal sağlanmazken): " : "")
            : $"{(string.IsNullOrWhiteSpace(br[_branchIndex].Name) ? $"Dal {_branchIndex + 1}" : br[_branchIndex].Name)} dalı aktifken: ";
        var panels = new[] { _longEntry, _longExit, _shortEntry, _shortExit };
        for (int i = 0; i < 4; i++) panels[i].Hint = prefix + _baseHints[i];

        _branchName.Enabled = _btnBranchDel.Enabled = _branchIndex >= 0;
        _closeOnChange.Enabled = br.Count > 0;
        _btnBranchUp.Enabled = _branchIndex > 0;
        _btnBranchDown.Enabled = _branchIndex >= 0 && _branchIndex < br.Count - 1;
        if (_branchList.SelectedIndex != (_branchIndex >= 0 ? _branchIndex : br.Count))
            _branchList.SelectedIndex = _branchIndex >= 0 ? _branchIndex : br.Count;
        _binding = was;
    }

    private void AddBranch()
    {
        if (_current == null) return;
        var b = new StrategyBranch { Name = $"Dal {_current.Branches.Count + 1}" };
        _current.Branches.Add(b);
        StrategyStore.Save(_current);
        _branchIndex = _current.Branches.Count - 1;
        RefreshBranchList();
        SelectBranch(_branchIndex);
        _tabs.SelectedTab = _whenPage;      // önce EĞER koşulu girilsin
    }

    private void DeleteBranch()
    {
        if (_current == null || _branchIndex < 0) return;
        var b = _current.Branches[_branchIndex];
        if (MessageBox.Show(this, $"'{b.Name}' dalı ve içindeki tüm kurallar silinsin mi?", "Onay", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        _current.Branches.RemoveAt(_branchIndex);
        StrategyStore.Save(_current);
        _branchIndex = -1;
        RefreshBranchList();
        SelectBranch(-1);
    }

    private void MoveBranch(int delta)
    {
        if (_current == null || _branchIndex < 0) return;
        var br = _current.Branches;
        int j = _branchIndex + delta;
        if (j < 0 || j >= br.Count) return;
        (br[_branchIndex], br[j]) = (br[j], br[_branchIndex]);
        StrategyStore.Save(_current);
        _branchIndex = j;
        RefreshBranchList();
        SelectBranch(j);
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
    /// <summary>
    /// %100 ölçekte (Segoe UI 9, 15 piksel satır) düşünülmüş bir ölçüyü geçerli yazı boyutuna çevirir.
    /// Yüksek DPI ya da büyük yazı tipinde kutular yazıyla birlikte büyür.
    /// </summary>
    public static int S(int px) => (int)Math.Round(px * Control.DefaultFont.Height / 15.0);

    /// <summary>Listedeki en uzun öğenin sığacağı genişlik (açılır ok dahil).</summary>
    public static int WidestItem(ComboBox cb)
    {
        int w = 0;
        foreach (var it in cb.Items) w = Math.Max(w, TextRenderer.MeasureText(it?.ToString() ?? "", cb.Font).Width);
        return w + SystemInformation.VerticalScrollBarWidth + 12;
    }

    public static Button FitButton(string text, int minWidth) => new()
    {
        Text = text,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(S(minWidth), S(30)),
        Padding = new Padding(6, 2, 6, 2),
        Margin = new Padding(3)
    };

    /// <summary>Alt alta dizilen, içeriğine göre boyutlanan sütun.</summary>
    public static FlowLayoutPanel Column() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0)
    };

    /// <summary>Pencerenin sağ altındaki Tamam / İptal düğmeleri.</summary>
    public static (Button Ok, Button Cancel, FlowLayoutPanel Panel) DialogButtons()
    {
        var ok = FitButton("Tamam", 90);
        ok.DialogResult = DialogResult.OK;
        var cancel = FitButton("İptal", 90);
        cancel.DialogResult = DialogResult.Cancel;
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0, 8, 0, 0)
        };
        panel.Controls.Add(cancel);
        panel.Controls.Add(ok);
        return (ok, cancel, panel);
    }
}

/// <summary>Üste yapışan, genişliğe göre satır kırıp yüksekliğini yazıya göre ayarlayan etiket (yazı kesilmez).</summary>
internal sealed class WrapLabel : Label
{
    public WrapLabel()
    {
        AutoSize = false;
        Dock = DockStyle.Top;
    }

    private void FitHeight()
    {
        if (Width <= Padding.Horizontal) return;
        var size = TextRenderer.MeasureText(Text, Font, new Size(Width - Padding.Horizontal, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        int h = size.Height + Padding.Vertical + 2;
        if (Height != h) Height = h;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); FitHeight(); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitHeight(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitHeight(); }
}

/// <summary>Stratejinin iz süren stop ayarı (çıkış koşullarına ek; hangisi önce gelirse).</summary>
public class TrailingStopPanel : FlowLayoutPanel
{
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(150) };
    private readonly NumericUpDown _value = new() { Minimum = 0.1m, Maximum = 50, DecimalPlaces = 2, Increment = 0.5m, Width = S(80) };
    private readonly Label _valueLabel = new() { AutoSize = true, Margin = new Padding(8, 7, 3, 0) };
    private readonly Label _atrLabel = new() { AutoSize = true, Margin = new Padding(8, 7, 3, 0), Text = "ATR periyodu:" };
    private readonly NumericUpDown _atr = new() { Minimum = 1, Maximum = 500, Value = 14, Width = S(70) };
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
