using StratejiSearche.Core;
using static StratejiSearche.ChartKit;

namespace StratejiSearche;

/// <summary>
/// Piyasa takibi grafiği: kılavuz çizgiler. İmlecin olduğu mumdan geçen kesikli dikey çizgi fiyat grafiğinde ve tüm
/// osilatörlerde aynı hizada görünür. Düğmeyle / Ctrl+K ile sürekli açılır ya da imleç grafikteyken Ctrl basılı tutulur.
/// </summary>
public partial class MarketWatchForm
{
    private Button _btnGuide = null!;
    private ScottPlot.WinForms.FormsPlot? _guidePlot;   // imlecin üzerinde olduğu panel
    private Point _guideAt;                             // o panel içindeki yeri
    private readonly List<(ScottPlot.WinForms.FormsPlot Plot, ScottPlot.IPlottable Item)> _guideItems = new();

    private Button CreateGuideButton()
    {
        _btnGuide = AutoButton("┆ Kılavuz");
        _btnGuide.Margin = new Padding(1);
        _btnGuide.Click += (_, _) => ToggleGuides();
        _tips.SetToolTip(_btnGuide, "Kılavuz çizgiler: imlecin hizasını tüm osilatörlerde gösterir (Ctrl+K).\nİmleç grafikteyken Ctrl basılı tutulunca da geçici olarak görünür.");

        KeyDown += (_, e) => { if (e.KeyCode is Keys.ControlKey or Keys.Menu) GuidesFromCursor(); };
        KeyUp += (_, e) => { if (e.KeyCode is Keys.ControlKey or Keys.Menu) GuidesFromCursor(); };
        Deactivate += (_, _) => { if (!_settings.GuideLines) HideGuides(); };
        return _btnGuide;
    }

    private void ToggleGuides()
    {
        _settings.GuideLines = !_settings.GuideLines;
        _settings.Save();
        UpdateToolButtons();
        GuidesFromCursor();
    }

    /// <summary>Ctrl tek başına basılı mı? AltGr (Ctrl+Alt) sayılmaz: Türkçe klavyede @ gibi işaretler için kullanılır.</summary>
    private bool CtrlHeld => (ModifierKeys & (Keys.Control | Keys.Alt)) == Keys.Control && ActiveForm == this;

    private bool GuidesOn => _settings.GuideLines || CtrlHeld;

    private void GuidesFromCursor()
    {
        var at = MousePosition;
        var fp = LivePlots().FirstOrDefault(p => p.RectangleToScreen(p.ClientRectangle).Contains(at));
        MoveGuides(fp, fp?.PointToClient(at) ?? Point.Empty);
    }

    private void MoveGuides(ScottPlot.WinForms.FormsPlot? fp, Point at)
    {
        if (fp == null || !GuidesOn) { HideGuides(); return; }
        if (fp == _guidePlot && at == _guideAt && _guideItems.Count > 0) return;
        _guidePlot = fp;
        _guideAt = at;
        RenderGuides(refresh: true);
    }

    private void HideGuides()
    {
        _guidePlot = null;
        if (_guideItems.Count > 0) RenderGuides(refresh: true);
    }

    /// <summary>Ctrl başka pencerede bırakıldıysa ya da imleç grafikten çıktıysa çizgileri kaldırır (zamanlayıcıdan çağrılır).</summary>
    private void CheckGuides()
    {
        if (_guidePlot == null) return;
        if (!GuidesOn || !_chartLayout.RectangleToScreen(_chartLayout.ClientRectangle).Contains(MousePosition)) HideGuides();
    }

    private void RenderGuides(bool refresh)
    {
        foreach (var (plot, item) in _guideItems) if (!plot.IsDisposed) plot.Plot.Remove(item);
        _guideItems.Clear();
        AddGuides();
        if (refresh) foreach (var fp in LivePlots()) fp.Refresh();
    }

