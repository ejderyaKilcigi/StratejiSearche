using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace StratejiSearche;

// ===================================================================== Tablolar
/// <summary>
/// Tablolara ortak yetenekler: sağ tık menüsü (kopyala / CSV olarak kaydet) ve sütun başlığına tıklayarak sıralama.
/// </summary>
internal static class GridTools
{
    /// <summary>Sağ tık menüsü: seçili satırları ya da tümünü kopyala (Excel'e yapıştırılabilir), CSV olarak kaydet.</summary>
    public static void AddMenu(DataGridView g, string fileName)
    {
        var menu = new ContextMenuStrip();
        var copySel = menu.Items.Add("Seçili satırları kopyala", null, (_, _) => Copy(g, selectedOnly: true));
        menu.Items.Add("Tümünü kopyala", null, (_, _) => Copy(g, selectedOnly: false));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("CSV olarak kaydet...", null, (_, _) => SaveCsv(g, fileName));
        menu.Opening += (_, e) =>
        {
            if (g.Rows.Count == 0) { e.Cancel = true; return; }
            copySel.Enabled = g.SelectedRows.Count > 0 || g.SelectedCells.Count > 0;
            Theme.StyleMenu(menu);
        };
        g.ContextMenuStrip = menu;
        // sağ tıklanan satır seçilir (menü o satıra uygulanır)
        g.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
            if (g.Rows[e.RowIndex].Selected) return;
            g.ClearSelection();
            g.Rows[e.RowIndex].Selected = true;
            if (e.ColumnIndex >= 0) g.CurrentCell = g.Rows[e.RowIndex].Cells[e.ColumnIndex];
        };
    }

    /// <summary>
    /// Sütun başlığına tıklayınca sıralama. Elle doldurulan tablolarda sayılar (%, ∞, binlik ayraç) sayı olarak sıralanır;
    /// listeye bağlı tablolarda liste sıralanabilir bir listeye sarılır (satırın DataBoundItem'ı değişmez).
    /// </summary>
    public static void EnableSort(DataGridView g)
    {
        void SetModes()
        {
            foreach (DataGridViewColumn c in g.Columns)
                if (c is not DataGridViewCheckBoxColumn) c.SortMode = DataGridViewColumnSortMode.Automatic;
        }
        SetModes();
        g.ColumnAdded += (_, e) => { if (e.Column is not DataGridViewCheckBoxColumn) e.Column.SortMode = DataGridViewColumnSortMode.Automatic; };
        g.SortCompare += (_, e) =>
        {
            if (TryNumber(e.CellValue1, out double a) && TryNumber(e.CellValue2, out double b))
            {
                e.SortResult = a.CompareTo(b);
                e.Handled = true;
            }
        };
        bool wrapping = false;
        g.DataSourceChanged += (_, _) =>
        {
            if (wrapping || g.DataSource is not IList list || g.DataSource is IBindingList) return;
            var t = list.GetType();
            var itemType = t.IsGenericType ? t.GetGenericArguments()[0] : null;
            if (itemType == null) return;
            var wrapped = (IList)Activator.CreateInstance(typeof(SortableBindingList<>).MakeGenericType(itemType), list)!;
            wrapping = true;
            try { g.DataSource = wrapped; } finally { wrapping = false; }
        };
    }

    private static bool TryNumber(object? v, out double d)
    {
        d = 0;
        switch (v)
        {
            case null: return false;
            case double x: d = x; return true;
            case float x: d = x; return true;
            case decimal x: d = (double)x; return true;
            case int x: d = x; return true;
            case long x: d = x; return true;
            case DateTime x: d = x.ToOADate(); return true;
        }
        string s = v.ToString()!.Trim();
        if (s.Length == 0) return false;
        if (s == "∞") { d = double.PositiveInfinity; return true; }
        s = s.Replace("%", "").Replace("x", "").Replace("+", "").Replace(" ", "").Trim();
        return double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out d)
            || double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out d);
    }

    private static List<DataGridViewColumn> VisibleColumns(DataGridView g) =>
        g.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).OrderBy(c => c.DisplayIndex).ToList();

    private static IEnumerable<DataGridViewRow> Rows(DataGridView g, bool selectedOnly)
    {
        var rows = g.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow && r.Visible);
        if (!selectedOnly) return rows;
        var sel = new HashSet<int>(g.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index));
        foreach (DataGridViewCell c in g.SelectedCells) sel.Add(c.RowIndex);
        return rows.Where(r => sel.Contains(r.Index));
    }

    private static string CellText(DataGridViewCell c) => (c.FormattedValue?.ToString() ?? "").Replace("\r", " ").Replace("\n", " ");

    private static void Copy(DataGridView g, bool selectedOnly)
    {
        var cols = VisibleColumns(g);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join("\t", cols.Select(c => c.HeaderText)));
        foreach (var r in Rows(g, selectedOnly))
            sb.AppendLine(string.Join("\t", cols.Select(c => CellText(r.Cells[c.Index]).Replace("\t", " "))));
        try { Clipboard.SetText(sb.ToString()); }
        catch (Exception ex) { MessageBox.Show(g.FindForm(), "Panoya kopyalanamadı: " + ex.Message); }
    }

    private static void SaveCsv(DataGridView g, string fileName)
    {
        using var dlg = new SaveFileDialog
        {
            Filter = "CSV dosyası (*.csv)|*.csv",
            FileName = $"{fileName}-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dlg.ShowDialog(g.FindForm()) != DialogResult.OK) return;

        // Türkçe Excel ';' ayraç ve virgüllü ondalık bekler; değerler tabloda göründüğü gibi yazılır
        string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        if (string.IsNullOrEmpty(sep)) sep = ";";
        string Esc(string s) => s.Contains(sep) || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var cols = VisibleColumns(g);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(sep, cols.Select(c => Esc(c.HeaderText))));
        foreach (var r in Rows(g, selectedOnly: false))
            sb.AppendLine(string.Join(sep, cols.Select(c => Esc(CellText(r.Cells[c.Index])))));
        try { File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true)); }
        catch (Exception ex) { MessageBox.Show(g.FindForm(), "Kaydedilemedi: " + ex.Message); }
    }
}

