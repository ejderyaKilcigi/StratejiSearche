using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>
/// Telegram ayarlarını %AppData%\StratejiSearche\telegram.json dosyasında saklar.
/// Bot token düz metin olarak yazılmaz: Windows DPAPI ile yalnızca bu Windows kullanıcısının çözebileceği şekilde şifrelenir.
/// </summary>
public static class TelegramSettingsStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StratejiSearche.Telegram.v1");

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "telegram.json");

    private class Stored
    {
        public bool Enabled { get; set; }
        public string EncryptedToken { get; set; } = "";
        public string ChatId { get; set; } = "";
        public bool SendSignals { get; set; } = true;
        public bool SendOpens { get; set; } = true;
        public bool SendCloses { get; set; } = true;
        public bool SendWarnings { get; set; } = true;
    }

    public static TelegramOptions Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new TelegramOptions();
            var s = JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath)) ?? new Stored();
            string token = "";
            if (!string.IsNullOrEmpty(s.EncryptedToken))
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(s.EncryptedToken), Entropy, DataProtectionScope.CurrentUser);
                token = Encoding.UTF8.GetString(bytes);
            }
            return new TelegramOptions
            {
                Enabled = s.Enabled, BotToken = token, ChatId = s.ChatId,
                SendSignals = s.SendSignals, SendOpens = s.SendOpens, SendCloses = s.SendCloses, SendWarnings = s.SendWarnings
            };
        }
        catch
        {
            // Bozuk dosya ya da başka kullanıcıya ait şifre: ayarları boş başlat
            return new TelegramOptions();
        }
    }

    public static void Save(TelegramOptions o)
    {
        var s = new Stored
        {
            Enabled = o.Enabled,
            ChatId = o.ChatId.Trim(),
            SendSignals = o.SendSignals, SendOpens = o.SendOpens, SendCloses = o.SendCloses, SendWarnings = o.SendWarnings,
            EncryptedToken = string.IsNullOrWhiteSpace(o.BotToken) ? "" : Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(o.BotToken.Trim()), Entropy, DataProtectionScope.CurrentUser))
        };
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>Telegram bildirim ayarları penceresi.</summary>
public class TelegramSettingsForm : Form
{
    private readonly CheckBox _enabled = new() { Text = "Telegram bildirimlerini aç", AutoSize = true };
    private readonly TextBox _token = new() { Width = 380, UseSystemPasswordChar = true };
    private readonly CheckBox _showToken = new() { Text = "Göster", AutoSize = true };
    private readonly TextBox _chat = new() { Width = 200 };
    private readonly CheckBox _sig = new() { Text = "Sinyaller", AutoSize = true };
    private readonly CheckBox _open = new() { Text = "Açılan pozisyonlar", AutoSize = true };
    private readonly CheckBox _close = new() { Text = "Kapanan pozisyonlar", AutoSize = true };
    private readonly CheckBox _warn = new() { Text = "Uyarılar (veri hatası, bakiye sıfırlandı)", AutoSize = true };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(560, 0) };

    public TelegramSettingsForm()
    {
        Text = "Telegram Bildirim Ayarları";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var help = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Text = "1) Telegram'da @BotFather ile /newbot yazıp bir bot oluştur ve verdiği token'ı aşağıya yapıştır.\n" +
                   "2) Kendi botuna Telegram'dan /start yaz, sonra 'Chat ID'yi bul'a bas.\n" +
                   "3) 'Test mesajı gönder' ile dene ve kaydet.\n" +
                   "Token bu bilgisayarda Windows şifrelemesiyle saklanır. Bot sadece bildirim gönderir, borsaya emir göndermez."
        };

        var btnFind = new Button { Text = "Chat ID'yi bul", AutoSize = true };
        var btnTest = new Button { Text = "Test mesajı gönder", AutoSize = true };
        var btnSave = new Button { Text = "Kaydet", Width = 90, DialogResult = DialogResult.OK };
        var btnCancel = new Button { Text = "İptal", Width = 90, DialogResult = DialogResult.Cancel };

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        grid.Controls.Add(new Label { Text = "Bot token:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, 0);
        grid.Controls.Add(Row(_token, _showToken), 1, 0);
        grid.Controls.Add(new Label { Text = "Chat ID:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, 1);
        grid.Controls.Add(Row(_chat, btnFind), 1, 1);
        grid.Controls.Add(new Label { Text = "Gönderilecekler:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, 2);
        var kinds = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        kinds.Controls.AddRange(new Control[] { _sig, _open, _close, _warn });
        grid.Controls.Add(kinds, 1, 2);

        var buttons = Row(btnTest, btnSave, btnCancel);
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
        root.Controls.AddRange(new Control[] { help, _enabled, grid, buttons, _result });
        Controls.Add(root);
        AcceptButton = btnSave;
        CancelButton = btnCancel;

        var o = TelegramSettingsStore.Load();
        _enabled.Checked = o.Enabled;
        _token.Text = o.BotToken;
        _chat.Text = o.ChatId;
        _sig.Checked = o.SendSignals;
        _open.Checked = o.SendOpens;
        _close.Checked = o.SendCloses;
        _warn.Checked = o.SendWarnings;

        _showToken.CheckedChanged += (_, _) => _token.UseSystemPasswordChar = !_showToken.Checked;
        btnFind.Click += async (_, _) => await FindChatAsync(btnFind);
        btnTest.Click += async (_, _) => await TestAsync(btnTest);
        btnSave.Click += (_, _) =>
        {
            var opts = Current();
            if (opts.Enabled && !opts.IsConfigured)
            {
                MessageBox.Show(this, "Bildirimleri açmak için bot token ve Chat ID gerekli.");
                DialogResult = DialogResult.None;
                return;
            }
            TelegramSettingsStore.Save(opts);
        };
        Theme.Attach(this);
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        p.Controls.AddRange(controls);
        return p;
    }

    private TelegramOptions Current() => new()
    {
        Enabled = _enabled.Checked,
        BotToken = _token.Text.Trim(),
        ChatId = _chat.Text.Trim(),
        SendSignals = _sig.Checked,
        SendOpens = _open.Checked,
        SendCloses = _close.Checked,
        SendWarnings = _warn.Checked
    };

    private async Task FindChatAsync(Button b)
    {
        if (string.IsNullOrWhiteSpace(_token.Text)) { Show("Önce bot token'ı gir.", false); return; }
        b.Enabled = false;
        try
        {
            var chats = await TelegramNotifier.FindChatsAsync(_token.Text);
            if (chats.Count == 0)
            {
                Show("Sohbet bulunamadı. Telegram'da kendi botunu açıp /start yaz, sonra tekrar dene.", false);
                return;
            }
            _chat.Text = chats[^1].ChatId;
            Show(chats.Count == 1
                ? $"Bulundu: {chats[0].Name} ({chats[0].ChatId})"
                : "Birden fazla sohbet bulundu, en sonuncusu seçildi: " +
                  string.Join(", ", chats.Select(c => $"{c.Name} ({c.ChatId})")), true);
        }
        catch (Exception ex) { Show("Hata: " + ex.Message.Replace(_token.Text.Trim(), "***"), false); }
        finally { b.Enabled = true; }
    }

    private async Task TestAsync(Button b)
    {
        var o = Current();
        if (!o.IsConfigured) { Show("Bot token ve Chat ID gerekli.", false); return; }
        b.Enabled = false;
        try
        {
            await using var n = new TelegramNotifier(o.BotToken, o.ChatId);
            var (ok, err) = await n.SendNowAsync("✅ StratejiSearche test mesajı. Paper trading bildirimleri bu sohbete gelecek.");
            Show(ok ? "Test mesajı gönderildi. Telegram'ı kontrol et." : "Gönderilemedi: " + err, ok);
        }
        finally { b.Enabled = true; }
    }

    private void Show(string text, bool ok)
    {
        _result.ForeColor = ok ? Theme.Positive : Theme.Negative;
        _result.Text = text;
    }
}
