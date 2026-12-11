using System.Globalization;
using System.Media;
using Alignment = ScottPlot.Alignment;
using LinePattern = ScottPlot.LinePattern;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>Piyasa takibi: fiyat ve gösterge alarmları (arka planda izleme, bildirim, grafikte alarm çizgileri).</summary>
public partial class MarketWatchForm
{
    private readonly List<PriceAlert> _alerts = AlertStore.Load();
    private AlertMonitor? _alertMonitor;
    private CancellationTokenSource? _alertCts;
    private TelegramNotifier? _alertTelegram;
    private string _alertTelegramKey = "";
    private AlertListForm? _alertList;
    private Button _btnAlerts = null!;
    private double? _rightClickPrice;
    private readonly BinanceDataService _alertData = new();

    internal IReadOnlyList<PriceAlert> Alerts => _alerts;
    internal string CurrentSymbol => _settings.Symbol;
    internal string CurrentInterval => _settings.Interval;
    internal static IEnumerable<string> IntervalNames => IntervalList.Select(x => x.Name);

    private Button CreateAlertButton()
    {
        _btnAlerts = AutoButton("🔔 Alarmlar");
        _btnAlerts.Margin = new Padding(12, 3, 3, 3);
        _tips.SetToolTip(_btnAlerts, "Fiyat ve gösterge alarmları: listele, ekle, düzenle");
        _btnAlerts.Click += (_, _) => ShowAlertList();
        UpdateAlertButton();
        return _btnAlerts;
    }

    private void UpdateAlertButton()
    {
        if (_btnAlerts == null) return;
        int active = _alerts.Count(a => a.Enabled);
        _btnAlerts.Text = active > 0 ? $"🔔 Alarmlar ({active})" : "🔔 Alarmlar";
    }

    // ------------------------------------------------------------ izleme

    private void StartAlerts()
    {
        _alertMonitor = new AlertMonitor(() => _alerts, FetchAlertPricesAsync, FetchAlertCandlesAsync);
        _alertMonitor.Triggered += OnAlertTriggered;
        _alertMonitor.Error += msg => { if (!IsDisposed) { _lblStatus.Text = msg; _lblStatus.ForeColor = Theme.Negative; } };
        _alertCts = new CancellationTokenSource();
        // UI iş parçacığında başlatılır: değerlendirme ve olaylar UI'da çalışır, ağ istekleri beklenirken arayüz donmaz
        _ = _alertMonitor.RunAsync(_alertCts.Token);
    }

    private void StopAlerts()
    {
        _alertCts?.Cancel();
        _alertCts = null;
        if (_alertTelegram != null)
        {
            var tg = _alertTelegram;
            _alertTelegram = null;
            // kuyruktaki son alarm mesajlarının gitmesi için kısa süre tanınır
            try { Task.Run(async () => { await Task.Delay(1500); await tg.DisposeAsync(); }).Wait(3000); } catch { }
        }
        SaveAlerts();
    }

    private async Task<Dictionary<string, decimal>> FetchAlertPricesAsync(IReadOnlyCollection<string> symbols, CancellationToken ct)
    {
        var list = await _market.GetTickersAsync(symbols, ct);
        var d = new Dictionary<string, decimal>();
        foreach (var t in list) d[t.Symbol] = t.LastPrice;
        return d;
    }

    private Task<List<Candle>> FetchAlertCandlesAsync(string symbol, string interval, CancellationToken ct)
    {
        var span = AlertEvaluator.IntervalSpan(interval);
        var now = DateTime.UtcNow;
        return _alertData.GetCandlesAsync(symbol, interval, now - TimeSpan.FromTicks(span.Ticks * 400), now, ct);
    }

    internal void SaveAlerts()
    {
        try { AlertStore.Save(_alerts); } catch (Exception ex) { ShowError("Alarmlar kaydedilemedi: " + ex.Message); }
    }

