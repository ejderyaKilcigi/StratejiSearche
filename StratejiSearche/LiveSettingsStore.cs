using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StratejiSearche.Core;

namespace StratejiSearche;

public class LiveOptions
{
    public LiveExchange Exchange { get; set; } = LiveExchange.Binance;
    public LiveMarket Market { get; set; } = LiveMarket.Futures;
    /// <summary>OKX demo hesabı (gerçek para yok).</summary>
    public bool OkxDemo { get; set; }

    public string BinanceKey { get; set; } = "";
    public string BinanceSecret { get; set; } = "";
    public string OkxKey { get; set; } = "";
    public string OkxSecret { get; set; } = "";
    public string OkxPassphrase { get; set; } = "";

    /// <summary>İşlem başına teminat (USDT). Pozisyon = teminat × kaldıraç (spotta kaldıraç 1).</summary>
    public decimal MarginUsdt { get; set; } = 20m;
    /// <summary>Tek pozisyonun en büyük değeri (USDT). Bunu aşan emir gönderilmez.</summary>
    public decimal MaxPositionUsdt { get; set; } = 100m;
    /// <summary>Aynı anda çalışan bütün canlı işlemlerin toplam pozisyon değeri (USDT). Ayarlanmamışsa tek pozisyon sınırına eşittir.</summary>
    public decimal MaxTotalUsdt { get; set; } = 100m;
    public int MaxLeverage { get; set; } = 3;
    public int MaxOrdersPerDay { get; set; } = 20;

    /// <summary>Gerçek hesaba emir gönderme izni. Ayar penceresinde yazılı onayla açılır.</summary>
    public bool LiveEnabled { get; set; }

    /// <summary>Spotta programın aldığı miktarlar (borsa:piyasa:sembol → miktar, ortalama fiyat). Yeniden başlatmada kaldığı yerden sürer.</summary>
    public Dictionary<string, decimal[]> SpotHeld { get; set; } = new();

    public bool IsConfigured => Exchange == LiveExchange.Binance
        ? !string.IsNullOrWhiteSpace(BinanceKey) && !string.IsNullOrWhiteSpace(BinanceSecret)
        : !string.IsNullOrWhiteSpace(OkxKey) && !string.IsNullOrWhiteSpace(OkxSecret) && !string.IsNullOrWhiteSpace(OkxPassphrase);

    public LiveLimits Limits => new(MaxPositionUsdt, MaxLeverage, MaxOrdersPerDay, MaxTotalUsdt);

    /// <summary>Hesap kimliği: aynı hesapta bir coin'i yalnızca bir işlem yönetebilir.</summary>
    public string AccountId => $"{Exchange}:{Market}:{(IsRealMoney ? "real" : "demo")}";

    public string ShortName => (Exchange == LiveExchange.Binance ? "Binance" : "OKX") + (Market == LiveMarket.Futures ? " Vadeli" : " Spot") +
                               (IsRealMoney ? "" : " (demo)");

    public string Describe() => (Exchange == LiveExchange.Binance ? "Binance" : "OKX") + " " +
                                (Market == LiveMarket.Futures ? "Vadeli (USDT sürekli)" : "Spot") +
                                (Exchange == LiveExchange.Okx && OkxDemo ? " - DEMO hesap" : " - GERÇEK hesap");

    /// <summary>Gerçek para mı? (OKX demo hariç hepsi gerçek.)</summary>
    public bool IsRealMoney => !(Exchange == LiveExchange.Okx && OkxDemo);

    public string HeldKey(string symbol) => $"{Exchange}:{(OkxDemo && Exchange == LiveExchange.Okx ? "demo" : "real")}:{symbol}";

    /// <summary>Spotta programın bu hesapta aldığı ve henüz satmadığı coin'ler.</summary>
    public IEnumerable<string> HeldSymbols()
    {
        string prefix = HeldKey("");
        return SpotHeld.Where(kv => kv.Key.StartsWith(prefix) && kv.Value is { Length: > 0 } v && v[0] > 0).Select(kv => kv.Key[prefix.Length..]);
    }

