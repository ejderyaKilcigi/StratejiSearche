using Coordinates = ScottPlot.Coordinates;
using Pixel = ScottPlot.Pixel;
using Alignment = ScottPlot.Alignment;
using LinePattern = ScottPlot.LinePattern;
using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

/// <summary>Piyasa takibi grafiği: çizim ve ölçüm araçları (trend, yatay/dikey çizgi, dikdörtgen, ölçüm, Fibonacci).</summary>
public partial class MarketWatchForm
{
    private readonly FlowLayoutPanel _drawBar = new()
    {
        Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4, 2, 4, 2)
    };
    private readonly Dictionary<DrawingKind, Button> _toolButtons = new();
    private Button _btnCursor = null!;
    private Button _btnColor = null!;
    private Button _btnDeleteSel = null!;
    private CheckBox _chkMagnet = null!;

    private DrawingKind? _tool;                 // seçili araç (null = imleç)
    private ChartDrawing? _pending;             // yapım aşamasındaki çizim (son noktası fareyi izler)
    private int _pendingFixed;                  // yerleştirilmiş nokta sayısı
    private ChartDrawing? _measure;             // ölçüm geçicidir, kaydedilmez
    private ChartDrawing? _selected;
    private Point _downAt;
    private string _drawSymbol = "";
    private readonly Dictionary<ScottPlot.WinForms.FormsPlot, List<ScottPlot.IPlottable>> _drawPlottables = new();
    /// <summary>Her grafiğin panel anahtarı ("price", "rsi", ...). Redraw'da güncellenir.</summary>
    private readonly Dictionary<ScottPlot.WinForms.FormsPlot, string> _plotKeys = new();
    private bool _redrawDeferred;

    private List<ChartDrawing> SymbolDrawings
    {
        get
        {
            if (!_settings.Drawings.TryGetValue(_settings.Symbol, out var list))
                _settings.Drawings[_settings.Symbol] = list = new();
            return list;
        }
    }

    // ------------------------------------------------------------ araç çubuğu

    private void BuildDrawBar()
    {
        Button Tool(string text, string tip, DrawingKind? kind)
        {
            var b = AutoButton(text);
            b.Margin = new Padding(1, 1, 1, 1);
            _tips.SetToolTip(b, tip);
            if (kind is { } k)
            {
                _toolButtons[k] = b;
                b.Click += (_, _) => SelectTool(_tool == k ? null : k);
            }
            return b;
        }
        Label Sep() => new() { Text = "│", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(4, 6, 4, 0) };

        _btnCursor = Tool("↖ İmleç", "İmleç: grafiği kaydır / çizim seç (Esc)", null);
        _btnCursor.Click += (_, _) => SelectTool(null);
        _drawBar.Controls.Add(_btnCursor);
        _drawBar.Controls.Add(CreateGuideButton());
        _drawBar.Controls.Add(Sep());
        _drawBar.Controls.Add(Tool("╱ Trend", "Trend çizgisi: iki noktaya tıkla", DrawingKind.TrendLine));
        _drawBar.Controls.Add(Tool("― Yatay", "Yatay çizgi: bir noktaya tıkla", DrawingKind.HorizontalLine));
        _drawBar.Controls.Add(Tool("│ Dikey", "Dikey çizgi: bir noktaya tıkla", DrawingKind.VerticalLine));
        _drawBar.Controls.Add(Tool("▭ Dikdörtgen", "Dikdörtgen: iki köşeye tıkla", DrawingKind.Rectangle));
        _drawBar.Controls.Add(Tool("📏 Ölçüm", "Ölçüm: iki noktaya tıkla; fiyat farkı, yüzde, mum sayısı ve süre", DrawingKind.Measure));
        _drawBar.Controls.Add(Sep());
        _drawBar.Controls.Add(Tool("Fib Düzeltme", "Fibonacci düzeltme: hareketin başına ve sonuna tıkla", DrawingKind.FibRetracement));
        _drawBar.Controls.Add(Tool("Fib Uzatma", "Trend bazlı Fibonacci uzatma: A, B ve C noktalarına tıkla", DrawingKind.FibExtension));
        _drawBar.Controls.Add(Tool("Fib Yelpaze", "Fibonacci yelpaze: başlangıç ve bitiş noktasına tıkla", DrawingKind.FibFan));
        _drawBar.Controls.Add(Tool("Fib Zaman", "Fibonacci zaman bölgeleri: iki noktaya tıkla (aralık = 1 birim)", DrawingKind.FibTimeZones));
        _drawBar.Controls.Add(Sep());

        _chkMagnet = new CheckBox { Text = "Mıknatıs", AutoSize = true, Checked = true, Margin = new Padding(4, 5, 4, 0) };
        _tips.SetToolTip(_chkMagnet, "Noktayı yakındaki mumun açılış/yüksek/düşük/kapanış değerine yapıştır");
        _drawBar.Controls.Add(_chkMagnet);

        _btnColor = new Button
        {
            Text = "", Width = 26, Height = 22, FlatStyle = FlatStyle.Flat, Tag = Theme.KeepColorTag,
            Margin = new Padding(4, 3, 4, 1), Cursor = Cursors.Hand, BackColor = SafeColor(_settings.DrawingColor)
        };
        _tips.SetToolTip(_btnColor, "Çizim rengi (seçili çizim varsa onun rengini de değiştirir)");
        _btnColor.Click += (_, _) => PickDrawingColor();
        _drawBar.Controls.Add(_btnColor);

        _btnDeleteSel = Tool("Seçileni sil", "Seçili çizimi sil (Delete)", null);
        _btnDeleteSel.Enabled = false;
        _btnDeleteSel.Click += (_, _) => DeleteSelected();
        _drawBar.Controls.Add(_btnDeleteSel);
        var btnClear = Tool("🗑 Tümünü sil", "Bu sembolün tüm çizimlerini sil", null);
        btnClear.Click += (_, _) => ClearDrawings();
        _drawBar.Controls.Add(btnClear);

        HookPlot(_plot);
        HookAlertMenu(_plot);

        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (ActiveControl is TextBoxBase or NumericUpDown or ComboBox) return;
            if (e.KeyCode == Keys.Escape) { SelectTool(null); _measure = null; Select(null); e.Handled = true; }
            else if (e.KeyCode == Keys.Delete && _selected != null) { DeleteSelected(); e.Handled = true; }
        };
        UpdateToolButtons();
    }

    /// <summary>
    /// Grafiğe fare olaylarını ve kaydırma ayarlarını bağlar: sol tıkla sürükleme yalnızca yatay kaydırır
    /// (dikey ölçek görünen mumlara göre otomatik ayarlanır), çift tık ölçüm ekranı kapalı.
    /// </summary>
    private void HookPlot(ScottPlot.WinForms.FormsPlot fp)
    {
        fp.UserInputProcessor.LeftClickDragPan(true, true, false);
        fp.UserInputProcessor.RightClickDragZoom(true, true, false);
        fp.UserInputProcessor.DoubleLeftClickBenchmark(false);
        IgnoreAxisLockKeys(fp);
        if (_tool != null) fp.UserInputProcessor.Disable();
        fp.Cursor = _tool == null ? Cursors.Default : Cursors.Cross;

        // FormsPlot fare olaylarını içindeki çizim yüzeyinden alır
        var targets = fp.Controls.Count > 0 ? fp.Controls.Cast<Control>().ToList() : new List<Control> { fp };
        foreach (var t in targets)
        {
            t.MouseDown += Plot_MouseDown;
            t.MouseMove += Plot_MouseMove;
            t.MouseUp += Plot_MouseUp;
            t.MouseMove += (_, e) => MoveGuides(fp, e.Location);
            t.MouseLeave += (_, _) => CheckGuides();
        }
        fp.Menu?.Add("Seçili çizimi sil", _ => DeleteSelected());
        fp.Menu?.Add("Bu sembolün tüm çizimlerini sil", _ => ClearDrawings());
        fp.Disposed += (_, _) => { _plotKeys.Remove(fp); _drawPlottables.Remove(fp); };
    }

    private IEnumerable<ScottPlot.WinForms.FormsPlot> LivePlots() =>
        AllPlots(_subPlots.Count).Where(p => !p.IsDisposed);

    private static ScottPlot.WinForms.FormsPlot? PlotOf(object? sender) =>
        sender as ScottPlot.WinForms.FormsPlot ?? (sender as Control)?.Parent as ScottPlot.WinForms.FormsPlot;

    private string KeyOf(ScottPlot.WinForms.FormsPlot fp) => _plotKeys.TryGetValue(fp, out var k) ? k : "price";

    private static System.Drawing.Color SafeColor(string hex)
    {
        try { return System.Drawing.ColorTranslator.FromHtml(hex); } catch { return System.Drawing.Color.RoyalBlue; }
    }

    private void SelectTool(DrawingKind? kind)
    {
        _tool = kind;
        _pending = null;
        _pendingFixed = 0;
        if (kind != null) Select(null);
        foreach (var fp in LivePlots())
        {
            if (kind == null) fp.UserInputProcessor.Enable();
            else fp.UserInputProcessor.Disable();   // çizerken sürükleme grafiği kaydırmasın
            fp.Cursor = kind == null ? Cursors.Default : Cursors.Cross;
        }
        UpdateToolButtons();
        RenderDrawings(refresh: true);
    }

    private void UpdateToolButtons()
    {
        if (_btnCursor == null) return;
        var accent = Theme.IsDark ? System.Drawing.Color.FromArgb(59, 130, 246) : System.Drawing.Color.FromArgb(37, 99, 235);
        var normal = Theme.IsDark ? System.Drawing.Color.FromArgb(78, 82, 90) : System.Drawing.Color.Silver;
        var buttons = _toolButtons.Select(kv => (Button: kv.Value, On: _tool == kv.Key)).Append((_btnCursor, _tool == null))
            .Append((_btnGuide, _settings.GuideLines));
        foreach (var (b, on) in buttons)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = on ? 2 : 1;
            b.FlatAppearance.BorderColor = on ? accent : normal;
        }
        // kalın kenarlık düğmeyi büyütür: iç boşluk azaltılır ki yandaki düğmeler açıp kapatırken kaymasın
        _btnGuide.Padding = _settings.GuideLines ? new Padding(5, 1, 5, 1) : new Padding(6, 2, 6, 2);
        _btnDeleteSel.Enabled = _selected != null;
    }

    private void PickDrawingColor()
    {
        using var cd = new ColorDialog { Color = _btnColor.BackColor, FullOpen = true };
        if (cd.ShowDialog(this) != DialogResult.OK) return;
        string hex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
        _settings.DrawingColor = hex;
        _btnColor.BackColor = cd.Color;
        if (_selected != null) _selected.Color = hex;
        _settings.Save();
        RenderDrawings(refresh: true);
    }

    private void Select(ChartDrawing? d)
    {
        _selected = d;
        if (_btnDeleteSel != null) _btnDeleteSel.Enabled = d != null;
    }

    private void DeleteSelected()
    {
        if (_selected == null) return;
        SymbolDrawings.Remove(_selected);
        Select(null);
        _settings.Save();
        RenderDrawings(refresh: true);
    }

    private void ClearDrawings()
    {
        if (SymbolDrawings.Count == 0 && _measure == null) return;
        if (SymbolDrawings.Count > 0 &&
            MessageBox.Show(this, $"{_settings.Symbol} grafiğindeki {SymbolDrawings.Count} çizim silinsin mi?", "Çizimleri sil",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        SymbolDrawings.Clear();
        _measure = null;
        Select(null);
        _settings.Save();
        RenderDrawings(refresh: true);
    }

    // ------------------------------------------------------------ fare

    private Coordinates MouseCoord(ScottPlot.WinForms.FormsPlot fp, MouseEventArgs e)
    {
        var p = fp.Plot;
        var c = p.GetCoordinates(new Pixel(e.X, e.Y), p.Axes.Bottom, p.Axes.Right);
        return Snap(fp, c, e);
    }

    /// <summary>X'i mum zamanına, mıknatıs açıksa Y'yi yakındaki OHLC değerine yapıştırır.</summary>
    private Coordinates Snap(ScottPlot.WinForms.FormsPlot fp, Coordinates c, MouseEventArgs e)
    {
        if (_closed.Count == 0) return c;
        var candles = _liveBar != null ? _closed.Append(_liveBar).ToList() : _closed;
        double bar = Span.TotalDays;
        double x0 = candles[0].OpenTime.ToOADate();
        int idx = (int)Math.Round((c.X - x0) / bar);
        double x = x0 + idx * bar;
        double y = c.Y;
        if (_chkMagnet.Checked && idx >= 0 && idx < candles.Count && KeyOf(fp) == "price")
        {
            var k = candles[idx];
            var p = fp.Plot;
            double best = 14 * fp.DisplayScale;   // piksel
            foreach (var v in new[] { k.Open, k.High, k.Low, k.Close })
            {
                var px = p.GetPixel(new Coordinates(x, (double)v), p.Axes.Bottom, p.Axes.Right);
                double dist = Math.Abs(px.Y - e.Y);
                if (dist < best) { best = dist; y = (double)v; }
            }
        }
        return new Coordinates(x, y);
    }

    private void Plot_MouseDown(object? sender, MouseEventArgs e)
    {
        _downAt = e.Location;
        if (PlotOf(sender) is not { } fp) return;
        string key = KeyOf(fp);
        if (e.Button == MouseButtons.Right && _tool == null)
        {
            // sağ tık menüsündeki "Seçili çizimi sil" için önce altındaki çizim seçilir
            var hit = HitTest(fp, e.Location);
            if (hit != null) { Select(hit); RenderDrawings(refresh: true); }
            return;
        }
        if (e.Button != MouseButtons.Left || _tool is not { } kind) return;

        if (_pending != null && _pending.Panel != key) return;   // çizim başladığı panelde biter
        var c = MouseCoord(fp, e);
        if (_pending == null)
        {
            _pending = new ChartDrawing { Kind = kind, Color = _settings.DrawingColor, Panel = key };
            _pending.X.Add(c.X); _pending.Y.Add(c.Y);
            _pendingFixed = 1;
            if (kind == DrawingKind.Measure) _measure = null;
        }
        else
        {
            _pending.X[^1] = c.X; _pending.Y[^1] = c.Y;
            _pendingFixed++;
        }

        if (_pendingFixed >= ChartDrawing.PointsNeeded(kind))
        {
            var done = _pending;
            _pending = null;
            _pendingFixed = 0;
            if (kind == DrawingKind.Measure) _measure = done;
            else
            {
                SymbolDrawings.Add(done);
                _settings.Save();
            }
            SelectTool(null);   // çizim bitti: imlece dön
            return;
        }
        // sonraki nokta fareyi izler
        _pending.X.Add(c.X); _pending.Y.Add(c.Y);
        RenderDrawings(refresh: true);
    }

    private void Plot_MouseMove(object? sender, MouseEventArgs e)
    {
        if (_pending == null || PlotOf(sender) is not { } fp || KeyOf(fp) != _pending.Panel) return;
        var c = MouseCoord(fp, e);
        _pending.X[^1] = c.X; _pending.Y[^1] = c.Y;
        RenderDrawings(refresh: true);
    }

    private void Plot_MouseUp(object? sender, MouseEventArgs e)
    {
        if (_redrawDeferred)
        {
            // fare basılıyken gelen canlı veri şimdi çizilir
            _redrawDeferred = false;
            BeginInvoke(new Action(Redraw));
        }
        if (_tool != null || e.Button != MouseButtons.Left || PlotOf(sender) is not { } fp) return;
        if (Math.Abs(e.X - _downAt.X) > 4 || Math.Abs(e.Y - _downAt.Y) > 4) return;   // sürükleme: kaydırma
        var hit = HitTest(fp, e.Location);
        if (hit != _selected || _measure != null)
        {
            _measure = null;
            Select(hit);
            RenderDrawings(refresh: true);
        }
    }

    /// <summary>Tıklanan noktaya 6 pikselden yakın çizim.</summary>
    private ChartDrawing? HitTest(ScottPlot.WinForms.FormsPlot fp, Point at)
    {
        var p = fp.Plot;
        string key = KeyOf(fp);
        double tol = 6 * fp.DisplayScale;
        Pixel Px(double x, double y) => p.GetPixel(new Coordinates(x, y), p.Axes.Bottom, p.Axes.Right);
        double bar = Span.TotalDays;

        foreach (var d in Enumerable.Reverse(SymbolDrawings))
        {
            if (d.Panel != key) continue;
            var s = DrawingGeometry.Build(d, bar);
            foreach (var seg in s.Segments)
            {
                var a = Px(seg.X1, seg.Y1); var b = Px(seg.X2, seg.Y2);
                if (DrawingGeometry.DistanceToSegment(at.X, at.Y, a.X, a.Y, b.X, b.Y) <= tol) return d;
            }
            foreach (var bx in s.Boxes)
            {
                var a = Px(bx.X1, bx.Y1); var b = Px(bx.X2, bx.Y2);
                double l = Math.Min(a.X, b.X), r = Math.Max(a.X, b.X), t = Math.Min(a.Y, b.Y), btm = Math.Max(a.Y, b.Y);
                bool nearEdge = at.X >= l - tol && at.X <= r + tol && at.Y >= t - tol && at.Y <= btm + tol &&
                                (Math.Abs(at.X - l) <= tol || Math.Abs(at.X - r) <= tol || Math.Abs(at.Y - t) <= tol || Math.Abs(at.Y - btm) <= tol);
                if (nearEdge) return d;
            }
            foreach (var hy in s.HLines)
                if (Math.Abs(Px(0, hy).Y - at.Y) <= tol) return d;
            foreach (var vx in s.VLines)
                if (Math.Abs(Px(vx, 0).X - at.X) <= tol) return d;
        }
        return null;
    }

    // ------------------------------------------------------------ çizim

    /// <summary>Kayıtlı çizimleri, ölçümü ve yapım aşamasındaki çizimi kendi panellerine (sağ eksene) ekler.</summary>
    private void RenderDrawings(bool refresh)
    {
        if (_drawSymbol != _settings.Symbol)
        {
            _drawSymbol = _settings.Symbol;
            _pending = null; _pendingFixed = 0; _measure = null; Select(null);
        }
        double bar = Span.TotalDays;
        foreach (var fp in LivePlots())
        {
            var plot = fp.Plot;
            if (!_drawPlottables.TryGetValue(fp, out var list)) _drawPlottables[fp] = list = new();
            foreach (var old in list) plot.Remove(old);
            list.Clear();

            string key = KeyOf(fp);
            foreach (var d in SymbolDrawings.Where(d => d.Panel == key)) AddDrawing(plot, list, d, bar, d == _selected);
            if (_measure?.Panel == key) AddDrawing(plot, list, _measure, bar, false);
            if (_pending?.Panel == key) AddDrawing(plot, list, _pending, bar, false);
            if (key == "price") AddAlertLines(plot, list);

            foreach (var pl in list) pl.Axes.YAxis = plot.Axes.Right;
            if (refresh) fp.Refresh();
        }
    }

    private static void AddDrawing(ScottPlot.Plot plot, List<ScottPlot.IPlottable> _drawPlottables, ChartDrawing d, double bar, bool selected)
    {
        ScottPlot.Color color;
        try { color = ScottPlot.Color.FromHex(d.Color); } catch { color = ScottPlot.Color.FromHex("#2962FF"); }
        float width = selected ? 2.6f : 1.4f;
        var s = DrawingGeometry.Build(d, bar);
        var textColor = Theme.IsDark ? ScottPlot.Color.FromHex("#E6E6E8") : ScottPlot.Color.FromHex("#1F2937");

        foreach (var b in s.Boxes)
        {
            var fill = b.FillHex != null ? ScottPlot.Color.FromHex(b.FillHex) : color;
            var r = plot.Add.Rectangle(Math.Min(b.X1, b.X2), Math.Max(b.X1, b.X2), Math.Min(b.Y1, b.Y2), Math.Max(b.Y1, b.Y2));
            r.FillColor = fill.WithAlpha(d.Kind == DrawingKind.FibRetracement ? 28 : 45);
            r.LineColor = d.Kind is DrawingKind.Rectangle ? color : fill.WithAlpha(0);
            r.LineWidth = d.Kind is DrawingKind.Rectangle ? width : 0;
            _drawPlottables.Add(r);
        }
        foreach (var seg in s.Segments)
        {
            var line = plot.Add.Line(seg.X1, seg.Y1, seg.X2, seg.Y2);
            line.LineColor = seg.Faint ? color.WithAlpha(140) : color;
            line.LineWidth = width;
            line.MarkerSize = 0;
            if (seg.Dashed) line.LinePattern = LinePattern.Dashed;
            _drawPlottables.Add(line);
        }
        foreach (var hy in s.HLines)
        {
            var h = plot.Add.HorizontalLine(hy);
            h.Color = color;
            h.LineWidth = width;
            h.Text = DrawingGeometry.FormatPrice(hy);
            h.LabelOppositeAxis = true;
            h.LabelRotation = 0;
            h.LabelAlignment = Alignment.MiddleLeft;
            h.LabelBackgroundColor = color;
            h.LabelFontColor = ScottPlot.Colors.White;
            h.ExcludeFromLegend = true;
            _drawPlottables.Add(h);
        }
        foreach (var vx in s.VLines)
        {
            var v = plot.Add.VerticalLine(vx);
            v.Color = d.Kind == DrawingKind.FibTimeZones ? color.WithAlpha(170) : color;
            v.LineWidth = d.Kind == DrawingKind.FibTimeZones ? 1 : width;
            v.ExcludeFromLegend = true;
            _drawPlottables.Add(v);
        }
        foreach (var lb in s.Labels)
        {
            var t = plot.Add.Text(lb.Text, lb.X, lb.Y);
            t.LabelFontSize = 11;
            t.LabelFontColor = d.Kind == DrawingKind.Measure ? ScottPlot.Colors.White : textColor;
            t.LabelBackgroundColor = d.Kind == DrawingKind.Measure
                ? (d.Y.Count > 1 && d.Y[1] >= d.Y[0] ? ScottPlot.Color.FromHex("#26A69A") : ScottPlot.Color.FromHex("#EF5350"))
                : ScottPlot.Colors.Transparent;
            t.LabelPadding = d.Kind == DrawingKind.Measure ? 4 : 1;
            t.LabelAlignment = d.Kind == DrawingKind.Measure
                ? (lb.Above ? Alignment.LowerCenter : Alignment.UpperCenter)
                : lb.Right ? Alignment.LowerLeft : Alignment.LowerRight;
            if (d.Kind != DrawingKind.Measure && !lb.Right) t.LabelOffsetX = -4;
            if (lb.Right) t.LabelOffsetX = 4;
            _drawPlottables.Add(t);
        }
    }
}