    /// <summary>Alarm listesi değişti: kaydet, düğmeyi, listeyi ve grafikteki çizgileri yenile.</summary>
    internal void AlertsChanged()
    {
        SaveAlerts();
        UpdateAlertButton();
        _alertList?.RefreshList();
        if (!IsDisposed) RenderDrawings(refresh: true);
    }

    private void OnAlertTriggered(AlertHit hit)
    {
        if (IsDisposed || !_alerts.Contains(hit.Alert)) return;
        string local = hit.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AlertStore.LogPath)!);
            File.AppendAllText(AlertStore.LogPath, $"{local}  {hit.Message}{Environment.NewLine}");
        }
        catch { /* günlük yazılamazsa bildirim yine gösterilir */ }

        try { SystemSounds.Exclamation.Play(); } catch { }
        _lblStatus.Text = $"🔔 {hit.Alert.Describe()}";
        _lblStatus.ForeColor = Theme.Positive;
        AlertToast.Show(this, hit, () => _ = OpenSymbolForAlertAsync(hit.Alert));

        if (hit.Alert.SendTelegram) SendAlertTelegram("🔔 Alarm\n" + hit.Message);
        _alertList?.AppendLog($"{local}  {hit.Message}");
        AlertsChanged();
    }

    private void SendAlertTelegram(string text)
    {
        var opts = TelegramSettingsStore.Load();
        if (!opts.Enabled || !opts.IsConfigured) return;
        string key = opts.BotToken.GetHashCode() + "|" + opts.ChatId;
        if (_alertTelegram == null || key != _alertTelegramKey)
        {
            var old = _alertTelegram;
            if (old != null) _ = old.DisposeAsync().AsTask();
            _alertTelegram = new TelegramNotifier(opts.BotToken, opts.ChatId);
            _alertTelegram.Error += e => BeginInvokeSafe(() => ShowError("Telegram: " + e));
            _alertTelegramKey = key;
        }
        _alertTelegram.Enqueue(text);
    }

    private void BeginInvokeSafe(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    internal async Task OpenSymbolForAlertAsync(PriceAlert a)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Maximized;
        Activate();
        if (_settings.Interval != a.Interval && IntervalList.Any(x => x.Name == a.Interval))
        {
            _settings.Interval = a.Interval;
            HighlightInterval();
            _closed.Clear();
        }
        if (a.Symbol == _settings.Symbol) await LoadChartAsync();
        else await OpenSymbolAsync(a.Symbol);
    }

    // ------------------------------------------------------------ pencereler

    private void ShowAlertList()
    {
        if (_alertList == null || _alertList.IsDisposed)
        {
            _alertList = new AlertListForm(this);
            _alertList.Show(this);
        }
        else
        {
            if (_alertList.WindowState == FormWindowState.Minimized) _alertList.WindowState = FormWindowState.Normal;
            _alertList.Activate();
        }
    }

    /// <summary>Yeni alarm düzenleyicisini açar (fiyat verilirse o seviyede fiyat alarmı önerir).</summary>
    internal void NewAlert(double? price, IWin32Window? owner = null)
    {
        double level = price ?? LastPriceForAlert();
        var a = new PriceAlert
        {
            Symbol = _settings.Symbol,
            Interval = _settings.Interval,
            Kind = AlertKind.Price,
            Level = RoundForAlert(level),
            Op = level >= LastPriceForAlert() ? Comparator.CrossesAbove : Comparator.CrossesBelow
        };
        using var dlg = new AlertEditForm(a, isNew: true);
        if (dlg.ShowDialog(owner ?? this) != DialogResult.OK) return;
        _alerts.Add(dlg.Result);
        AlertsChanged();
    }

    private double LastPriceForAlert()
    {
        if (_tickers.TryGetValue(_settings.Symbol, out var t)) return (double)t.LastPrice;
        if (_liveBar is { } lb) return (double)lb.Close;
        return _closed.Count > 0 ? (double)_closed[^1].Close : 0;
    }

    /// <summary>Fiyatı anlamlı basamak sayısına yuvarlar (grafikteki tıklama noktası için).</summary>
    internal static double RoundForAlert(double v)
    {
        if (v <= 0 || double.IsNaN(v) || double.IsInfinity(v)) return 0;
        int digits = Math.Clamp(5 - (int)Math.Floor(Math.Log10(v)), 0, 8);
        return Math.Round(v, digits);
    }

    // ------------------------------------------------------------ grafik

    /// <summary>Fiyat grafiğine sağ tık menüsü ekler (sağ tıklanan fiyat hatırlanır).</summary>
    private void HookAlertMenu(ScottPlot.WinForms.FormsPlot fp)
    {
        var targets = fp.Controls.Count > 0 ? fp.Controls.Cast<Control>().ToList() : new List<Control> { fp };
        foreach (var t in targets)
            t.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var c = fp.Plot.GetCoordinates(new ScottPlot.Pixel(e.X, e.Y), fp.Plot.Axes.Bottom, fp.Plot.Axes.Right);
                _rightClickPrice = double.IsFinite(c.Y) ? c.Y : null;
            };
        fp.Menu?.Add("🔔 Bu fiyata alarm kur", _ => NewAlert(_rightClickPrice));
        fp.Menu?.Add("🔔 Alarm listesi", _ => ShowAlertList());
    }

    /// <summary>Açık sembolün etkin fiyat alarmlarını kesikli turuncu çizgi olarak ekler.</summary>
    private void AddAlertLines(ScottPlot.Plot plot, List<ScottPlot.IPlottable> list)
    {
        var color = ScottPlot.Color.FromHex("#FF9800");
        foreach (var a in _alerts.Where(a => a.Enabled && a.Kind == AlertKind.Price && a.Symbol == _settings.Symbol && a.Level > 0))
        {
            var h = plot.Add.HorizontalLine(a.Level);
            h.Color = color;
            h.LineWidth = 1.2f;
            h.LinePattern = LinePattern.Dashed;
            h.Text = "🔔 " + DrawingGeometry.FormatPrice(a.Level);
            h.LabelOppositeAxis = true;
            h.LabelRotation = 0;
            h.LabelAlignment = Alignment.MiddleLeft;
            h.LabelBackgroundColor = color;
            h.LabelFontColor = ScottPlot.Colors.Black;
            h.ExcludeFromLegend = true;
            list.Add(h);
        }
    }
}