    /// <summary>
    /// Ayarlara göre istemciyi kurar (güvenlik katmanı dahil). Spotta alınan / satılan miktar her emirden sonra kaydedilir.
    /// othersNotional: diğer canlı işlemlerin toplam pozisyon değeri (toplam sınır için).
    /// </summary>
    public GuardedLiveApi CreateClient(string symbol, Func<decimal>? othersNotional = null, Action<string>? heldSaveFailed = null)
    {
        SpotHeld.TryGetValue(HeldKey(symbol), out var held);
        decimal h = held?.Length > 0 ? held[0] : 0, e = held?.Length > 1 ? held[1] : 0;
        ILiveExchangeApi api = (Exchange, Market) switch
        {
            (LiveExchange.Binance, LiveMarket.Futures) => BinanceFuturesClient.Live(BinanceKey, BinanceSecret),
            (LiveExchange.Binance, LiveMarket.Spot) => new BinanceSpotClient(BinanceKey, BinanceSecret, h, e),
            _ => new OkxClient(OkxKey, OkxSecret, OkxPassphrase, Market, OkxDemo, h, e)
        };
        if (Market == LiveMarket.Spot && api is ISpotHoldingTracker tracker)
        {
            string key = HeldKey(symbol);
            tracker.HeldChanged += (amount, entry) =>
            {
                try { LiveSettingsStore.SaveSpotHeld(key, amount, entry); }
                catch (Exception err) { heldSaveFailed?.Invoke("Spot miktarı kaydedilemedi: " + err.Message); }
            };
        }
        return new GuardedLiveApi(api, Limits, counter: LiveOrderCounterStore.Instance, othersNotional: othersNotional);
    }
}