    private void AddGuides()
    {
        if (_guidePlot is not { IsDisposed: false } src || _fitXs.Length == 0) return;
        var area = src.Plot.RenderManager.LastRender.DataRect;
        if (_guideAt.X < area.Left || _guideAt.X > area.Right) return;   // değer ekseninin üstünde
        var at = src.Plot.GetCoordinates(new ScottPlot.Pixel(_guideAt.X, _guideAt.Y), src.Plot.Axes.Bottom, src.Plot.Axes.Right);
        double x = SnapToBar(at.X);
        string date = DateTime.FromOADate(x).AddMilliseconds(1).ToString(Span.TotalDays >= 1 ? "dd.MM.yyyy" : "dd.MM.yyyy HH:mm");
        var color = ScottPlot.Color.FromHex(Theme.IsDark ? "#B8BCC6" : "#4B5563");
        var labelBack = ScottPlot.Color.FromHex("#4B5563");

        var all = AllPlots(_subPlots.Count);
        for (int k = 0; k < all.Count; k++)
        {
            var fp = all[k];
            var plot = fp.Plot;
            void Add(ScottPlot.IPlottable p, ScottPlot.IYAxis y) { p.Axes.YAxis = y; _guideItems.Add((fp, p)); }
            void ValueLine(double y, string text, float width, ScottPlot.Color back)
            {
                var h = plot.Add.HorizontalLine(y);
                h.LinePattern = ScottPlot.LinePattern.Dashed;
                h.LineWidth = width;
                h.LineColor = color;
                h.Text = text;
                h.LabelOppositeAxis = true;
                h.LabelRotation = 0;
                h.ManualLabelAlignment = ScottPlot.Alignment.MiddleCenter;   // etiket çizgiyle aynı hizada
                h.LabelBackgroundColor = back;
                h.LabelFontColor = ScottPlot.Colors.White;
                h.ExcludeFromLegend = true;
                Add(h, plot.Axes.Right);
            }

            var v = plot.Add.VerticalLine(x);
            v.LinePattern = ScottPlot.LinePattern.Dashed;
            v.LineWidth = 1;
            v.LineColor = color;
            v.Text = date;
            v.LabelBackgroundColor = labelBack;
            v.LabelFontColor = ScottPlot.Colors.White;
            v.ExcludeFromLegend = true;
            Add(v, plot.Axes.Right);

            // osilatör çizgilerinin bu mumdaki noktaları; imleç başka paneldeyse ana çizginin değeri eksende yazılır
            if (k > 0 && k - 1 < _fitSubs.Count)
            {
                bool first = true;
                foreach (var s in _fitSubs[k - 1].Lines)
                {
                    int i = Array.BinarySearch(s.X, x);
                    if (i < 0) continue;
                    var dot = plot.Add.Marker(x, s.Y[i], ScottPlot.MarkerShape.FilledCircle, 7, s.LineColor.WithAlpha(255));
                    Add(dot, plot.Axes.Right);
                    if (first && fp != src) ValueLine(s.Y[i], FormatValue(s.Y[i]), 0, labelBack);
                    first = false;
                }
            }
            // imlecin seviyesi: yalnızca üzerinde olduğu panelde
            if (fp == src && _guideAt.Y >= area.Top && _guideAt.Y <= area.Bottom)
                ValueLine(at.Y, k == 0 && Math.Abs(at.Y) < 1e15 ? FormatPrice((decimal)at.Y) : FormatValue(at.Y), 1, labelBack);
        }
    }

    /// <summary>En yakın mumun zamanı. Borsa tatilleri gibi boşluklarda da gerçek muma oturur; son mumdan sonrası eşit aralıklıdır.</summary>
    private double SnapToBar(double x)
    {
        if (x >= _fitXs[^1])
        {
            double bar = _fitXs.Length > 1 ? _fitXs[^1] - _fitXs[^2] : Span.TotalDays;
            return _fitXs[^1] + Math.Round((x - _fitXs[^1]) / bar) * bar;
        }
        int i = LowerBound(_fitXs, x);
        return i > 0 && x - _fitXs[i - 1] < _fitXs[i] - x ? _fitXs[i - 1] : _fitXs[i];
    }

    private static string FormatValue(double v) =>
        Math.Abs(v) >= 10000 ? v.ToString("#,0") : Math.Abs(v) >= 1 || v == 0 ? v.ToString("0.00") : v.ToString("0.0000##");

    /// <summary>
    /// ScottPlot'ta Ctrl / Shift basılıyken tekerlek ve sürükleme tek ekseni kilitler; Ctrl burada kılavuz tuşu olduğu için
    /// kaydırma ve yakınlaştırma Ctrl basılıyken de aynı çalışsın.
    /// </summary>
    private static void IgnoreAxisLockKeys(ScottPlot.WinForms.FormsPlot fp)
    {
        var none = ScottPlot.Interactivity.StandardKeys.Unknown;
        var list = fp.UserInputProcessor.UserActionResponses;
        for (int i = 0; i < list.Count; i++)
        {
            switch (list[i])
            {
                case ScottPlot.Interactivity.UserActionResponses.MouseWheelZoom w:
                    list[i] = new ScottPlot.Interactivity.UserActionResponses.MouseWheelZoom(none, none)
                    {
                        ZoomAxisUnderMouse = w.ZoomAxisUnderMouse, LockParallelAxes = w.LockParallelAxes, ZoomFraction = w.ZoomFraction
                    };
                    break;
                case ScottPlot.Interactivity.UserActionResponses.MouseDragPan p:
                    p.KeysThatLockX.Clear(); p.KeysThatLockY.Clear();
                    break;
                case ScottPlot.Interactivity.UserActionResponses.MouseDragZoom z:
                    z.KeysThatLockX.Clear(); z.KeysThatLockY.Clear();
                    break;
            }
        }
    }
}
