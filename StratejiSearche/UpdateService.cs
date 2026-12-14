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
///      (bir klasör yolu, bir https adresi ya da https://github.com/kullanici/depo)
///   2) Varsayılan: %USERPROFILE%\StratejiSearche-Surumler  (release.ps1 buraya yayınlar)
/// </summary>
internal static class UpdateService
{
    public static readonly string DefaultFeed =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "StratejiSearche-Surumler");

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
        IUpdateSource source = feed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            ? new GithubSource(feed, accessToken: null, prerelease: false)
            : feed.StartsWith("http", StringComparison.OrdinalIgnoreCase)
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

        // Önceki oturumda indirilmiş ama uygulanmamış bir güncelleme varsa onu öner
        UpdateInfo? info = null;
        try
        {
            var check = Task.Run(() => mgr.CheckForUpdatesAsync());
            if (!check.Wait(TimeSpan.FromSeconds(8))) return;
            info = check.Result;
        }
        catch { return; }
        if (info is null) return;

        var newVer = info.TargetFullRelease.Version;
        var notes = info.TargetFullRelease.NotesMarkdown;
        var msg = $"StratejiSearche için yeni bir sürüm var.\n\n" +
                  $"Kurulu sürüm:  {mgr.CurrentVersion}\nYeni sürüm:     {newVer}\n" +
                  (string.IsNullOrWhiteSpace(notes) ? "" : $"\nYenilikler:\n{Trim(notes, 600)}\n") +
                  "\nŞimdi güncellensin mi? (Ayarların, stratejilerin ve cüzdanın korunur.)";
        if (MessageBox.Show(msg, "Güncelleme var", MessageBoxButtons.YesNo, MessageBoxIcon.Information)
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
        form.ShowDialog();
        if (error is not null)
            MessageBox.Show("Güncelleme yapılamadı, mevcut sürümle devam ediliyor.\n\n" + error.Message,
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
