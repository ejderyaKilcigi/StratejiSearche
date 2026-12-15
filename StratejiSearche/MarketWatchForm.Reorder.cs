using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>İzleme listesinde grupların ve sembollerin sırasını değiştirme: sürükle-bırak, menü, Ctrl+↑/↓.</summary>
public partial class MarketWatchForm
{
    /// <summary>Izgara satırı → (grup no, grup içi sembol no; -1 = grup başlığı). RebuildWatchlist doldurur.</summary>
    private readonly List<(int G, int S)> _rowMap = new();

    private int _dragRow = -1;          // fare basılı, henüz sürüklenmeyen satır
    private Point _dragStart;
    private int _dropLineY = -1;        // bırakma çizgisinin yeri (ızgara koordinatı); -1 = yok

    private static readonly Color DropLineColor = Color.FromArgb(41, 98, 255);

    /// <summary>Sürüklenen satırı taşıyan veri (yalnızca bu pencere içinde).</summary>
    private sealed record WatchDrag(int Row);

    private void SetupWatchlistReorder()
    {
        _grid.AllowDrop = true;
        _grid.MouseDown += (_, e) =>
        {
            _dragRow = -1;
            if (e.Button != MouseButtons.Left) return;
            var hit = _grid.HitTest(e.X, e.Y);
            if (hit.Type == DataGridViewHitTestType.Cell && hit.RowIndex >= 0 && hit.RowIndex < _rowMap.Count)
            {
                _dragRow = hit.RowIndex;
                _dragStart = e.Location;
            }
        };
        _grid.MouseUp += (_, _) => _dragRow = -1;
        _grid.MouseMove += (_, e) =>
        {
            if (_dragRow < 0 || e.Button != MouseButtons.Left) return;
            // birkaç piksel hareket etmeden sürükleme başlamaz: tıklama / çift tıklama bozulmaz
            var ds = SystemInformation.DragSize;
            if (Math.Abs(e.X - _dragStart.X) < Math.Max(ds.Width, 6) && Math.Abs(e.Y - _dragStart.Y) < Math.Max(ds.Height, 6)) return;
            int row = _dragRow;
            _dragRow = -1;
            if (row >= _grid.Rows.Count) return;
            _grid.ClearSelection();
            _grid.Rows[row].Selected = true;
            try { _grid.DoDragDrop(new WatchDrag(row), DragDropEffects.Move); }
            finally { SetDropLine(-1); }
        };
        _grid.DragOver += (_, e) =>
        {
            if (e.Data?.GetData(typeof(WatchDrag)) is not WatchDrag d) { e.Effect = DragDropEffects.None; return; }
            var p = _grid.PointToClient(new Point(e.X, e.Y));
            AutoScrollWhileDragging(p);
            bool ok = TryDropTarget(d.Row, p, out int _, out int lineY);
            e.Effect = ok ? DragDropEffects.Move : DragDropEffects.None;
            SetDropLine(ok ? lineY : -1);
        };
        _grid.DragLeave += (_, _) => SetDropLine(-1);
        _grid.DragDrop += (_, e) =>
        {
            SetDropLine(-1);
            if (e.Data?.GetData(typeof(WatchDrag)) is not WatchDrag d) return;
            var p = _grid.PointToClient(new Point(e.X, e.Y));
            if (!TryDropTarget(d.Row, p, out int insertBefore, out int _)) return;
            var (g, s) = _rowMap[d.Row];
            if (s < 0)
            {
                int ng = WatchlistOrder.MoveBefore(_settings.Groups, g, insertBefore);
                if (ng >= 0) ApplyReorder(ng, -1);
            }
            else
            {
                int ns = WatchlistOrder.MoveBefore(_settings.Groups[g].Symbols, s, insertBefore);
                if (ns >= 0) ApplyReorder(g, ns);
            }
        };
        // bırakma yeri: satırlar arasında ince bir çizgi (iki uçta küçük işaret)
        _grid.Paint += (_, e) =>
        {
            if (_dropLineY < 0) return;
            int w = _grid.ClientSize.Width;
            int y = _dropLineY;
            using var pen = new Pen(DropLineColor, 2);
            e.Graphics.DrawLine(pen, 0, y, w, y);
            using var br = new SolidBrush(DropLineColor);
            e.Graphics.FillPolygon(br, new[] { new Point(0, y - 4), new Point(5, y), new Point(0, y + 4) });
            e.Graphics.FillPolygon(br, new[] { new Point(w, y - 4), new Point(w - 5, y), new Point(w, y + 4) });
        };
    }

    private void SetDropLine(int y)
    {
        if (y == _dropLineY) return;
        _dropLineY = y;
        _grid.Invalidate();
    }

    private void AutoScrollWhileDragging(Point p)
    {
        int first = _grid.FirstDisplayedScrollingRowIndex;
        if (first < 0) return;
        int top = _grid.ColumnHeadersVisible ? _grid.ColumnHeadersHeight : 0;
        int edge = Math.Max(10, _grid.RowTemplate.Height / 2);
        if (p.Y < top + edge && first > 0) _grid.FirstDisplayedScrollingRowIndex = first - 1;
        else if (p.Y > _grid.ClientSize.Height - edge && _grid.DisplayedRowCount(false) + first < _grid.Rows.Count)
            _grid.FirstDisplayedScrollingRowIndex = first + 1;
    }