/// <summary>Sütun başlığından sıralanabilen bağlı liste.</summary>
internal sealed class SortableBindingList<T> : BindingList<T>
{
    private bool _sorted;
    private ListSortDirection _dir;
    private PropertyDescriptor? _prop;

    public SortableBindingList(IList<T> items) : base(items.ToList()) { }

    protected override bool SupportsSortingCore => true;
    protected override bool IsSortedCore => _sorted;
    protected override ListSortDirection SortDirectionCore => _dir;
    protected override PropertyDescriptor? SortPropertyCore => _prop;

    protected override void ApplySortCore(PropertyDescriptor prop, ListSortDirection direction)
    {
        var items = (List<T>)Items;
        var cmp = Comparer<object>.Create((a, b) =>
        {
            if (a == null) return b == null ? 0 : -1;
            if (b == null) return 1;
            return a is IComparable ca ? ca.CompareTo(b) : string.Compare(a.ToString(), b.ToString(), StringComparison.CurrentCulture);
        });
        var sorted = items.OrderBy(x => prop.GetValue(x), cmp).ToList();
        if (direction == ListSortDirection.Descending) sorted.Reverse();
        items.Clear();
        items.AddRange(sorted);
        _sorted = true; _dir = direction; _prop = prop;
        OnListChanged(new ListChangedEventArgs(ListChangedType.Reset, -1));
    }

    protected override void RemoveSortCore() { _sorted = false; _prop = null; }
}

