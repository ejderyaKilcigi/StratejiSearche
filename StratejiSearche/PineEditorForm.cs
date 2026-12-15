using System.Globalization;
using System.Text;
using StratejiSearche.Core;
using StratejiSearche.Core.Pine;

using static StratejiSearche.EditorUi;

namespace StratejiSearche;

/// <summary>
/// Pine Script gösterge editörü: TradingView'den kopyalanan ya da elle yazılan Pine Script kodu kaydedilir,
/// kontrol edilir ve grafikte / strateji kurallarında gösterge olarak kullanılır.
/// </summary>
public class PineEditorForm : Form
{
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox _name = new() { Width = S(260) };
    private readonly TextBox _code = new()
    {
        Multiline = true, AcceptsTab = true, AcceptsReturn = true, WordWrap = false, ScrollBars = ScrollBars.Both,
        Dock = DockStyle.Fill, MaxLength = 0, HideSelection = false, Font = new Font("Consolas", 10F)
    };
    private readonly TextBox _result = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = true,
        Font = new Font("Consolas", 9F)
    };
    private readonly Label _caret = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 8, 3, 3) };
    private readonly IReadOnlyList<Candle>? _candles;
    private readonly Action<string>? _addToChart;
    private string? _loadedName;
    private bool _dirty, _binding;
    private int _lastIndex = -1;

    /// <param name="candles">Kontrol sırasında script'in deneneceği mumlar (grafikteki veri). Yoksa örnek veri kullanılır.</param>
    /// <param name="addToChart">Verilirse "Kaydet ve grafiğe ekle" düğmesi gösterilir; kaydedilen göstergenin adıyla çağrılır.</param>
    public PineEditorForm(IReadOnlyList<Candle>? candles = null, Action<string>? addToChart = null, string? select = null)
    {
        _candles = candles;
        _addToChart = addToChart;
        Text = "Pine Script göstergeleri";
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        Size = new Size(S(1040), S(700));
        MinimumSize = new Size(S(760), S(500));
        ShowInTaskbar = false;

        // ---- sol: kayıtlı göstergeler
        var btnNew = FitButton("Yeni", 70);
        var btnDelete = FitButton("Sil", 70);
        var leftButtons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        leftButtons.Controls.Add(btnNew);
        leftButtons.Controls.Add(btnDelete);
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 0, 8, 0) };
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(new Label { Text = "Göstergelerim", AutoSize = true, Margin = new Padding(3, 3, 3, 4) }, 0, 0);
        left.Controls.Add(_list, 0, 1);
        left.Controls.Add(leftButtons, 0, 2);

        // ---- sağ: ad, düğmeler, kod, sonuç
        var btnSave = FitButton("Kaydet", 80);
        var btnCheck = FitButton("Kontrol et", 90);
        var btnHelp = FitButton("Neler destekleniyor?", 120);
        var toolbar = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        toolbar.Controls.Add(new Label { Text = "Ad:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) });
        _name.Margin = new Padding(3, 5, 6, 3);
        toolbar.Controls.Add(_name);
        toolbar.Controls.Add(btnSave);
        Button? btnAddChart = null;
        if (_addToChart != null)
        {
            btnAddChart = FitButton("Kaydet ve grafiğe ekle", 140);
            toolbar.Controls.Add(btnAddChart);
        }
        toolbar.Controls.Add(btnCheck);
        toolbar.Controls.Add(btnHelp);
        toolbar.Controls.Add(_caret);

        var hint = new Label
        {
            AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 2, 3, 6),
            Text = "TradingView'de göstergenin kaynak kodunu (Pine Editor) kopyalayıp buraya yapıştırın. Kaydedince göstergeler listesinde ve " +
                   "strateji koşullarında \"" + OperandEditor.PinePrefix + "ad\" olarak görünür. plot() çizgileri ve plotshape() sinyalleri çıktı olur."
        };

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = new Padding(0) };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, S(150)));
        right.Controls.Add(toolbar, 0, 0);
        right.Controls.Add(hint, 0, 1);
        right.Controls.Add(_code, 0, 2);
        right.Controls.Add(new Label { Text = "Kontrol sonucu:", AutoSize = true, Margin = new Padding(3, 6, 3, 2) }, 0, 3);
        right.Controls.Add(_result, 0, 4);
        right.Resize += (_, _) => hint.MaximumSize = new Size(Math.Max(100, right.ClientSize.Width - 10), 0);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(230)));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(left, 0, 0);
        root.Controls.Add(right, 1, 0);
        Controls.Add(root);

        // ---- olaylar
        btnNew.Click += (_, _) => { if (ConfirmLeave()) NewIndicator(); };
        btnDelete.Click += (_, _) => DeleteSelected();
        btnSave.Click += (_, _) => Save();
        btnCheck.Click += (_, _) => Check();
        btnHelp.Click += (_, _) => MessageBox.Show(this, HelpText, "Desteklenen Pine Script özellikleri", MessageBoxButtons.OK, MessageBoxIcon.Information);
        if (btnAddChart != null)
            btnAddChart.Click += (_, _) =>
            {
                var name = Save();
                if (name == null) return;
                if (PineLibrary.Script(name) == null) return;   // hatalı script grafiğe eklenmez (hata sonuç kutusunda)
                _addToChart!(name);
                DialogResult = DialogResult.OK;
                Close();
            };
        _code.TextChanged += (_, _) => { if (!_binding) _dirty = true; UpdateCaret(); };
        _name.TextChanged += (_, _) => { if (!_binding) _dirty = true; };
        _code.KeyUp += (_, _) => UpdateCaret();
        _code.MouseUp += (_, _) => UpdateCaret();
        _code.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { Save(); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.F5) { Check(); e.SuppressKeyPress = true; }
            else if (e.Control && e.KeyCode == Keys.A) { _code.SelectAll(); e.SuppressKeyPress = true; }
        };
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_binding || _list.SelectedIndex == _lastIndex) return;
            if (!ConfirmLeave()) { _binding = true; _list.SelectedIndex = _lastIndex; _binding = false; return; }
            _lastIndex = _list.SelectedIndex;
            if (_list.SelectedItem is string n) LoadIndicator(n);
        };
        FormClosing += (_, e) => { if (!ConfirmLeave()) e.Cancel = true; };

        var tip = new ToolTip();
        tip.SetToolTip(btnSave, "Kaydet (Ctrl+S). Ad değiştirilirse yeni gösterge olarak kaydedilir, eskisi kalır.");
        tip.SetToolTip(btnCheck, "Kodu derleyip grafikteki veride çalıştırır, hataları ve çıktıları gösterir (F5).");

        Theme.Attach(this);
        RefreshList(select);
        if (_list.Items.Count == 0) NewIndicator();
    }

    private void RefreshList(string? select)
    {
        _binding = true;
        _list.Items.Clear();
        foreach (var n in PineLibrary.Names()) _list.Items.Add(n);
        _binding = false;
        int ix = select != null ? _list.Items.IndexOf(select) : -1;
        if (ix < 0 && _list.Items.Count > 0 && select == null) ix = 0;
        _lastIndex = ix;
        if (ix >= 0)
        {
            _binding = true;
            _list.SelectedIndex = ix;
            _binding = false;
            LoadIndicator((string)_list.Items[ix]!);
        }
    }

    private void LoadIndicator(string name)
    {
        var def = PineLibrary.Get(name);
        if (def == null) return;
        _binding = true;
        _name.Text = def.Name;
        _code.Text = NormalizeNewlines(def.Code);
        _binding = false;
        _loadedName = def.Name;
        _dirty = false;
        Check(quiet: true);
    }

    private void NewIndicator()
    {
        _binding = true;
        _list.ClearSelected();
        _lastIndex = -1;
        _name.Text = "";
        _code.Text = NormalizeNewlines(Template);
        _binding = false;
        _loadedName = null;
        _dirty = false;
        _result.Text = "Yeni gösterge. Kodu yazın ya da TradingView'den yapıştırın, sonra Kaydet.";
        _code.Focus();
    }

    private static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

    /// <summary>Kaydedilmemiş değişiklik varsa sorar. false: işlem iptal.</summary>
    private bool ConfirmLeave()
    {
        if (!_dirty) return true;
        var r = MessageBox.Show(this, "Kaydedilmemiş değişiklikler var. Kaydedilsin mi?", "Pine Script",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) return false;
        if (r == DialogResult.Yes) return Save() != null;
        _dirty = false;
        return true;
    }

    /// <summary>Kaydeder; kaydedilen adı döner (iptal/hata durumunda null). Derleme hatası olsa da kaydedilir.</summary>
    private string? Save()
    {
        string code = _code.Text;
        string name = PineLibrary.CleanName(_name.Text);
        if (name.Length == 0)
        {
            try { name = PineLibrary.CleanName(PineScript.Compile(code).Title); } catch { }
            if (name.Length == 0 || name == "Pine göstergesi")
            {
                MessageBox.Show(this, "Göstergeye bir ad verin.", "Pine Script", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _name.Focus();
                return null;
            }
        }
        if (!string.Equals(name, _loadedName, StringComparison.OrdinalIgnoreCase) && PineLibrary.Get(name) != null &&
            MessageBox.Show(this, $"'{name}' adlı gösterge zaten var. Üzerine yazılsın mı?", "Pine Script",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return null;

        PineLibrary.Save(name, code);
        _loadedName = name;
        _dirty = false;
        _binding = true;
        _name.Text = name;
        _binding = false;
        RefreshList(name);
        Check(quiet: false, saved: true);
        return name;
    }

    private void DeleteSelected()
    {
        if (_list.SelectedItem is not string name) return;
        if (MessageBox.Show(this, $"'{name}' silinsin mi?\nBu göstergeyi kullanan grafik göstergeleri ve strateji koşulları değer üretmez.",
                "Onay", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        PineLibrary.Delete(name);
        _dirty = false;
        _loadedName = null;
        RefreshList(null);
        if (_list.Items.Count == 0) NewIndicator();
    }

    private void UpdateCaret()
    {
        int pos = _code.SelectionStart;
        int line = _code.GetLineFromCharIndex(pos);
        int col = pos - _code.GetFirstCharIndexFromLine(line);
        _caret.Text = $"Satır {line + 1}, Sütun {col + 1}";
    }

    /// <summary>Derler ve veride çalıştırır; sonucu alttaki kutuya yazar. Hata satırına imleci götürür.</summary>
    private void Check(bool quiet = false, bool saved = false)
    {
        var sb = new StringBuilder();
        if (saved) sb.AppendLine($"Kaydedildi: {_loadedName}");
        PineScript s;
        try
        {
            s = PineScript.Compile(_code.Text);
        }
        catch (PineException ex)
        {
            sb.AppendLine("HATA: " + ex.Message);
            sb.AppendLine();
            sb.AppendLine("Düzeltip tekrar kontrol edin. Desteklenen özellikler için \"Neler destekleniyor?\" düğmesine bakın.");
            _result.Text = sb.ToString();
            _result.ForeColor = Theme.Negative;
            if (!quiet && ex.Line > 0) GoToLine(ex.Line);
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine($"Gösterge: {s.Title}  ({(s.Overlay ? "fiyat grafiğinin üstünde" : "ayrı panelde")})");
        if (s.Inputs.Count > 0)
        {
            sb.AppendLine("Girdiler" + (s.ParamInputs.Count > 0 ? " (★ = strateji editöründe değiştirilebilir parametre):" : ":"));
            foreach (var i in s.Inputs)
            {
                string val = i.Kind switch
                {
                    PineInputKind.Bool => i.Default >= 0.5 ? "true" : "false",
                    PineInputKind.Source or PineInputKind.String when i.Options != null => i.Options[(int)i.Default],
                    PineInputKind.String or PineInputKind.Other => i.DefaultText ?? "",
                    _ => i.Default.ToString("0.####", inv)
                };
                sb.AppendLine($"  {(s.ParamInputs.Contains(i.Index) ? "★" : " ")} {i.Title} = {val}");
            }
            if (s.Inputs.Count(i => i.IsParameter) > PineScript.MaxParams)
                sb.AppendLine($"  (İlk {PineScript.MaxParams} parametre değiştirilebilir; diğerleri koddaki varsayılan değerle çalışır.)");
        }

        double[][]? outs = null;
        var data = _candles is { Count: > 0 } ? _candles : null;
        if (data != null)
        {
            try { outs = s.Run(data); }
            catch (PineException ex)
            {
                sb.AppendLine();
                sb.AppendLine("ÇALIŞMA HATASI: " + ex.Message);
                _result.Text = sb.ToString();
                _result.ForeColor = Theme.Negative;
                if (!quiet && ex.Line > 0) GoToLine(ex.Line);
                return;
            }
        }

        sb.AppendLine("Çıktılar (strateji koşullarında seçilebilir):");
        for (int k = 0; k < s.Plots.Count; k++)
        {
            var p = s.Plots[k];
            string kind = p.Kind == PinePlotKind.Signal ? "sinyal: 1 = var, 0 = yok" : "çizgi";
            if (p.Hidden) kind += ", grafikte gizli";
            string last = "";
            if (outs != null)
            {
                var arr = outs[k];
                int i = arr.Length - 1;
                last = double.IsNaN(arr[i]) ? "   son değer: na" : $"   son değer: {arr[i].ToString("0.#####", inv)}";
                if (p.Kind == PinePlotKind.Signal) last += $"   ({arr.Count(v => v == 1)} kez)";
            }
            sb.AppendLine($"  {k + 1}. {p.Title}  ({kind}){last}");
        }
        if (s.HLines.Count > 0) sb.AppendLine("Yatay çizgiler: " + string.Join(", ", s.HLines.Select(h => h.ToString("0.##", inv))));
        foreach (var w in s.Warnings) sb.AppendLine("Not: " + w);
        if (data == null) sb.AppendLine("(Grafik verisi yok: yalnızca derlendi. Piyasa ekranından açarsanız son mumlarda da denenir.)");
        else sb.AppendLine($"Son {data.Count} mumda çalıştı, hata yok.");
        _result.Text = sb.ToString();
        _result.ForeColor = Theme.Text;
    }

    private void GoToLine(int line)
    {
        int idx = _code.GetFirstCharIndexFromLine(Math.Max(0, line - 1));
        if (idx < 0) return;
        int end = _code.Text.IndexOf('\r', idx);
        _code.Focus();
        _code.Select(idx, (end < 0 ? _code.TextLength : end) - idx);
        _code.ScrollToCaret();
        UpdateCaret();
    }

    private const string Template =
@"//@version=5
indicator(""Yeni gösterge"", overlay=true)

uzunluk = input.int(20, ""Periyot"", minval=1)
ortalama = ta.sma(close, uzunluk)

plot(ortalama, ""Ortalama"", color=color.blue)
plotshape(ta.crossover(close, ortalama), ""Yukarı kesti"", shape.triangleup, location.belowbar, color.green)
";

    private const string HelpText =
@"Pine Script'in sık kullanılan kısmı desteklenir (v4, v5 ve v6 yazımı):

• indicator(...) / study(...): başlık ve overlay (fiyat üstünde mi, ayrı panelde mi)
• input, input.int, input.float, input.bool, input.source, input.string (options ile)
  İlk 4 girdi strateji editöründe parametre olarak değiştirilebilir ve taranabilir.
• Değişkenler, var, :=, +=, x[1] gibi geçmiş değerler, [a, b] = ... demetleri
• if / else if / else, ?: , switch, for ... to ... by, while, break, continue
• Kendi fonksiyonlarınız: f(x, y) => ...
• ta.*: sma, ema, rma, wma, vwma, hma, alma, swma, linreg, rsi, atr, tr, stdev, variance, dev,
  highest, lowest, highestbars, lowestbars, crossover, crossunder, cross, change, mom, roc,
  macd, bb, bbw, kc, stoch, cci, mfi, wpr, cmo, tsi, obv, vwap, accdist, cum, valuewhen,
  barssince, rising, falling, pivothigh, pivotlow, supertrend, dmi, sar, median, range,
  percentrank, correlation
• math.*: abs, max, min, pow, sqrt, log, exp, round, floor, ceil, sign, avg, sum, sin, cos...
• na, nz, fixnan, iff, color.*, open/high/low/close/volume, hl2, hlc3, ohlc4, bar_index, time...

Çıktılar:
• plot(...) → çizgi. plotshape / plotchar / alertcondition → sinyal (1 = var, 0 = yok).
• hline(...) → yatay çizgi, fill(p1, p2) → iki çizgi arası boyama.
• Strateji koşulunda: ""Pine: ad"" seçin, çıktıyı seçin; ör. ""Al sinyali eşittir 1"".

Desteklenmeyenler (anlaşılır hata verir):
• strategy(...) ve strategy.* (al/sat kurallarını strateji editöründe kurun)
• request.security (başka sembol / zaman dilimi; bunun yerine operandın Zaman dilimi kutusunu kullanın)
• array / matrix / map, type / method / import
• label / line / box / table, bgcolor, barcolor çizimleri yok sayılır.";
}