/// <summary>
/// Gerçek hesap ayarlarını %AppData%\StratejiSearche\live.json dosyasında saklar (depoda değil).
/// API anahtarları, gizli anahtarlar ve OKX parolası Windows DPAPI ile şifrelenir: yalnızca bu Windows kullanıcısı çözebilir.
/// </summary>
public static class LiveSettingsStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StratejiSearche.Live.v1");
    private static readonly object FileLock = new();

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "live.json");

    private class Stored
    {
        public LiveExchange Exchange { get; set; }
        public LiveMarket Market { get; set; }
        public bool OkxDemo { get; set; }
        public string EncBinanceKey { get; set; } = "";
        public string EncBinanceSecret { get; set; } = "";
        public string EncOkxKey { get; set; } = "";
        public string EncOkxSecret { get; set; } = "";
        public string EncOkxPassphrase { get; set; } = "";
        public decimal MarginUsdt { get; set; } = 20m;
        public decimal MaxPositionUsdt { get; set; } = 100m;
        public decimal MaxTotalUsdt { get; set; }
        public int MaxLeverage { get; set; } = 3;
        public int MaxOrdersPerDay { get; set; } = 20;
        public bool LiveEnabled { get; set; }
        public Dictionary<string, decimal[]> SpotHeld { get; set; } = new();
    }

    private static string Protect(string v) => string.IsNullOrWhiteSpace(v) ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(v.Trim()), Entropy, DataProtectionScope.CurrentUser));

    private static string Unprotect(string v) => string.IsNullOrEmpty(v) ? "" :
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(v), Entropy, DataProtectionScope.CurrentUser));

    public static LiveOptions Load()
    {
        try
        {
            string text;
            lock (FileLock)
            {
                if (!File.Exists(FilePath)) return new LiveOptions();
                text = File.ReadAllText(FilePath);
            }
            var s = JsonSerializer.Deserialize<Stored>(text) ?? new Stored();
            return new LiveOptions
            {
                Exchange = s.Exchange, Market = s.Market, OkxDemo = s.OkxDemo,
                BinanceKey = Unprotect(s.EncBinanceKey), BinanceSecret = Unprotect(s.EncBinanceSecret),
                OkxKey = Unprotect(s.EncOkxKey), OkxSecret = Unprotect(s.EncOkxSecret), OkxPassphrase = Unprotect(s.EncOkxPassphrase),
                MarginUsdt = s.MarginUsdt > 0 ? s.MarginUsdt : 20m,
                MaxPositionUsdt = s.MaxPositionUsdt > 0 ? s.MaxPositionUsdt : 100m,
                MaxTotalUsdt = s.MaxTotalUsdt > 0 ? s.MaxTotalUsdt : s.MaxPositionUsdt > 0 ? s.MaxPositionUsdt : 100m,
                MaxLeverage = Math.Clamp(s.MaxLeverage, 1, 125),
                MaxOrdersPerDay = Math.Max(1, s.MaxOrdersPerDay),
                LiveEnabled = s.LiveEnabled,
                SpotHeld = s.SpotHeld ?? new()
            };
        }
        catch
        {
            return new LiveOptions();
        }
    }

    public static void Save(LiveOptions o)
    {
        var s = new Stored
        {
            Exchange = o.Exchange, Market = o.Market, OkxDemo = o.OkxDemo,
            EncBinanceKey = Protect(o.BinanceKey), EncBinanceSecret = Protect(o.BinanceSecret),
            EncOkxKey = Protect(o.OkxKey), EncOkxSecret = Protect(o.OkxSecret), EncOkxPassphrase = Protect(o.OkxPassphrase),
            MarginUsdt = o.MarginUsdt, MaxPositionUsdt = o.MaxPositionUsdt, MaxTotalUsdt = o.MaxTotalUsdt, MaxLeverage = o.MaxLeverage,
            MaxOrdersPerDay = o.MaxOrdersPerDay, LiveEnabled = o.LiveEnabled, SpotHeld = o.SpotHeld
        };
        lock (FileLock)
        {
            SettingsFile.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    /// <summary>Spotta programın tuttuğu miktarı kaydeder (diğer ayarlara dokunmadan).</summary>
    public static void SaveSpotHeld(string key, decimal held, decimal entry)
    {
        lock (FileLock)   // birden fazla işlem aynı anda yazarsa biri diğerinin miktarını silmesin
        {
            var o = Load();
            if (held > 0) o.SpotHeld[key] = new[] { held, entry };
            else o.SpotHeld.Remove(key);
            Save(o);
        }
    }

    /// <summary>Ayar penceresinden kaydeder: pencere açıkken çalışan işlemlerin değiştirdiği spot miktarlarını korur.</summary>
    public static void SaveSettings(LiveOptions o)
    {
        lock (FileLock)
        {
            o.SpotHeld = Load().SpotHeld;
            Save(o);
        }
    }
}

/// <summary>
/// Canlı hesabın günlük açılış emri sayacı, %AppData%\StratejiSearche\live-orders.json dosyasında.
/// Oturumu durdurup başlatmak ya da programı yeniden açmak günlük sınırı sıfırlamaz. Dosya okunamazsa
/// (bozuk) sayaç temkinli davranır: o gün için sınır dolmuş sayılır.
/// </summary>
public sealed class LiveOrderCounterStore : ILiveOrderCounter
{
    public static readonly LiveOrderCounterStore Instance = new();
    private readonly object _lock = new();

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "live-orders.json");

    private sealed class Stored
    {
        public DateTime DayUtc { get; set; }
        public int Count { get; set; }
    }

    private static Stored? Read()
    {
        if (!File.Exists(FilePath)) return new Stored();
        try { return JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath)) ?? new Stored(); }
        catch { return null; }   // bozuk dosya
    }

    public int Count(DateTime dayUtc)
    {
        lock (_lock)
        {
            var s = Read();
            if (s == null)
            {
                // bozuk dosya: bugün için sınır dolmuş sayılır, ertesi gün sayaç kendiliğinden sıfırlanır
                s = new Stored { DayUtc = dayUtc.Date, Count = 1_000_000 };
                try { SettingsFile.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(s)); } catch { }
            }
            return s.DayUtc.Date == dayUtc.Date ? s.Count : 0;
        }
    }

    public void Increment(DateTime dayUtc)
    {
        lock (_lock)
        {
            var s = Read() ?? new Stored();
            if (s.DayUtc.Date != dayUtc.Date) s = new Stored { DayUtc = dayUtc.Date };
            s.Count++;
            SettingsFile.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(s));
        }
    }
}

