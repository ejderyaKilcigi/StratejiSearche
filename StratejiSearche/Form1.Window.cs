using StratejiSearche.Core;
namespace StratejiSearche;

/// <summary>
/// Strateji Laboratuvarı penceresinin açılıp kapanması. Uygulamanın ana penceresi Piyasa Takibi'dir;
/// laboratuvar oradaki düğmeyle açılır. Kapatma düğmesi pencereyi gizler (paper trading ve sonuçlar sürer),
/// uygulama kapanırken gerçekten kapanır.
/// </summary>
public partial class Form1
{
    private static Form1? _instance;
    private bool _allowClose;

    /// <summary>Laboratuvarı açar. symbol / interval verilirse o sembol ve zaman dilimi seçilir (Piyasa Takibi'nden geçiş).</summary>
    public static void ShowSingle(string? symbol = null, string? interval = null)
    {
        if (_instance == null || _instance.IsDisposed)
        {
            _instance = new Form1();
            _instance.ApplyRequest(symbol, interval);
            _instance.Show();
            return;
        }
        _instance.ApplyRequest(symbol, interval);
        if (!_instance.Visible) _instance.Show();
        if (_instance.WindowState == FormWindowState.Minimized) _instance.WindowState = FormWindowState.Normal;
        _instance.Activate();
    }

    private void ApplyRequest(string? symbol, string? interval)
    {
        if (symbol == null) return;
        SetSymbol(symbol);
        if (interval != null && Intervals.ContainsKey(interval)) cmbInterval.SelectedItem = interval;
        ShowBacktestPage(_tabPrice);
        lblStatus.Text = $"{symbol} {cmbInterval.SelectedItem} seçildi. Test için F5 ya da 'Testi Çalıştır'.";
    }

    // ---------------------------------------------------------------- ayarları hatırla

    private void RestoreLabSettings()
    {
        var s = LabSettings.Load();
        SetSymbol(s.Symbol);
        if (Intervals.ContainsKey(s.Interval)) cmbInterval.SelectedItem = s.Interval;
        static decimal Clamp(NumericUpDown n, decimal v) => Math.Clamp(v, n.Minimum, n.Maximum);
        numDays.Value = Clamp(numDays, s.Days);
        numLev.Value = Clamp(numLev, s.Leverage);
        numSl.Value = Clamp(numSl, s.StopLoss);
        numTp.Value = Clamp(numTp, s.TakeProfit);
        numFunding.Value = Clamp(numFunding, s.Funding);
        numFee.Value = Clamp(numFee, s.Fee);
        numSlip.Value = Clamp(numSlip, s.Slippage);
        numPaperCapital.Value = Clamp(numPaperCapital, s.PaperCapital);
        chkLong.Checked = s.Long;
        chkShort.Checked = s.Short;
        if (s.Strategy != null)
            foreach (var item in cmbStrategy.Items)
                if (item is StrategyDefinition d && d.Name == s.Strategy) { cmbStrategy.SelectedItem = item; break; }
        if (s.MainTab >= 0 && s.MainTab < _mainTabs.TabCount) _mainTabs.SelectedIndex = s.MainTab;
        if (s.BacktestTab >= 0 && s.BacktestTab < _backtestTabs.TabCount) _backtestTabs.SelectedIndex = s.BacktestTab;
        if (s.OptimizationTab >= 0 && s.OptimizationTab < _optTabs.TabCount) _optTabs.SelectedIndex = s.OptimizationTab;

        if (s.Bounds is { Length: 4 } b && b[2] >= 600 && b[3] >= 400)
        {
            var r = new Rectangle(b[0], b[1], b[2], b[3]);
            // pencere artık bağlı olmayan bir ekranda kalmasın
            if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r)))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
            }
        }
        if (s.Maximized) WindowState = FormWindowState.Maximized;
    }

    private void SaveLabSettings()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        new LabSettings
        {
            Symbol = NormalizeSymbol(cmbSymbol.Text) is { Length: > 0 } sym ? sym : "BTCUSDT",
            Interval = cmbInterval.SelectedItem as string ?? "1h",
            Days = (int)numDays.Value,
            Strategy = (cmbStrategy.SelectedItem as StrategyDefinition)?.Name,
            Leverage = numLev.Value,
            StopLoss = numSl.Value,
            TakeProfit = numTp.Value,
            Funding = numFunding.Value,
            Fee = numFee.Value,
            Slippage = numSlip.Value,
            Long = chkLong.Checked,
            Short = chkShort.Checked,
            PaperCapital = numPaperCapital.Value,
            MainTab = _mainTabs.SelectedIndex,
            BacktestTab = _backtestTabs.SelectedIndex,
            OptimizationTab = _optTabs.SelectedIndex,
            Bounds = new[] { b.X, b.Y, b.Width, b.Height },
            Maximized = WindowState == FormWindowState.Maximized
        }.Save();
    }

    /// <summary>Uygulama kapanırken çağrılır: laboratuvar açıksa temizlik yapılarak kapatılır.</summary>
    public static void CloseForExit()
    {
        if (_instance == null || _instance.IsDisposed) return;
        _instance._allowClose = true;
        _instance.Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveLabSettings();
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            // Sadece gizle: çalışan paper trading ve backtest sonuçları kaybolmasın
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }
}