// ===================================================================== Ayarlar menüsü
/// <summary>"⚙ Ayarlar" düğmesi: tema, bildirim, borsa hesapları, klasörler ve güncelleme tek menüde.</summary>
internal static class SettingsMenu
{
    public static Button Create(Form owner)
    {
        var btn = MarketWatchForm.AutoButton("⚙ Ayarlar");
        var menu = new ContextMenuStrip();
        var dark = new ToolStripMenuItem("Karanlık mod") { CheckOnClick = true };
        dark.Click += (_, _) => Theme.SetDark(dark.Checked);
        menu.Items.Add(dark);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Telegram bildirimleri...", null, (_, _) => { using var d = new TelegramSettingsForm(); d.ShowDialog(owner); });
        menu.Items.Add("Binance Testnet hesabı...", null, (_, _) => { using var d = new TestnetSettingsForm(); d.ShowDialog(owner); });
        menu.Items.Add("Canlı hesap (Binance / OKX)...", null, (_, _) => { using var d = new LiveSettingsForm(); d.ShowDialog(owner); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Paper trading günlük klasörünü aç", null, (_, _) => OpenFolder(Core.PaperTradingRunner.LogFolder));
        menu.Items.Add("Ayar klasörünü aç", null, (_, _) => OpenFolder(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche")));
        menu.Items.Add(new ToolStripSeparator());
        var update = menu.Items.Add($"Güncellemeyi kontrol et (kurulu: v{UpdateService.CurrentVersionText})");
        update.Click += async (_, _) =>
        {
            update.Enabled = false;
            try { await UpdateService.CheckManualAsync(owner); }
            finally { update.Enabled = true; }
        };
        menu.Opening += (_, _) => { dark.Checked = Theme.IsDark; Theme.StyleMenu(menu); };
        btn.Click += (_, _) => menu.Show(btn, new Point(0, btn.Height));
        return btn;
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show("Klasör açılamadı: " + ex.Message); }
    }
}

// ===================================================================== Canlı emir şeridi
/// <summary>Borsaya emir gönderen oturumun durumu (Laboratuvar ayarlar, iki pencerenin şeridi gösterir).</summary>
internal static class LiveStatus
{
    /// <summary>Boşsa borsaya emir gitmiyor.</summary>
    public static string? Text { get; private set; }
    /// <summary>Gerçek para (canlı hesap) mı, yoksa test ortamı mı?</summary>
    public static bool IsReal { get; private set; }
    public static event Action? Changed;

    public static void Set(string? text, bool isReal)
    {
        Text = text;
        IsReal = isReal;
        Changed?.Invoke();
    }
}

/// <summary>
/// Pencerenin en üstünde, borsaya emir giderken görünen şerit. Gerçek hesapta kırmızı ve ACİL KAPAT düğmeli,
/// test hesabında sarı. Tema bu şeridin renklerine dokunmaz.
/// </summary>
internal sealed class LiveBanner : Panel
{
    private readonly Label _text = new() { AutoSize = true, Font = new Font("Segoe UI", 10F, FontStyle.Bold), Tag = Theme.KeepColorTag, Margin = new Padding(6, 8, 12, 0) };
    private readonly Button _btn = new()
    {
        Text = "ACİL KAPAT", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 1, 8, 1),
        BackColor = Color.White, ForeColor = Color.FromArgb(190, 30, 30), FlatStyle = FlatStyle.Flat,
        Font = new Font("Segoe UI", 9F, FontStyle.Bold), Tag = Theme.KeepColorTag, Margin = new Padding(3, 4, 3, 4), Cursor = Cursors.Hand
    };

    public LiveBanner()
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Tag = Theme.KeepColorTag;
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Tag = Theme.KeepColorTag, Padding = new Padding(4, 0, 4, 0) };
        flow.Controls.Add(_btn);    // düğme önde: uzun yazı onu pencerenin dışına itemez
        flow.Controls.Add(_text);
        Controls.Add(flow);
        new ToolTip().SetToolTip(_btn, "Canlı emirleri durdurur ve borsadaki pozisyonları market emriyle kapatır (onay sorulur).");
        _btn.Click += async (_, _) => await Form1.EmergencyCloseFromAnywhereAsync(FindForm());
        LiveStatus.Changed += OnChanged;
        Disposed += (_, _) => LiveStatus.Changed -= OnChanged;
        Apply();
    }