/// <summary>Gerçek hesap (Binance / OKX) ayar penceresi.</summary>
public class LiveSettingsForm : Form
{
    public const string ConfirmWord = "ONAYLIYORUM";

    private readonly ComboBox _exchange = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly ComboBox _market = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly CheckBox _okxDemo = new() { Text = "OKX demo hesabı (gerçek para yok)", AutoSize = true };
    private readonly TextBox _key = new() { Width = 420, UseSystemPasswordChar = true };
    private readonly TextBox _secret = new() { Width = 420, UseSystemPasswordChar = true };
    private readonly TextBox _pass = new() { Width = 420, UseSystemPasswordChar = true };
    private readonly Label _passLabel = new() { Text = "OKX parolası (passphrase):", AutoSize = true, Margin = new Padding(3, 3, 8, 3) };
    private readonly CheckBox _show = new() { Text = "Göster", AutoSize = true };
    private readonly NumericUpDown _margin = new() { Minimum = 1, Maximum = 1_000_000, DecimalPlaces = 2, Increment = 5, Width = 110, ThousandsSeparator = true };
    private readonly NumericUpDown _maxPos = new() { Minimum = 5, Maximum = 10_000_000, DecimalPlaces = 2, Increment = 50, Width = 110, ThousandsSeparator = true };
    private readonly NumericUpDown _maxTotal = new() { Minimum = 5, Maximum = 100_000_000, DecimalPlaces = 2, Increment = 50, Width = 110, ThousandsSeparator = true };
    private readonly NumericUpDown _maxLev = new() { Minimum = 1, Maximum = 125, Width = 70 };
    private readonly NumericUpDown _maxOrders = new() { Minimum = 1, Maximum = 10_000, Width = 70 };
    private readonly CheckBox _enabled = new() { Text = "Gerçek hesaba emir göndermeye izin ver", AutoSize = true, ForeColor = Theme.Negative };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(600, 0) };
    private readonly LiveOptions _o;
    private bool _loading;

    public LiveSettingsForm()
    {
        Text = "Canlı hesap (Binance / OKX) ayarları";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _o = LiveSettingsStore.Load();
        _exchange.Items.AddRange(new object[] { "Binance", "OKX" });
        _market.Items.AddRange(new object[] { "Vadeli (USDT sürekli)", "Spot" });

        var info = new Label
        {
            AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Negative,
            Text = "DİKKAT: Bu ayarlar GERÇEK hesaba, GERÇEK parayla emir gönderir. Strateji sinyalleri zarar ettirebilir. " +
                   "API anahtarında yalnızca işlem iznini aç, PARA ÇEKME (withdraw) iznini asla açma ve mümkünse IP kısıtlaması koy. " +
                   "Anahtarlar bu bilgisayarda Windows şifrelemesiyle saklanır, hiçbir günlüğe yazılmaz."
        };

        // Satır ve sütunlar sabit verilir: gizlenen (OKX'e özel) satırlar diğerlerini kaydırmaz
        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int row = 0;
        void Row(Control label, Control c)
        {
            label.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            if (label is Label l) l.TextAlign = ContentAlignment.MiddleLeft;
            c.Anchor = AnchorStyles.Left;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(label, 0, row);
            grid.Controls.Add(c, 1, row);
            row++;
        }
        Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(3, 3, 8, 3) };
        Row(L("Borsa:"), _exchange);
        Row(L("Piyasa:"), _market);
        var demoLabel = L("");
        Row(demoLabel, _okxDemo);
        Row(L("API anahtarı:"), _key);
        Row(L("Gizli anahtar:"), _secret);
        Row(_passLabel, _pass);
        Row(L(""), _show);
        Row(L("İşlem başına teminat (USDT):"), _margin);
        Row(L("En büyük pozisyon değeri (USDT):"), _maxPos);
        Row(L("Bütün işlemlerin toplam sınırı (USDT):"), _maxTotal);
        Row(L("En büyük kaldıraç:"), _maxLev);
        Row(L("Günlük en fazla açılış emri:"), _maxOrders);
        Row(L(""), _enabled);

        var limitsInfo = new Label
        {
            AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Muted,
            Text = "Sınırlar: pozisyon değeri (teminat × kaldıraç) en büyük pozisyon değerine kırpılır; aynı anda çalışan canlı işlemlerin toplamı toplam sınırı aşarsa yeni işlem başlamaz; stratejinin kaldıracı sınırı aşarsa oturum başlamaz; " +
                   "günlük emir sınırı dolunca yeni pozisyon açılmaz (kapatma emirleri her zaman gönderilir). " +
                   "Spotta yalnızca long işlem yapılır, short sinyali pozisyonu kapatır; program yalnızca kendi aldığı miktarı satar."
        };

        var btnTest = MarketWatchForm.AutoButton("Bağlantıyı dene");
        var btnOk = MarketWatchForm.AutoButton("Kaydet");
        var btnCancel = MarketWatchForm.AutoButton("İptal");
        btnOk.DialogResult = DialogResult.OK;
        btnCancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange(new Control[] { btnTest, btnOk, btnCancel });

        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.AddRange(new Control[] { info, grid, limitsInfo, _result, buttons });
        Controls.Add(root);
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        _loading = true;
        _exchange.SelectedIndex = _o.Exchange == LiveExchange.Okx ? 1 : 0;
        _market.SelectedIndex = _o.Market == LiveMarket.Spot ? 1 : 0;
        _okxDemo.Checked = _o.OkxDemo;
        _margin.Value = Math.Clamp(_o.MarginUsdt, _margin.Minimum, _margin.Maximum);
        _maxPos.Value = Math.Clamp(_o.MaxPositionUsdt, _maxPos.Minimum, _maxPos.Maximum);
        _maxTotal.Value = Math.Clamp(_o.MaxTotalUsdt, _maxTotal.Minimum, _maxTotal.Maximum);
        _maxLev.Value = Math.Clamp(_o.MaxLeverage, 1, 125);
        _maxOrders.Value = Math.Clamp(_o.MaxOrdersPerDay, 1, 10_000);
        _enabled.Checked = _o.LiveEnabled;
        LoadKeys();
        _loading = false;

        _exchange.SelectedIndexChanged += (_, _) => { StoreKeys(); LoadKeys(); };
        _show.CheckedChanged += (_, _) => { _key.UseSystemPasswordChar = _secret.UseSystemPasswordChar = _pass.UseSystemPasswordChar = !_show.Checked; };
        _enabled.CheckedChanged += (_, _) =>
        {
            if (_loading || !_enabled.Checked) return;
            if (!ConfirmTyped(this, "Gerçek hesaba emir",
                    "Bu seçenek açıkken paper oturumunun kararları GERÇEK hesabına GERÇEK parayla market emri olarak gönderilir.\n" +
                    "Kayıplardan program sorumlu değildir. Önce küçük tutarla ya da OKX demo / Binance testnet ile dene.\n\n" +
                    $"Devam etmek için {ConfirmWord} yaz:", ConfirmWord))
            {
                _loading = true; _enabled.Checked = false; _loading = false;
            }
        };
        btnOk.Click += (_, _) => { StoreKeys(); LiveSettingsStore.SaveSettings(Current()); };
        btnTest.Click += async (_, _) => { StoreKeys(); await TestAsync(btnTest); };
        Theme.Attach(this);
    }

    private bool IsOkx => _exchange.SelectedIndex == 1;

    private void LoadKeys()
    {
        bool okx = IsOkx;
        _key.Text = okx ? _o.OkxKey : _o.BinanceKey;
        _secret.Text = okx ? _o.OkxSecret : _o.BinanceSecret;
        _pass.Text = _o.OkxPassphrase;
        _pass.Visible = _passLabel.Visible = _okxDemo.Visible = okx;
        _keysFor = okx;
    }

    private bool _keysFor;

    /// <summary>Kutulardaki anahtarları, en son yüklendikleri borsaya yazar.</summary>
    private void StoreKeys()
    {
        if (_keysFor) { _o.OkxKey = _key.Text.Trim(); _o.OkxSecret = _secret.Text.Trim(); _o.OkxPassphrase = _pass.Text.Trim(); }
        else { _o.BinanceKey = _key.Text.Trim(); _o.BinanceSecret = _secret.Text.Trim(); }
    }

    private LiveOptions Current()
    {
        _o.Exchange = IsOkx ? LiveExchange.Okx : LiveExchange.Binance;
        _o.Market = _market.SelectedIndex == 1 ? LiveMarket.Spot : LiveMarket.Futures;
        _o.OkxDemo = _okxDemo.Checked;
        _o.MarginUsdt = _margin.Value;
        _o.MaxPositionUsdt = _maxPos.Value;
        _o.MaxTotalUsdt = _maxTotal.Value;
        _o.MaxLeverage = (int)_maxLev.Value;
        _o.MaxOrdersPerDay = (int)_maxOrders.Value;
        _o.LiveEnabled = _enabled.Checked;
        return _o;
    }

    /// <summary>Yalnızca okuma yapar (bakiye ve hesap ayarları); emir göndermez.</summary>
    private async Task TestAsync(Button b)
    {
        var o = Current();
        if (!o.IsConfigured) { _result.ForeColor = Theme.Negative; _result.Text = "Anahtar bilgilerini gir."; return; }
        b.Enabled = false;
        _result.ForeColor = Theme.Muted;
        _result.Text = "Bağlanılıyor...";
        try
        {
            using var client = o.CreateClient("BTCUSDT");
            await client.EnsureReadyAsync(CancellationToken.None);
            var bal = await client.GetBalanceAsync(CancellationToken.None);
            _result.ForeColor = Theme.Positive;
            _result.Text = $"Bağlantı başarılı ({o.Describe()}). USDT bakiyesi: {bal.WalletBalance:N2}, kullanılabilir {bal.AvailableBalance:N2}.";
        }
        catch (Exception ex)
        {
            _result.ForeColor = Theme.Negative;
            _result.Text = "Bağlanılamadı: " + ex.Message;
        }
        finally { b.Enabled = true; }
    }

    /// <summary>Kullanıcının belirli bir kelimeyi yazarak onaylamasını ister.</summary>
    public static bool ConfirmTyped(IWin32Window owner, string title, string text, string word)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12), Font = new Font("Segoe UI", 9F)
        };
        var lbl = new Label { Text = text, AutoSize = true, MaximumSize = new Size(520, 0) };
        var box = new TextBox { Width = 220 };
        var ok = MarketWatchForm.AutoButton("Onayla");
        var cancel = MarketWatchForm.AutoButton("Vazgeç");
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        ok.Enabled = false;
        box.TextChanged += (_, _) => ok.Enabled = box.Text.Trim() == word;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.AddRange(new Control[] { lbl, box, buttons });
        f.Controls.Add(root);
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        Theme.Attach(f);
        return f.ShowDialog(owner) == DialogResult.OK && box.Text.Trim() == word;
    }
}