/// <summary>Ekranın sağ altında birkaç saniye görünen, odak çalmayan alarm bildirimi.</summary>
internal sealed class AlertToast : Form
{
    private static readonly List<AlertToast> Open = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 20000 };

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* TOOLWINDOW */; return cp; }
    }

    private AlertToast(AlertHit hit, Action onOpen)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(1);
        BackColor = Color.FromArgb(255, 152, 0);
        Font = new Font("Segoe UI", 9.5F);

        var body = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill,
            Padding = new Padding(12, 8, 12, 10),
            BackColor = Theme.IsDark ? Color.FromArgb(36, 38, 43) : Color.White
        };
        var fore = Theme.IsDark ? Color.FromArgb(230, 230, 232) : Color.FromArgb(31, 41, 55);
        var title = new Label
        {
            Text = $"🔔 Alarm  ·  {hit.TimeUtc.ToLocalTime():HH:mm:ss}", AutoSize = true, ForeColor = Color.FromArgb(230, 126, 0),
            Font = new Font("Segoe UI", 10F, FontStyle.Bold)
        };
        var text = new Label { Text = hit.Message, AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = fore, Margin = new Padding(3, 4, 3, 6) };
        var hint = new Label { Text = "Grafikte açmak için tıkla · kapatmak için sağ tıkla", AutoSize = true, ForeColor = Color.Gray, Font = new Font("Segoe UI", 8F) };
        body.Controls.Add(title);
        body.Controls.Add(text);
        body.Controls.Add(hint);
        Controls.Add(body);

        void Click(object? s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) onOpen();
            Close();
        }
        foreach (Control c in new Control[] { this, body, title, text, hint }) { c.MouseClick += Click; c.Cursor = Cursors.Hand; }
        _timer.Tick += (_, _) => Close();
        FormClosed += (_, _) => { _timer.Dispose(); Open.Remove(this); Restack(); };
    }

    public static void Show(Form owner, AlertHit hit, Action onOpen)
    {
        var t = new AlertToast(hit, onOpen);
        Open.Add(t);
        while (Open.Count > 5) Open[0].Close();
        t.Show();
        t._timer.Start();
        Restack();
    }

    private static void Restack()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        int y = area.Bottom - 12;
        for (int i = Open.Count - 1; i >= 0; i--)
        {
            var t = Open[i];
            y -= t.Height;
            t.Location = new Point(area.Right - t.Width - 12, y);
            y -= 8;
        }
    }
}

