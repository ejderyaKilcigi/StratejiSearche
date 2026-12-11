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

    public static void ShowSingle()
    {
        if (_instance == null || _instance.IsDisposed)
        {
            _instance = new Form1();
            _instance.Show();
            return;
        }
        if (!_instance.Visible) _instance.Show();
        if (_instance.WindowState == FormWindowState.Minimized) _instance.WindowState = FormWindowState.Normal;
        _instance.Activate();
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
