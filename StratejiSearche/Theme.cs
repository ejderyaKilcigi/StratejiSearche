using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace StratejiSearche;

/// <summary>
/// Açık / karanlık tema. Tercih %AppData%\StratejiSearche\ui.json dosyasında saklanır.
/// <see cref="Attach"/> ile bağlanan pencereler tema değişince kendiliğinden güncellenir;
/// sonradan eklenen kontroller (ör. yeni grafik panelleri) de otomatik boyanır.
/// Grafikler her yeniden çizimde <see cref="StylePlot"/> ile boyanmalıdır (ScottPlot eksenleri yenilenince renkler sıfırlanır).
/// </summary>
public static class Theme
{
    public static bool IsDark { get; private set; }

    /// <summary>Grafik üstündeki gösterge listesi (panel / satır): grafik zeminiyle aynı renge boyanır.</summary>
    public const string PlotLegendTag = "theme:plot-legend";
    /// <summary>Renk örneği gibi arka plan rengi korunacak kontroller.</summary>
    public const string KeepColorTag = "theme:keep-color";
    /// <summary>Gösterge listesindeki küçük, kenarlıksız simge düğmeleri.</summary>
    public const string CompactButtonTag = "theme:compact-button";

    /// <summary>Grafik zemininin rengi (gösterge listesi bununla boyanır).</summary>
    public static Color PlotBack => IsDark ? Color.FromArgb(24, 25, 28) : Color.White;
    public static event Action? Changed;

    // ---- karanlık palet
    private static readonly Color DBack = Color.FromArgb(30, 31, 34);
    private static readonly Color DSurface = Color.FromArgb(43, 45, 49);
    private static readonly Color DInput = Color.FromArgb(56, 58, 64);
    private static readonly Color DBorder = Color.FromArgb(78, 82, 90);
    private static readonly Color DText = Color.FromArgb(230, 230, 232);
    private static readonly Color DMuted = Color.FromArgb(156, 163, 175);
    private static readonly Color DPos = Color.FromArgb(74, 222, 128);
    private static readonly Color DNeg = Color.FromArgb(248, 113, 113);
    private static readonly Color DSelect = Color.FromArgb(37, 99, 235);

    // ---- açık temada kullanılan anlamlı renkler (koddaki eski değerlerle aynı)
    private static readonly Color LMuted = Color.DimGray;
    private static readonly Color LPos = Color.DarkGreen;
    private static readonly Color LNeg = Color.Firebrick;

    /// <summary>Kâr / olumlu değer rengi.</summary>
    public static Color Positive => IsDark ? DPos : LPos;
    /// <summary>Zarar / olumsuz değer rengi.</summary>
    public static Color Negative => IsDark ? DNeg : LNeg;
    /// <summary>Açıklama metinleri için soluk renk.</summary>
    public static Color Muted => IsDark ? DMuted : LMuted;
    public static Color Text => IsDark ? DText : SystemColors.ControlText;
    public static Color Back => IsDark ? DBack : SystemColors.Control;