/// <summary>Alarm listesi: ekle, düzenle, sil, aç/kapat, son çalan alarmlar.</summary>
internal sealed class AlertListForm : Form
{
    private readonly MarketWatchForm _owner;
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9F)
    };

    public AlertListForm(MarketWatchForm owner)
    {
        _owner = owner;
        Text = "Alarmlar";
        Font = new Font("Segoe UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(980, 560);
        MinimumSize = new Size(700, 380);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "on", HeaderText = "Açık", FillWeight = 8 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "desc", HeaderText = "Alarm", FillWeight = 46, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "freq", HeaderText = "Sıklık", FillWeight = 14, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "last", HeaderText = "Son çalma", FillWeight = 16, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "count", HeaderText = "Sayı", FillWeight = 7, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "note", HeaderText = "Not", FillWeight = 20, ReadOnly = true });

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
        var btnNew = MarketWatchForm.AutoButton("➕ Yeni alarm");
        var btnEdit = MarketWatchForm.AutoButton("Düzenle");
        var btnDel = MarketWatchForm.AutoButton("Sil");
        var btnCopy = MarketWatchForm.AutoButton("Kopyala");
        var btnOpen = MarketWatchForm.AutoButton("Grafikte aç");
        var btnClearDone = MarketWatchForm.AutoButton("Kapalıları sil");
        var btnLogFile = MarketWatchForm.AutoButton("Günlük dosyası");
        bar.Controls.AddRange(new Control[] { btnNew, btnEdit, btnDel, btnCopy, btnOpen, btnClearDone, btnLogFile });

        var info = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, ForeColor = Theme.Muted, Padding = new Padding(6, 0, 6, 4),
            Text = "Fiyat alarmları anlık fiyatla ~10 sn'de bir, yüzde ve gösterge alarmları mum kapanışında kontrol edilir. " +
                   "Program açıkken tüm alarmlar arka planda izlenir (açık grafikten bağımsız)."
        };

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(_grid);
        var logLabel = new Label { Text = "Son çalan alarmlar:", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2, 4, 2, 2) };
        split.Panel2.Controls.Add(_log);
        split.Panel2.Controls.Add(logLabel);
        Controls.Add(split);
        Controls.Add(info);
        Controls.Add(bar);
        Load += (_, _) => split.SplitterDistance = Math.Max(120, split.Height - 150);

        btnNew.Click += (_, _) => _owner.NewAlert(null, this);
        btnEdit.Click += (_, _) => EditSelected();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex != 0) EditSelected(); };
        btnDel.Click += (_, _) =>
        {
            if (Selected() is not { } a) return;
            if (MessageBox.Show(this, $"Alarm silinsin mi?\n\n{a.Describe()}", "Alarmı sil", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Mutable.Remove(a);
            _owner.AlertsChanged();
        };
        btnCopy.Click += (_, _) =>
        {
            if (Selected() is not { } a) return;
            var copy = AlertEditForm.Clone(a);
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Enabled = true; copy.TriggerCount = 0; copy.LastTriggeredUtc = null; copy.LastTriggeredBar = null;
            using var dlg = new AlertEditForm(copy, isNew: true);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            Mutable.Add(dlg.Result);
            _owner.AlertsChanged();
        };
        btnOpen.Click += async (_, _) => { if (Selected() is { } a) await _owner.OpenSymbolForAlertAsync(a); };
        btnClearDone.Click += (_, _) =>
        {
            int n = Mutable.Count(a => !a.Enabled);
            if (n == 0) return;
            if (MessageBox.Show(this, $"{n} kapalı alarm silinsin mi?", "Kapalıları sil", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Mutable.RemoveAll(a => !a.Enabled);
            _owner.AlertsChanged();
        };
        btnLogFile.Click += (_, _) =>
        {
            try
            {
                if (!File.Exists(AlertStore.LogPath)) { MessageBox.Show(this, "Henüz çalan alarm yok.", "Günlük"); return; }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AlertStore.LogPath) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Günlük açılamadı"); }
        };

        // "Açık" kutusu tıklanınca hemen uygula
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += (_, e) =>
        {
            if (_refreshing || e.RowIndex < 0 || e.ColumnIndex != 0) return;
            if (_grid.Rows[e.RowIndex].Tag is not PriceAlert a) return;
            a.Enabled = _grid.Rows[e.RowIndex].Cells[0].Value is true;
            _owner.AlertsChanged();
        };

        LoadLogTail();
        RefreshList();
        Theme.Attach(this);
    }

    private List<PriceAlert> Mutable => (List<PriceAlert>)_owner.Alerts;
    private bool _refreshing;

    private PriceAlert? Selected() => _grid.CurrentRow?.Tag as PriceAlert;

    private void EditSelected()
    {
        if (Selected() is not { } a) return;
        using var dlg = new AlertEditForm(AlertEditForm.Clone(a), isNew: false);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        int i = Mutable.IndexOf(a);
        if (i >= 0) Mutable[i] = dlg.Result;
        _owner.AlertsChanged();
    }

    public void RefreshList()
    {
        if (IsDisposed) return;
        string? sel = Selected()?.Id;
        _refreshing = true;
        try
        {
            _grid.Rows.Clear();
            foreach (var a in _owner.Alerts.OrderByDescending(a => a.Enabled).ThenBy(a => a.Symbol).ThenBy(a => a.CreatedUtc))
            {
                int i = _grid.Rows.Add(a.Enabled, a.Describe(),
                    a.Frequency == AlertFrequency.Once ? "Bir kez" : "Tekrarlı",
                    a.LastTriggeredUtc?.ToLocalTime().ToString("dd.MM HH:mm:ss") ?? "—",
                    a.TriggerCount, a.Note);
                var row = _grid.Rows[i];
                row.Tag = a;
                if (!a.Enabled) row.DefaultCellStyle.ForeColor = Theme.Muted;
                if (a.Id == sel) { row.Selected = true; _grid.CurrentCell = row.Cells[1]; }
            }
        }
        finally { _refreshing = false; }
        Text = $"Alarmlar ({_owner.Alerts.Count(a => a.Enabled)} açık / {_owner.Alerts.Count})";
    }

    public void AppendLog(string line)
    {
        if (IsDisposed) return;
        _log.AppendText(line + Environment.NewLine);
    }

    private void LoadLogTail()
    {
        try
        {
            if (!File.Exists(AlertStore.LogPath)) return;
            var lines = File.ReadAllLines(AlertStore.LogPath);
            _log.Text = string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - 100))) + Environment.NewLine;
            _log.SelectionStart = _log.TextLength;
            _log.ScrollToCaret();
        }
        catch { }
    }
}

