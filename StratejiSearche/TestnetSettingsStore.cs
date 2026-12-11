using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StratejiSearche.Core;

namespace StratejiSearche;

public class TestnetOptions
{
    public string ApiKey { get; set; } = "";
    public string ApiSecret { get; set; } = "";
    public string Host { get; set; } = TestnetHosts.Demo;
    /// <summary>İşlem başına teminat (USDT). Pozisyon büyüklüğü = teminat × kaldıraç.</summary>
    public decimal MarginUsdt { get; set; } = 100m;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret);
}

/// <summary>
/// Binance test ortamı ayarlarını %AppData%\StratejiSearche\testnet.json dosyasında saklar.
/// API anahtarı ve gizli anahtar düz metin yazılmaz: Windows DPAPI ile yalnızca bu Windows kullanıcısı çözebilir.
/// </summary>
public static class TestnetSettingsStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StratejiSearche.Testnet.v1");

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "testnet.json");

    private class Stored
    {
        public string EncryptedKey { get; set; } = "";
        public string EncryptedSecret { get; set; } = "";
        public string Host { get; set; } = TestnetHosts.Demo;
        public decimal MarginUsdt { get; set; } = 100m;
    }

    private static string Protect(string v) => string.IsNullOrWhiteSpace(v) ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(v.Trim()), Entropy, DataProtectionScope.CurrentUser));

    private static string Unprotect(string v) => string.IsNullOrEmpty(v) ? "" :
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(v), Entropy, DataProtectionScope.CurrentUser));

    public static TestnetOptions Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new TestnetOptions();
            var s = JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath)) ?? new Stored();
            return new TestnetOptions
            {
                ApiKey = Unprotect(s.EncryptedKey),
                ApiSecret = Unprotect(s.EncryptedSecret),
                Host = TestnetHosts.IsAllowed(s.Host) ? s.Host : TestnetHosts.Demo,
                MarginUsdt = s.MarginUsdt > 0 ? s.MarginUsdt : 100m
            };
        }
        catch
        {
            return new TestnetOptions();
        }
    }

    public static void Save(TestnetOptions o)
    {
        var s = new Stored
        {
            EncryptedKey = Protect(o.ApiKey),
            EncryptedSecret = Protect(o.ApiSecret),
            Host = TestnetHosts.IsAllowed(o.Host) ? o.Host : TestnetHosts.Demo,
            MarginUsdt = o.MarginUsdt
        };
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>Testnet API anahtarı ayar penceresi. Yalnızca test ortamı anahtarı girilmelidir.</summary>
public class TestnetSettingsForm : Form
{
    private readonly TextBox _key = new() { Width = 420, UseSystemPasswordChar = true };
    private readonly TextBox _secret = new() { Width = 420, UseSystemPasswordChar = true };
    private readonly CheckBox _show = new() { Text = "Göster", AutoSize = true };
    private readonly ComboBox _host = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly NumericUpDown _margin = new() { Minimum = 5, Maximum = 1_000_000, DecimalPlaces = 2, Increment = 10, Width = 110, ThousandsSeparator = true };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(560, 0) };

    public TestnetSettingsForm()
    {
        Text = "Binance Testnet ayarları";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var o = TestnetSettingsStore.Load();
        _key.Text = o.ApiKey;
        _secret.Text = o.ApiSecret;
        _host.Items.Add($"{TestnetHosts.Demo}  (Demo Trading, önerilen)");
        _host.Items.Add($"{TestnetHosts.LegacyTestnet}  (eski testnet)");
        _host.SelectedIndex = o.Host == TestnetHosts.LegacyTestnet ? 1 : 0;
        _margin.Value = Math.Clamp(o.MarginUsdt, _margin.Minimum, _margin.Maximum);

        var info = new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Theme.Muted,
            Text = "Yalnızca TEST ortamı anahtarı gir (demo.binance.com → Demo Trading API; vadeli işlem izni açık olmalı). " +
                   "Program sadece yukarıdaki test adreslerine bağlanır, gerçek hesaba emir gönderemez. " +
                   "Anahtarlar bu bilgisayarda Windows şifrelemesiyle saklanır, hiçbir günlüğe yazılmaz."
        };

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        void Row(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 8, 0) });
            grid.Controls.Add(c);
        }
        Row("API anahtarı:", _key);
        Row("Gizli anahtar:", _secret);
        Row("", _show);
        Row("Ortam:", _host);
        Row("İşlem başına teminat (USDT):", _margin);

        var btnTest = MarketWatchForm.AutoButton("Bağlantıyı dene");
        var btnOk = MarketWatchForm.AutoButton("Kaydet");
        var btnCancel = MarketWatchForm.AutoButton("İptal");
        btnOk.DialogResult = DialogResult.OK;
        btnCancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange(new Control[] { btnTest, btnOk, btnCancel });

        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.AddRange(new Control[] { info, grid, _result, buttons });
        Controls.Add(root);
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        _show.CheckedChanged += (_, _) => { _key.UseSystemPasswordChar = _secret.UseSystemPasswordChar = !_show.Checked; };
        btnOk.Click += (_, _) => TestnetSettingsStore.Save(Current());
        btnTest.Click += async (_, _) => await TestAsync(btnTest);
        Theme.Attach(this);
    }

    private TestnetOptions Current() => new()
    {
        ApiKey = _key.Text.Trim(),
        ApiSecret = _secret.Text.Trim(),
        Host = _host.SelectedIndex == 1 ? TestnetHosts.LegacyTestnet : TestnetHosts.Demo,
        MarginUsdt = _margin.Value
    };

    private async Task TestAsync(Button b)
    {
        var o = Current();
        if (!o.IsConfigured) { _result.ForeColor = Theme.Negative; _result.Text = "Anahtar ve gizli anahtarı gir."; return; }
        b.Enabled = false;
        _result.ForeColor = Theme.Muted;
        _result.Text = "Bağlanılıyor...";
        try
        {
            using var client = new BinanceTestnetClient(o.ApiKey, o.ApiSecret, o.Host);
            var bal = await client.GetBalanceAsync(CancellationToken.None);
            _result.ForeColor = Theme.Positive;
            _result.Text = $"Bağlantı başarılı ({client.Host}). Test bakiyesi: {bal.WalletBalance:N2} USDT, kullanılabilir {bal.AvailableBalance:N2} USDT.";
        }
        catch (Exception ex)
        {
            _result.ForeColor = Theme.Negative;
            _result.Text = "Bağlanılamadı: " + ex.Message;
        }
        finally { b.Enabled = true; }
    }
}
