using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace StratejiSearche;

/// <summary>
/// Kurulu uygulamanın sürüm kontrolü ve otomatik güncellemesi (Velopack).
/// Visual Studio'dan çalışırken (kurulu değilken) hiçbir şey yapmaz.
///
/// Güncelleme kaynağı sırasıyla:
///   1) %AppData%\StratejiSearche\update-source.txt dosyasının ilk satırı
///      (bir klasör yolu, bir https adresi ya da https://github.com/kullanici/depo; http:// reddedilir)
///   2) Varsayılan: GitHub Releases (release.ps1 buraya yayınlar)
/// </summary>
internal static class UpdateService
{
    public const string DefaultFeed = "https://github.com/ejderyaKilcigi/StratejiSearche";

    static readonly string SourceFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "update-source.txt");

    /// <summary>Ekranda gösterilecek sürüm ("1.2.3" ya da kurulu değilse "geliştirme").</summary>
    public static string CurrentVersionText
    {
        get
        {
            try
            {
                var mgr = CreateManager();
                if (mgr.IsInstalled && mgr.CurrentVersion is { } v) return v.ToString();
            }
            catch { }
            var asm = Assembly.GetExecutingAssembly().GetName().Version;
            return asm is null ? "geliştirme" : $"{asm.Major}.{asm.Minor}.{asm.Build} (geliştirme)";
        }
    }

    public static string FeedLocation
    {
        get
        {
            try
            {
                if (File.Exists(SourceFile))
                {
                    var line = File.ReadLines(SourceFile).Select(l => l.Trim())
                        .FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
                    if (!string.IsNullOrEmpty(line)) return Environment.ExpandEnvironmentVariables(line);
                }
            }
            catch { }
            return DefaultFeed;
        }
    }

    static UpdateManager CreateManager()
    {
        var feed = FeedLocation;
        // Şifresiz (http://) kaynak kabul edilmez: araya giren biri sahte güncelleme paketi verebilirdi
        if (feed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Güncelleme kaynağı şifresiz (http://). Yalnızca https:// adresi ya da yerel klasör kullanılabilir.");
        IUpdateSource source = feed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            ? new GithubSource(feed, accessToken: null, prerelease: false)
            : feed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? new SimpleWebSource(feed)
                : new SimpleFileSource(new DirectoryInfo(feed));
        return new UpdateManager(source);
    }

    /// <summary>
    /// Açılışta çağrılır. Yeni sürüm varsa kullanıcıya sorar; onaylanırsa indirir,
    /// uygulamayı kapatıp günceller ve yeniden başlatır (bu durumda geri dönmez).
    /// Kontrol başarısız olursa sessizce devam eder.
    /// </summary>
    public static void CheckAtStartup()
    {
        UpdateManager mgr;
        try
        {
            mgr = CreateManager();
            if (!mgr.IsInstalled) return; // Visual Studio'dan çalışıyor
        }
        catch { return; }

        UpdateInfo? info;
        try
        {
            var check = Task.Run(() => mgr.CheckForUpdatesAsync());
            if (!check.Wait(TimeSpan.FromSeconds(8))) return;
            info = check.Result;
        }
        catch { return; }
        if (info is not null) PromptAndApply(mgr, info, null);
    }

    /// <summary>"Güncellemeyi kontrol et" düğmesi: sonucu her durumda kullanıcıya bildirir.</summary>
    public static async Task CheckManualAsync(IWin32Window? owner)
    {
        UpdateManager mgr;
        try { mgr = CreateManager(); }
        catch (Exception ex) { Info(owner, "Güncelleme kaynağına ulaşılamadı.\n\n" + ex.Message, MessageBoxIcon.Warning); return; }
        if (!mgr.IsInstalled)
        {
            Info(owner, "Program Visual Studio'dan (kurulu olmadan) çalışıyor; güncelleme yalnızca kurulu sürümde yapılır.",
                MessageBoxIcon.Information);
            return;
        }

        UpdateInfo? info;
        try { info = await mgr.CheckForUpdatesAsync(); }
        catch (Exception ex) { Info(owner, "Güncelleme kontrol edilemedi. İnternet bağlantını kontrol et.\n\n" + ex.Message, MessageBoxIcon.Warning); return; }

        if (info is null)
            Info(owner, $"En güncel sürümü kullanıyorsun (v{mgr.CurrentVersion}).", MessageBoxIcon.Information);
        else
            PromptAndApply(mgr, info, owner);
    }

    static void Info(IWin32Window? owner, string text, MessageBoxIcon icon) =>
        MessageBox.Show(owner, text, "Güncelleme", MessageBoxButtons.OK, icon);

    static void PromptAndApply(UpdateManager mgr, UpdateInfo info, IWin32Window? owner)
    {
        var newVer = info.TargetFullRelease.Version;
        var notes = info.TargetFullRelease.NotesMarkdown;
        var msg = $"StratejiSearche için yeni bir sürüm var.\n\n" +
                  $"Kurulu sürüm:  {mgr.CurrentVersion}\nYeni sürüm:     {newVer}\n" +
                  (string.IsNullOrWhiteSpace(notes) ? "" : $"\nYenilikler:\n{Trim(notes, 600)}\n") +
                  "\nŞimdi güncellensin mi? (Ayarların, stratejilerin ve cüzdanın korunur.)";
        if (MessageBox.Show(owner, msg, "Güncelleme var", MessageBoxButtons.YesNo, MessageBoxIcon.Information)
            != DialogResult.Yes) return;

        using var form = new UpdateProgressForm(newVer.ToString());
        Exception? error = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                await mgr.DownloadUpdatesAsync(info, p => form.SetProgress(p));
                form.SetText("Kuruluyor, program yeniden açılacak...");
                mgr.ApplyUpdatesAndRestart(info.TargetFullRelease);
            }
            catch (Exception ex) { error = ex; }
            form.Close();
        };
        form.ShowDialog(owner);
        if (error is not null)
            MessageBox.Show(owner, "Güncelleme yapılamadı, mevcut sürümle devam ediliyor.\n\n" + error.Message,
                "Güncelleme", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    static string Trim(string s, int max) => s.Length <= max ? s.Trim() : s[..max].Trim() + " ...";

    sealed class UpdateProgressForm : Form
    {
        readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 22, Maximum = 100 };
        readonly Label _lbl = new() { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleLeft };

        public UpdateProgressForm(string version)
        {
            Text = "Güncelleniyor";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            ControlBox = false;
            ClientSize = new Size(380, 70);
            Padding = new Padding(12, 8, 12, 8);
            _lbl.Text = $"Sürüm {version} indiriliyor...";
            Controls.Add(_bar);
            Controls.Add(_lbl);
        }

        public void SetProgress(int p) => BeginInvoke(() => _bar.Value = Math.Clamp(p, 0, 100));
        public void SetText(string t) => BeginInvoke(() => _lbl.Text = t);
    }
}