/// <summary>Tek bir alarmı ekleme / düzenleme penceresi.</summary>
internal sealed class AlertEditForm : Form
{
    private static readonly (Comparator Op, string Text)[] PriceOps =
    {
        (Comparator.CrossesAbove, "yukarı keserse"),
        (Comparator.CrossesBelow, "aşağı keserse"),
        (Comparator.Above, "üstündeyse"),
        (Comparator.Below, "altındaysa"),
    };

    private readonly TextBox _symbol = new() { Width = 130, CharacterCasing = CharacterCasing.Upper };
    private readonly ComboBox _interval = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ComboBox _op = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly TextBox _level = new() { Width = 140 };
    private readonly NumericUpDown _movePct = new() { Minimum = 0.1m, Maximum = 1000, DecimalPlaces = 2, Increment = 0.5m, Width = 80 };
    private readonly NumericUpDown _lookback = new() { Minimum = 1, Maximum = 500, Width = 70 };
    private readonly Label _condText = new() { AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(3, 6, 3, 3) };
    private readonly ComboBox _freq = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly TextBox _note = new() { Width = 360 };
    private readonly CheckBox _telegram = new() { Text = "Telegram'a da gönder (Telegram ayarları açıksa)", AutoSize = true };
    private readonly FlowLayoutPanel _pricePanel, _movePanel, _condPanel;
    private Condition? _condition;
    private readonly PriceAlert _src;

