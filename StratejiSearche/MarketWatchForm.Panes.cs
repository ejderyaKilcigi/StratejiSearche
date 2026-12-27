using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>Piyasa takibi grafiği: fiyat ve osilatör panellerinin yükseklikleri, aralarındaki sürüklenebilir ayırıcılar.</summary>
public partial class MarketWatchForm
{
    private List<string> _paneKeys = new() { PaneSizes.PriceKey };
    private readonly List<PaneDivider> _dividers = new();

    private int Dpi(int px) => px * DeviceDpi / 96;

    /// <summary>Alt panelleri verilen anahtarlara göre kurar; panel sayısı değişmediyse yalnızca yükseklik paylarını uygular.</summary>
    private void EnsureSubPlots(IEnumerable<string> subKeys)
    {
        var keys = subKeys.Prepend(PaneSizes.PriceKey).ToList();
        if (keys.SequenceEqual(_paneKeys)) return;
        bool sameCount = keys.Count == _paneKeys.Count;
        _paneKeys = keys;
        if (sameCount) { ApplyPaneWeights(); return; }

        _chartLayout.SuspendLayout();
        foreach (var old in _subPlots.Cast<Control>().Concat(_dividers).ToList()) { _chartLayout.Controls.Remove(old); old.Dispose(); }
        _subPlots.Clear();
        _dividers.Clear();
        _chartLayout.RowStyles.Clear();
        _chartLayout.RowCount = keys.Count * 2 - 1;   // panel, ayırıcı, panel, ayırıcı, panel...
        _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 1; i < keys.Count; i++)
        {
            var divider = new PaneDivider { Dock = DockStyle.Fill, Margin = Padding.Empty };
            HookDivider(divider, i - 1);
            _chartLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(7)));
            _chartLayout.Controls.Add(divider, 0, i * 2 - 1);
            _dividers.Add(divider);

            var fp = new ScottPlot.WinForms.FormsPlot { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _chartLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
            _chartLayout.Controls.Add(fp, 0, i * 2);
            _subPlots.Add(fp);
            HookPlot(fp);
        }
        ApplyPaneWeights();
        _chartLayout.ResumeLayout(true);
    }

    private void ApplyPaneWeights() => SetPaneRows(PaneSizes.Weights(_paneKeys, _settings.PaneHeights));

    private void SetPaneRows(double[] weights)
    {
        _chartLayout.SuspendLayout();
        for (int i = 0; i < weights.Length; i++) _chartLayout.RowStyles[i * 2].Height = (float)weights[i];
        _chartLayout.ResumeLayout(true);
    }

    private void HookDivider(PaneDivider divider, int index)
    {
        _tips.SetToolTip(divider, index == 0
            ? "Sürükle: fiyat grafiği ile osilatörlerin payını değiştir · Çift tık: varsayılan boyutlar"
            : "Sürükle: üstteki ve alttaki osilatörün payını değiştir · Çift tık: varsayılan boyutlar");

        double[]? start = null, now = null;
        int startY = 0;
        divider.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            start = AllPlots(_subPlots.Count).Select(p => (double)p.Height).ToArray();
            now = null;
            startY = divider.PointToScreen(e.Location).Y;
        };
        divider.MouseMove += (_, e) =>
        {
            if (start == null) return;
            int dy = divider.PointToScreen(e.Location).Y - startY;
            if (now == null && dy == 0) return;
            now = PaneSizes.Drag(start, index, dy, Math.Min(Dpi(70), start.Sum() / (2 * start.Length)));   // küçük pencerede de ayarlanabilsin
            SetPaneRows(now);
            _chartLayout.Update();   // paneller sürükleme sırasında da çizilsin
        };
        void Finish()
        {
            if (start == null) return;
            start = null;
            if (now != null)
            {
                _settings.PaneHeights ??= new();
                foreach (var (key, weight) in PaneSizes.ToWeights(_paneKeys, now)) _settings.PaneHeights[key] = weight;
                _settings.Save();
            }
            if (_redrawDeferred)
            {
                _redrawDeferred = false;   // fare basılıyken gelen canlı veri şimdi çizilir
                BeginInvoke(new Action(Redraw));
            }
        }
        divider.MouseUp += (_, _) => Finish();
        divider.MouseCaptureChanged += (_, _) => { if (!divider.Capture) Finish(); };
        divider.DoubleClick += (_, _) =>
        {
            _settings.PaneHeights = null;
            _settings.Save();
            ApplyPaneWeights();
        };
    }

    /// <summary>İki panel arasındaki ince tutamak.</summary>
    private sealed class PaneDivider : Control
    {
        private bool _hot;

        public PaneDivider()
        {
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.HSplit;
        }

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Back);
            int s = Math.Max(1, DeviceDpi / 96), y = Height / 2;
            using var line = new SolidBrush(_hot ? Color.FromArgb(59, 130, 246) : Theme.IsDark ? Color.FromArgb(78, 82, 90) : Color.Silver);
            e.Graphics.FillRectangle(line, 0, y, Width, s);
            int grip = 36 * DeviceDpi / 96, thick = 3 * s;
            e.Graphics.FillRectangle(line, (Width - grip) / 2, y - thick / 2, grip, thick);
        }
    }
}