    private static readonly Color LHighlight = Color.FromArgb(236, 244, 255);
    private static readonly Color DHighlight = Color.FromArgb(30, 41, 59);
    /// <summary>Tabloda vurgulanan sütunların (ör. tarama test sonuçları) arka planı.</summary>
    public static Color ColumnHighlight => IsDark ? DHighlight : LHighlight;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "ui.json");

    private class Stored { public bool Dark { get; set; } }

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                IsDark = JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath))?.Dark ?? false;
        }
        catch { IsDark = false; }
    }

    public static void SetDark(bool dark)
    {
        if (dark == IsDark) return;
        IsDark = dark;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Stored { Dark = dark }));
        }
        catch { /* tercih kaydedilemezse sadece bu oturumda geçerli */ }
        Changed?.Invoke();
    }

    /// <summary>Pencereyi temaya bağlar: şimdi boyar, tema değişince yeniden boyar.</summary>
    public static void Attach(Form form)
    {
        void Repaint() => ApplyTo(form);
        form.HandleCreated += (_, _) => { SetDarkTitleBar(form); };
        Changed += Repaint;
        form.FormClosed += (_, _) => Changed -= Repaint;
        ApplyTo(form);
    }

    // ------------------------------------------------------------ kontroller

    private static readonly ConditionalWeakTable<Control, object> Hooked = new();

    public static void ApplyTo(Control root)
    {
        Style(root);
        foreach (Control child in root.Controls) ApplyTo(child);

        if (!Hooked.TryGetValue(root, out _))
        {
            Hooked.Add(root, new object());
            root.ControlAdded += (_, e) => { if (e.Control != null) ApplyTo(e.Control); };
        }

        if (root is Form f)
        {
            SetDarkTitleBar(f);
            f.Invalidate(true);
        }
    }

    private static void Style(Control c)
    {
        bool d = IsDark;
        if (Equals(c.Tag, KeepColorTag))
        {
            if (c is Button kb) { kb.FlatStyle = FlatStyle.Flat; kb.FlatAppearance.BorderColor = d ? DBorder : Color.Gray; }
            return;
        }
        if (Equals(c.Tag, PlotLegendTag))
        {
            c.BackColor = PlotBack;
            c.ForeColor = Text;
            return;
        }
        if (Equals(c.Tag, CompactButtonTag) && c is Button cbtn)
        {
            cbtn.FlatStyle = FlatStyle.Flat;
            cbtn.FlatAppearance.BorderSize = 0;
            cbtn.FlatAppearance.MouseOverBackColor = d ? DInput : Color.FromArgb(229, 231, 235);
            cbtn.BackColor = PlotBack;
            cbtn.ForeColor = Text;
            return;
        }
        switch (c)
        {
            case Form:
            case TabPage:
            case Panel:          // FlowLayoutPanel, TableLayoutPanel, SplitterPanel dahil
            case GroupBox:
            case SplitContainer:
                c.BackColor = d ? DBack : SystemColors.Control;
                c.ForeColor = d ? DText : SystemColors.ControlText;
                break;

            case Label l:
                l.BackColor = Color.Transparent;
                l.ForeColor = MapSemantic(l.ForeColor);
                break;

            case CheckBox or RadioButton:
                c.ForeColor = d ? DText : SystemColors.ControlText;
                break;

            case Button b:
                if (d)
                {
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderColor = DBorder;
                    b.BackColor = DInput;
                    b.ForeColor = DText;
                }
                else
                {
                    b.FlatStyle = FlatStyle.Standard;
                    b.BackColor = SystemColors.Control;
                    b.UseVisualStyleBackColor = true;
                    b.ForeColor = SystemColors.ControlText;
                }
                FitButtonText(b);
                break;

            case ComboBox cb:
                cb.FlatStyle = d ? FlatStyle.Flat : FlatStyle.Standard;
                cb.BackColor = d ? DInput : SystemColors.Window;
                cb.ForeColor = d ? DText : SystemColors.WindowText;
                break;

            case TextBox or NumericUpDown or ListBox or RichTextBox:
                c.BackColor = d ? DInput : SystemColors.Window;
                c.ForeColor = d ? DText : SystemColors.WindowText;
                if (c is TextBoxBase tb) tb.BorderStyle = d ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
                if (c is ListBox lb) lb.BorderStyle = d ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
                break;

            case TreeView tv:
                tv.BackColor = d ? DInput : SystemColors.Window;
                tv.ForeColor = d ? DText : SystemColors.WindowText;
                tv.LineColor = d ? DText : Color.Gray;
                tv.BorderStyle = d ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
                break;

            case DataGridView g:
                StyleGrid(g);
                break;

            case TabControl tc:
                StyleTabs(tc);
                break;

            case ScottPlot.WinForms.FormsPlot fp:
                fp.BackColor = d ? DBack : SystemColors.Control;
                StylePlot(fp.Plot);
                fp.Refresh();
                break;
        }
    }

    /// <summary>Yüksek DPI'da yazısı sığmayan sabit boyutlu düğmeyi büyütür (yazı kesilmesin).</summary>
    private static void FitButtonText(Button b)
    {
        if (b.AutoSize || string.IsNullOrEmpty(b.Text) || b.Dock == DockStyle.Fill) return;
        var need = TextRenderer.MeasureText(b.Text, b.Font);
        int w = need.Width + b.Padding.Horizontal + 12;
        int h = need.Height + b.Padding.Vertical + 6;
        if (b.Width < w) b.Width = w;
        if (b.Height < h) b.Height = h;
    }

    /// <summary>Koddaki "soluk / kâr / zarar" renklerini her iki temada da okunur karşılığına çevirir.</summary>
    private static Color MapSemantic(Color c)
    {
        int argb = c.ToArgb();
        if (argb == LMuted.ToArgb() || argb == DMuted.ToArgb() || argb == Color.Gray.ToArgb()) return Muted;
        if (argb == LPos.ToArgb() || argb == DPos.ToArgb()) return Positive;
        if (argb == LNeg.ToArgb() || argb == DNeg.ToArgb()) return Negative;
        return Text;
    }

    private static void StyleGrid(DataGridView g)
    {
        bool d = IsDark;
        g.EnableHeadersVisualStyles = !d;
        g.BackgroundColor = d ? DSurface : SystemColors.AppWorkspace;
        g.GridColor = d ? DBorder : SystemColors.ControlDark;
        g.BorderStyle = d ? BorderStyle.None : BorderStyle.FixedSingle;
        g.DefaultCellStyle.BackColor = d ? DSurface : SystemColors.Window;
        g.DefaultCellStyle.ForeColor = d ? DText : SystemColors.ControlText;
        g.DefaultCellStyle.SelectionBackColor = d ? DSelect : SystemColors.Highlight;
        g.DefaultCellStyle.SelectionForeColor = d ? Color.White : SystemColors.HighlightText;
        g.AlternatingRowsDefaultCellStyle.BackColor = d ? Color.FromArgb(38, 40, 44) : Color.Empty;
        g.ColumnHeadersDefaultCellStyle.BackColor = d ? DInput : SystemColors.Control;
        g.ColumnHeadersDefaultCellStyle.ForeColor = d ? DText : SystemColors.WindowText;
        g.RowHeadersDefaultCellStyle.BackColor = d ? DInput : SystemColors.Control;
        g.RowHeadersDefaultCellStyle.ForeColor = d ? DText : SystemColors.WindowText;

        foreach (DataGridViewColumn col in g.Columns)
        {
            var bc = col.DefaultCellStyle.BackColor.ToArgb();
            if (bc == LHighlight.ToArgb() || bc == DHighlight.ToArgb()) col.DefaultCellStyle.BackColor = ColumnHighlight;
        }

        // Satırlara tek tek verilmiş kâr/zarar renklerini temaya uyarla
        foreach (DataGridViewRow row in g.Rows)
            foreach (DataGridViewCell cell in row.Cells)
                if (!cell.Style.ForeColor.IsEmpty) cell.Style.ForeColor = MapSemantic(cell.Style.ForeColor);
        g.Invalidate();
    }

    private static readonly ConditionalWeakTable<TabControl, object> DrawnTabs = new();

    private static void StyleTabs(TabControl tc)
    {
        if (!DrawnTabs.TryGetValue(tc, out _))
        {
            DrawnTabs.Add(tc, new TabStripPainter(tc));
            tc.DrawItem += (_, e) =>
            {
                var page = tc.TabPages[e.Index];
                bool selected = e.Index == tc.SelectedIndex;
                Color back = IsDark ? (selected ? DSurface : DBack) : (selected ? SystemColors.Window : SystemColors.Control);
                Color fore = IsDark ? (selected ? Color.White : DMuted) : SystemColors.ControlText;
                using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, page.Text, tc.Font, e.Bounds, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            };
        }
        tc.DrawMode = TabDrawMode.OwnerDrawFixed;
        tc.Invalidate();
    }

    /// <summary>
    /// Koyu temada sekmelerin yanındaki boş şeridi ve sayfa kenarlığını boyar. TabControl bu alanları
    /// tema renklerine bakmadan sistem rengiyle çizer; açık temada çizime karışılmaz.
    /// </summary>
    private sealed class TabStripPainter : NativeWindow
    {
        private const int WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014, WM_PRINTCLIENT = 0x0318;
        private readonly TabControl _tc;

        public TabStripPainter(TabControl tc)
        {
            _tc = tc;
            tc.HandleCreated += (_, _) => AssignHandle(tc.Handle);
            tc.HandleDestroyed += (_, _) => ReleaseHandle();
            if (tc.IsHandleCreated) AssignHandle(tc.Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (IsDark && m.Msg == WM_ERASEBKGND && m.WParam != IntPtr.Zero)
            {
                using var g = Graphics.FromHdc(m.WParam);
                FillEmpty(g, includeTabs: true);   // sekmelerin altında eski çizimden iz kalmasın
                m.Result = 1;
                return;
            }
            base.WndProc(ref m);
            if (!IsDark) return;
            if (m.Msg == WM_PAINT)
            {
                using var g = Graphics.FromHwnd(Handle);
                FillEmpty(g);
            }
            else if (m.Msg == WM_PRINTCLIENT && m.WParam != IntPtr.Zero)
            {
                using var g = Graphics.FromHdc(m.WParam);
                FillEmpty(g);
            }
        }

        private void FillEmpty(Graphics g, bool includeTabs = false)
        {
            using var region = new Region(_tc.ClientRectangle);
            if (!includeTabs)
                for (int i = 0; i < _tc.TabCount; i++) region.Exclude(_tc.GetTabRect(i));
            if (_tc.SelectedTab is { } page) region.Exclude(page.Bounds);
            using var b = new SolidBrush(DBack);
            g.FillRegion(b, region);
        }
    }

    // ------------------------------------------------------------ menüler

    /// <summary>Sağ tık / açılır menüyü temaya göre boyar (menü açılırken çağrılır).</summary>
    public static void StyleMenu(ToolStrip menu)
    {
        menu.Renderer = IsDark ? new ToolStripProfessionalRenderer(new DarkMenuColors()) : new ToolStripProfessionalRenderer();
        StyleMenuItems(menu.Items);
    }

    private static void StyleMenuItems(ToolStripItemCollection items)
    {
        foreach (ToolStripItem it in items)
        {
            it.ForeColor = IsDark ? DText : SystemColors.ControlText;
            if (it is ToolStripMenuItem mi && mi.HasDropDownItems)
            {
                mi.DropDown.Renderer = IsDark ? new ToolStripProfessionalRenderer(new DarkMenuColors()) : new ToolStripProfessionalRenderer();
                StyleMenuItems(mi.DropDownItems);
            }
        }
    }

    private sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => DSurface;
        public override Color ImageMarginGradientBegin => DSurface;
        public override Color ImageMarginGradientMiddle => DSurface;
        public override Color ImageMarginGradientEnd => DSurface;
        public override Color MenuBorder => DBorder;
        public override Color MenuItemBorder => DSelect;
        public override Color MenuItemSelected => DSelect;
        public override Color MenuItemSelectedGradientBegin => DSelect;
        public override Color MenuItemSelectedGradientEnd => DSelect;
        public override Color SeparatorDark => DBorder;
        public override Color SeparatorLight => DSurface;
        public override Color CheckBackground => DInput;
        public override Color CheckSelectedBackground => DInput;
        public override Color CheckPressedBackground => DInput;
    }

    // ------------------------------------------------------------ grafikler

    /// <summary>ScottPlot grafiğini temaya göre boyar. Eksen ayarlarından (DateTimeTicksBottom vb.) sonra çağrılmalı.</summary>
    public static void StylePlot(ScottPlot.Plot p)
    {
        if (IsDark)
        {
            p.SetStyle(new ScottPlot.PlotStyles.Dark());
            p.FigureBackground.Color = ScottPlot.Color.FromColor(DBack);
            p.DataBackground.Color = ScottPlot.Color.FromColor(Color.FromArgb(24, 25, 28));
            p.Grid.MajorLineColor = ScottPlot.Color.FromColor(Color.FromArgb(48, 50, 56));
            p.Legend.BackgroundColor = ScottPlot.Color.FromColor(DSurface);
            p.Legend.FontColor = ScottPlot.Color.FromColor(DText);
            p.Legend.OutlineColor = ScottPlot.Color.FromColor(DBorder);
        }
        else
        {
            p.SetStyle(new ScottPlot.PlotStyles.Light());
        }
    }

    public static void StylePlots(IEnumerable<ScottPlot.WinForms.FormsPlot> plots)
    {
        foreach (var fp in plots) StylePlot(fp.Plot);
    }

    // ------------------------------------------------------------ pencere başlığı

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private static void SetDarkTitleBar(Form f)
    {
        if (!f.IsHandleCreated) return;
        try
        {
            int v = IsDark ? 1 : 0;
            DwmSetWindowAttribute(f.Handle, 20, ref v, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 20H1+)
        }
        catch { /* eski Windows: başlık çubuğu açık kalır */ }
    }
}