    public PriceAlert Result { get; private set; }

    public AlertEditForm(PriceAlert a, bool isNew)
    {
        _src = a;
        Result = a;
        Text = isNew ? "Yeni alarm" : "Alarmı düzenle";
        Font = new Font("Segoe UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false; MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);

        foreach (var n in MarketWatchForm.IntervalNames) _interval.Items.Add(n);
        if (!_interval.Items.Contains(a.Interval)) _interval.Items.Add(a.Interval);
        _kind.Items.AddRange(new object[] { "Fiyat seviyesi (anlık)", "Yüzde hareket (mum kapanışında)", "Gösterge koşulu (mum kapanışında)" });
        foreach (var (_, t) in PriceOps) _op.Items.Add(t);
        _freq.Items.AddRange(new object[] { "Bir kez (çalınca kapanır)", "Tekrarlı (her mumda en fazla bir kez)" });

        var grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Fill };
        Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(3, 7, 8, 3) };
        FlowLayoutPanel Row(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
            f.Controls.AddRange(cs);
            return f;
        }

        grid.Controls.Add(L("Sembol / zaman dilimi:"));
        grid.Controls.Add(Row(_symbol, _interval));
        grid.Controls.Add(L("Alarm türü:"));
        grid.Controls.Add(_kind);

        _pricePanel = Row(L("Fiyat"), _op, _level);
        var btnCond = MarketWatchForm.AutoButton("Koşulu düzenle...");
        btnCond.Click += (_, _) => EditCondition();
        _movePanel = Row(L("Son"), _lookback, L("mumda en az %"), _movePct, L("yükselir ya da düşerse"));
        _condPanel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        _condPanel.Controls.Add(_condText);
        _condPanel.Controls.Add(btnCond);

        grid.Controls.Add(L("Koşul:"));
        var condHost = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        condHost.Controls.AddRange(new Control[] { _pricePanel, _movePanel, _condPanel });
        grid.Controls.Add(condHost);
        grid.Controls.Add(L("Sıklık:"));
        grid.Controls.Add(_freq);
        grid.Controls.Add(L("Not:"));
        grid.Controls.Add(_note);
        grid.Controls.Add(new Label());
        grid.Controls.Add(_telegram);