    /// <summary>
    /// Fare konumuna göre bırakma yeri: grup sürükleniyorsa gruplar listesindeki, sembol sürükleniyorsa
    /// kendi grubundaki "önüne bırakılacak" konum. Sıra değişmeyecekse ya da başka gruba bırakılıyorsa false.
    /// </summary>
    private bool TryDropTarget(int srcRow, Point p, out int insertBefore, out int lineY)
    {
        insertBefore = -1; lineY = -1;
        int n = _rowMap.Count;
        if (srcRow < 0 || srcRow >= n || n != _grid.Rows.Count) return false;

        // farenin üstündeki satır ve satır içindeki konumu (0..1)
        int r = -1; double frac = 0.5;
        int first = Math.Max(0, _grid.FirstDisplayedScrollingRowIndex);
        for (int i = first; i < n; i++)
        {
            var rect = _grid.GetRowDisplayRectangle(i, false);
            if (rect.IsEmpty) break;
            if (p.Y < rect.Top) { r = i; frac = 0; break; }
            if (p.Y < rect.Bottom) { r = i; frac = (p.Y - rect.Top) / (double)Math.Max(1, rect.Height); break; }
            r = i; frac = 1;   // son görünen satırın altı
        }
        if (r < 0) return false;

        var (sg, ss) = _rowMap[srcRow];
        var (tg, ts) = _rowMap[r];
        int boundary;   // çizginin önüne çekileceği satır (n = en son satırın altı)
        if (ss < 0)
        {
            // grup: hedef grubun bloğunun üst yarısı → önüne, alt yarısı → arkasına
            int head = _rowMap.FindIndex(m => m.G == tg && m.S < 0);
            int last = _rowMap.FindLastIndex(m => m.G == tg);
            double pos = (r - head) + frac;
            bool before = pos < (last - head + 1) / 2.0;
            insertBefore = before ? tg : tg + 1;
            boundary = before ? head : last + 1;
            if (insertBefore == sg || insertBefore == sg + 1) return false;
        }
        else
        {
            if (tg != sg) return false;   // semboller yalnızca kendi grubunda sıralanır ("Gruba taşı" ayrı)
            if (ts < 0) { insertBefore = 0; boundary = r + 1; }
            else if (frac < 0.5) { insertBefore = ts; boundary = r; }
            else { insertBefore = ts + 1; boundary = r + 1; }
            if (insertBefore == ss || insertBefore == ss + 1) return false;
        }

        if (boundary < n && !_grid.GetRowDisplayRectangle(boundary, false).IsEmpty)
            lineY = Math.Max(1, _grid.GetRowDisplayRectangle(boundary, false).Top);
        else if (boundary - 1 >= 0 && !_grid.GetRowDisplayRectangle(boundary - 1, false).IsEmpty)
            lineY = _grid.GetRowDisplayRectangle(boundary - 1, false).Bottom - 1;
        return true;
    }

    /// <summary>Seçili satır (grup ya da sembol) için (grup no, sembol no); seçim yoksa null.</summary>
    private (int G, int S)? SelectedWatchItem()
    {
        if (_grid.SelectedRows.Count == 0) return null;
        int i = _grid.SelectedRows[0].Index;
        return i >= 0 && i < _rowMap.Count ? _rowMap[i] : null;
    }

    private bool CanShiftSelected(int delta)
    {
        if (SelectedWatchItem() is not { } sel) return false;
        var (g, s) = sel;
        int count = s < 0 ? _settings.Groups.Count : _settings.Groups[g].Symbols.Count;
        int at = (s < 0 ? g : s) + delta;
        return at >= 0 && at < count;
    }

    /// <summary>Seçili grubu ya da sembolü bir adım yukarı (-1) / aşağı (+1) taşır.</summary>
    private bool ShiftSelectedWatchItem(int delta)
    {
        if (SelectedWatchItem() is not { } sel) return false;
        var (g, s) = sel;
        if (s < 0)
        {
            int ng = WatchlistOrder.Shift(_settings.Groups, g, delta);
            if (ng < 0) return false;
            ApplyReorder(ng, -1);
        }
        else
        {
            int ns = WatchlistOrder.Shift(_settings.Groups[g].Symbols, s, delta);
            if (ns < 0) return false;
            ApplyReorder(g, ns);
        }
        return true;
    }

    /// <summary>Yeni sırayı kaydeder, listeyi yeniden kurar ve taşınan satırı seçili / görünür bırakır.</summary>
    private void ApplyReorder(int g, int s)
    {
        _settings.Save();
        int scroll = _grid.FirstDisplayedScrollingRowIndex;
        RebuildWatchlist();
        if (scroll >= 0 && scroll < _grid.Rows.Count) _grid.FirstDisplayedScrollingRowIndex = scroll;
        int row = _rowMap.IndexOf((g, s));
        if (row < 0) return;
        _grid.ClearSelection();
        var col = _grid.Columns.GetFirstColumn(DataGridViewElementStates.Visible);
        if (col != null) _grid.CurrentCell = _grid.Rows[row].Cells[col.Index];   // klavye gezinmesi buradan sürer; görünür yapar
        _grid.Rows[row].Selected = true;
    }
}