    private void OnChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(Apply); } catch (InvalidOperationException) { } }
        else Apply();
    }

    private void Apply()
    {
        Visible = LiveStatus.Text != null;
        if (!Visible) return;
        var back = LiveStatus.IsReal ? Color.FromArgb(190, 30, 30) : Color.FromArgb(234, 179, 8);
        var fore = LiveStatus.IsReal ? Color.White : Color.Black;
        BackColor = back;
        foreach (Control c in Controls) c.BackColor = back;
        _text.ForeColor = fore;
        _text.Text = (LiveStatus.IsReal ? "● CANLI EMİR AÇIK (GERÇEK PARA): " : "● TESTNET EMİR AÇIK: ") + LiveStatus.Text;
        _btn.Visible = LiveStatus.IsReal;
    }
}

// ===================================================================== Sonuç kartları
/// <summary>Başlığı küçük, değeri büyük ve renkli yazılan tek bir sonuç kutucuğu.</summary>
internal sealed class StatCard : FlowLayoutPanel
{
    private readonly Label _caption = new() { AutoSize = true, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 8.5F), Margin = new Padding(0) };
    private readonly Label _value = new() { AutoSize = true, Font = new Font("Segoe UI", 13F, FontStyle.Bold), Margin = new Padding(0, 1, 0, 0), Text = "–" };

    public StatCard(string caption)
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(92, 0);
        ResizeRedraw = true;
        Padding = new Padding(9, 5, 9, 5);
        Margin = new Padding(0, 0, 6, 4);
        _caption.Text = caption;
        Controls.Add(_caption);
        Controls.Add(_value);
    }

    /// <summary>sign: 1 = olumlu (yeşil), -1 = olumsuz (kırmızı), 0 = nötr.</summary>
    public void Set(string text, int sign)
    {
        _value.Text = text;
        _value.ForeColor = sign > 0 ? Theme.Positive : sign < 0 ? Theme.Negative : Theme.Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.IsDark ? Color.FromArgb(64, 68, 76) : Color.FromArgb(205, 208, 214));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

// ===================================================================== İlerleme
/// <summary>Uzun işlemler için ilerleme çubuğu ve kalan süre tahmini.</summary>
internal sealed class OpProgress
{
    private readonly ProgressBar _bar;
    private readonly Stopwatch _sw = new();
    private long _total = 1;

    public OpProgress(ProgressBar bar) { _bar = bar; }

    public void Begin(long total)
    {
        _total = Math.Max(1, total);
        _bar.Maximum = 1000;
        _bar.Value = 0;
        _bar.Visible = true;
        _sw.Restart();
    }

    /// <summary>Çubuğu ilerletir; "· %45 · kalan ~01:20" gibi bir ek yazı döndürür.</summary>
    public string Report(long done)
    {
        done = Math.Clamp(done, 0, _total);
        double f = (double)done / _total;
        _bar.Value = (int)Math.Round(f * 1000);
        string eta = "";
        if (f > 0.02 && f < 1 && _sw.Elapsed.TotalSeconds > 2)
        {
            var left = TimeSpan.FromSeconds(_sw.Elapsed.TotalSeconds * (1 - f) / f);
            eta = left.TotalHours >= 1 ? $" · kalan ~{(int)left.TotalHours}:{left:mm\\:ss}" : $" · kalan ~{left:mm\\:ss}";
        }
        return $" · %{f * 100:0}{eta}";
    }

    public void End()
    {
        _sw.Stop();
        _bar.Visible = false;
    }
}