        var btnOk = new Button { Text = "Kaydet", AutoSize = true, MinimumSize = new Size(90, 30) };
        var btnCancel = new Button { Text = "İptal", AutoSize = true, MinimumSize = new Size(90, 30), DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Padding = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(btnCancel);
        buttons.Controls.Add(btnOk);
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        var root = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.Add(grid);
        root.Controls.Add(buttons);
        Controls.Add(root);

        // değerler
        _symbol.Text = a.Symbol;
        _interval.SelectedItem = a.Interval;
        _kind.SelectedIndex = (int)a.Kind;
        _op.SelectedIndex = Math.Max(0, Array.FindIndex(PriceOps, x => x.Op == a.Op));
        _level.Text = a.Level.ToString("0.########", CultureInfo.CurrentCulture);
        _movePct.Value = Math.Clamp((decimal)a.MovePct, _movePct.Minimum, _movePct.Maximum);
        _lookback.Value = Math.Clamp(a.LookbackBars, 1, 500);
        _condition = a.Condition ?? new Condition
        {
            Left = Operand.Of(IndicatorKind.Rsi, 14),
            Op = Comparator.CrossesAbove,
            Right = Operand.Const(70)
        };
        _freq.SelectedIndex = (int)a.Frequency;
        _note.Text = a.Note;
        _telegram.Checked = a.SendTelegram;
        UpdateCondText();
        _kind.SelectedIndexChanged += (_, _) => UpdateKind();
        UpdateKind();

        btnOk.Click += (_, _) => { if (TryBuild(out var r, out var err)) { Result = r; DialogResult = DialogResult.OK; } else MessageBox.Show(this, err, "Alarm", MessageBoxButtons.OK, MessageBoxIcon.Warning); };
        Theme.Attach(this);
    }

    private void UpdateKind()
    {
        _pricePanel.Visible = _kind.SelectedIndex == 0;
        _movePanel.Visible = _kind.SelectedIndex == 1;
        _condPanel.Visible = _kind.SelectedIndex == 2;
    }

    private void UpdateCondText() => _condText.Text = _condition?.Describe() ?? "(koşul yok)";

    private void EditCondition()
    {
        using var dlg = new ConditionDialog(_condition ?? new Condition());
        if (dlg.ShowDialog(this) == DialogResult.OK) { _condition = dlg.Result; UpdateCondText(); }
    }

    private bool TryBuild(out PriceAlert r, out string error)
    {
        r = Clone(_src);
        error = "";
        string sym = _symbol.Text.Trim().ToUpperInvariant();
        if (sym.Length < 3) { error = "Sembol gir (ör. BTCUSDT)."; return false; }
        r.Symbol = sym;
        r.Interval = (string?)_interval.SelectedItem ?? "1h";
        r.Kind = (AlertKind)Math.Max(0, _kind.SelectedIndex);
        r.Frequency = (AlertFrequency)Math.Max(0, _freq.SelectedIndex);
        r.Note = _note.Text.Trim();
        r.SendTelegram = _telegram.Checked;
        switch (r.Kind)
        {
            case AlertKind.Price:
                string txt = _level.Text.Trim();
                if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.CurrentCulture, out double lv) &&
                    !double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out lv) || lv <= 0)
                { error = "Geçerli bir fiyat seviyesi gir."; return false; }
                r.Level = lv;
                r.Op = PriceOps[Math.Max(0, _op.SelectedIndex)].Op;
                break;
            case AlertKind.PercentMove:
                r.MovePct = (double)_movePct.Value;
                r.LookbackBars = (int)_lookback.Value;
                break;
            case AlertKind.Indicator:
                if (_condition == null) { error = "Bir gösterge koşulu seç."; return false; }
                r.Condition = _condition;
                break;
        }
        // düzenlenen alarm yeniden kurulur
        r.Enabled = true;
        r.LastTriggeredBar = null;
        return true;
    }

    public static PriceAlert Clone(PriceAlert a)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(a);
        return System.Text.Json.JsonSerializer.Deserialize<PriceAlert>(json)!;
    }
}
