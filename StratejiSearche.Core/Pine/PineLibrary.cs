using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using StratejiSearche.Core.Pine;

namespace StratejiSearche.Core;

/// <summary>Kullanıcının kaydettiği Pine Script göstergesi.</summary>
public sealed class PineIndicatorDef
{
    public string Name { get; init; } = "";
    public string Code { get; init; } = "";
}

/// <summary>
/// Kullanıcının Pine Script göstergeleri: %AppData%\StratejiSearche\indicators klasöründe .pine dosyaları olarak saklanır.
/// Grafik, strateji kuralları ve taramalar göstergelere adıyla (<see cref="Operand.Script"/>) ulaşır.
/// </summary>
public static class PineLibrary
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Items = new(StringComparer.OrdinalIgnoreCase);
    private static bool _loaded;

    private sealed class Entry
    {
        public string Name = "";
        public string Code = "";
        public PineScript? Script;
        public string? Error;
        public string Hash = "";
    }

    /// <summary>Kayıt klasörü (testlerde değiştirilebilir).</summary>
    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "indicators");

    /// <summary>Göstergeler değiştiğinde (kaydet / sil) tetiklenir.</summary>
    public static event Action? Changed;

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.GetFiles(Folder, "*.pine"))
            {
                try
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    Put(name, File.ReadAllText(file));
                }
                catch { /* okunamayan dosyayı atla */ }
            }
        }
        catch { /* klasör okunamazsa liste boş */ }
    }

    private static Entry Put(string name, string code)
    {
        var e = new Entry { Name = name, Code = code, Hash = HashOf(code) };
        try { e.Script = PineScript.Compile(code); }
        catch (PineException ex) { e.Error = ex.Message; }
        catch (Exception ex) { e.Error = "Derleme hatası: " + ex.Message; }
        Items[name] = e;
        return e;
    }

    private static string HashOf(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..12];

    public static List<string> Names()
    {
        lock (Gate)
        {
            EnsureLoaded();
            return Items.Keys.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    public static PineIndicatorDef? Get(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (Gate)
        {
            EnsureLoaded();
            return Items.TryGetValue(name, out var e) ? new PineIndicatorDef { Name = e.Name, Code = e.Code } : null;
        }
    }

    /// <summary>Derlenmiş script; bulunamazsa ya da derlenemiyorsa null ve hata mesajı.</summary>
    public static PineScript? Script(string? name, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name)) { error = "Gösterge seçilmemiş."; return null; }
        lock (Gate)
        {
            EnsureLoaded();
            if (!Items.TryGetValue(name, out var e)) { error = $"'{name}' adlı Pine göstergesi bulunamadı."; return null; }
            error = e.Error;
            return e.Script;
        }
    }

    public static PineScript? Script(string? name) => Script(name, out _);

    /// <summary>Belleğe ekler (diske yazmaz). Testler ve önizleme için.</summary>
    public static string? Register(string name, string code)
    {
        lock (Gate)
        {
            EnsureLoaded();
            var e = Put(name, code);
            ClearCache();
            return e.Error;
        }
    }

    /// <summary>Kaydeder ve derler. Derleme hatası olsa da kaydedilir; hata mesajı döner.</summary>
    public static string? Save(string name, string code)
    {
        name = CleanName(name);
        if (name.Length == 0) throw new ArgumentException("Ad boş olamaz.");
        string? err;
        lock (Gate)
        {
            EnsureLoaded();
            Directory.CreateDirectory(Folder);
            File.WriteAllText(PathFor(name), code, new UTF8Encoding(false));
            err = Put(name, code).Error;
            ClearCache();
        }
        Changed?.Invoke();
        return err;
    }

    public static void Delete(string name)
    {
        lock (Gate)
        {
            EnsureLoaded();
            Items.Remove(name);
            try { if (File.Exists(PathFor(name))) File.Delete(PathFor(name)); } catch { }
            ClearCache();
        }
        Changed?.Invoke();
    }

    /// <summary>Dosya adında kullanılamayan karakterleri atar.</summary>
    public static string CleanName(string name)
    {
        name = (name ?? "").Trim();
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch.ToString(), "");
        return name.Replace("|", "").Trim();
    }

    private static string PathFor(string name) => Path.Combine(Folder, CleanName(name) + ".pine");

    // ---------------------------------------------------------------- strateji / grafik bağlantısı

    /// <summary>
    /// Operanda karşılık gelen gösterge bilgisi: parametreler script'in ilk 4 girdisi, çıktılar plot başlıkları.
    /// Script yoksa ya da derlenemiyorsa parametresiz tek çıktılı bir bilgi döner.
    /// </summary>
    public static IndicatorInfo InfoFor(string? name)
    {
        var s = Script(name);
        string title = string.IsNullOrWhiteSpace(name) ? "Pine" : name!;
        if (s == null) return new IndicatorInfo(IndicatorKind.Pine, title, Array.Empty<ParamInfo>(), new[] { "Çıktı" });
        var ps = s.ParamInputs.Select(ix => ToParam(s.Inputs[ix])).ToArray();
        var outs = s.Plots.Select(p => p.Kind == PinePlotKind.Signal ? p.Title + " (sinyal 1/0)" : p.Title).ToArray();
        return new IndicatorInfo(IndicatorKind.Pine, title, ps, outs);
    }

    private static ParamInfo ToParam(PineInput i)
    {
        switch (i.Kind)
        {
            case PineInputKind.Bool:
                return new ParamInfo(i.Title, i.Default, 0, 1, true, 1, new[] { "Hayır (false)", "Evet (true)" });
            case PineInputKind.Source:
            case PineInputKind.String:
                return new ParamInfo(i.Title, i.Default, 0, i.Options!.Length - 1, true, 1, i.Options);
            default:
                {
                    bool isInt = i.Kind == PineInputKind.Int;
                    double min = i.Min ?? (isInt ? Math.Min(i.Default, i.Default >= 0 ? 0 : -1_000_000) : -1_000_000_000);
                    double max = i.Max ?? (isInt ? Math.Max(i.Default, 100_000) : 1_000_000_000);
                    return new ParamInfo(i.Title, i.Default, Math.Min(min, i.Default), Math.Max(max, i.Default), isInt, i.Step ?? 0);
                }
        }
    }

    /// <summary>Operandın P1..P4 değerlerini script girdilerine çevirir.</summary>
    public static Dictionary<int, double> InputsFor(PineScript s, Operand o)
    {
        var d = new Dictionary<int, double>();
        for (int k = 0; k < s.ParamInputs.Count; k++) d[s.ParamInputs[k]] = o.GetParam(k);
        return d;
    }

    // ---- sonuç önbelleği: aynı mumlar ve girdilerle tekrar çalıştırılmaz (tarama ve grafik yenilemesi)

    private static readonly Dictionary<string, double[][]> Cache = new();
    private static readonly Dictionary<string, string> RunErrors = new(StringComparer.OrdinalIgnoreCase);

    private static void ClearCache()
    {
        lock (Cache) { Cache.Clear(); RunErrors.Clear(); }
    }

    /// <summary>Son çalıştırmada oluşan hata (grafikte uyarı göstermek için), yoksa null.</summary>
    public static string? LastRunError(string? name)
    {
        if (name == null) return null;
        lock (Cache) return RunErrors.TryGetValue(name, out var e) ? e : null;
    }

    /// <summary>Operandın çıktı değerleri. Hata olursa tüm değerler NaN olur ve hata <see cref="LastRunError"/> ile okunur.</summary>
    public static double[] Compute(Operand o, IReadOnlyList<Candle> c)
    {
        int n = c.Count;
        var nan = new double[n];
        Array.Fill(nan, double.NaN);
        string? hash;
        PineScript? s;
        lock (Gate)
        {
            EnsureLoaded();
            if (o.Script == null || !Items.TryGetValue(o.Script, out var e)) return nan;
            s = e.Script;
            hash = e.Hash;
        }
        if (s == null || n == 0) return nan;

        var inputs = InputsFor(s, o);
        string key = string.Create(CultureInfo.InvariantCulture,
            $"{o.Script}|{hash}|{string.Join(",", inputs.Select(kv => kv.Key + "=" + kv.Value))}|{n}|{c[0].OpenTime.Ticks}|{c[^1].OpenTime.Ticks}|{c[^1].Close}|{c[^1].High}|{c[^1].Low}|{c[^1].Volume}");
        double[][]? outs;
        lock (Cache) Cache.TryGetValue(key, out outs);
        if (outs == null)
        {
            try
            {
                outs = s.Run(c, inputs);
                lock (Cache) { RunErrors.Remove(o.Script!); }
            }
            catch (Exception ex)
            {
                lock (Cache) RunErrors[o.Script!] = ex.Message;
                outs = s.Plots.Select(_ => nan).ToArray();
            }
            lock (Cache)
            {
                if (Cache.Count > 256) Cache.Clear();
                Cache[key] = outs;
            }
        }
        return o.Output >= 0 && o.Output < outs.Length ? (double[])outs[o.Output].Clone() : nan;
    }

    // ---------------------------------------------------------------- örnek

    public const string SampleName = "Örnek - EMA Kesişimi ve RSI";

    public const string SampleCode =
@"//@version=5
// Örnek gösterge: TradingView'den kopyaladığınız Pine Script kodunu buraya yapıştırabilirsiniz.
indicator(""EMA Kesişimi ve RSI"", overlay=true)

hizli = input.int(9, ""Hızlı EMA"", minval=1)
yavas = input.int(21, ""Yavaş EMA"", minval=1)
rsiBoy = input.int(14, ""RSI periyodu"", minval=2)
rsiSiniri = input.float(50, ""RSI sınırı"")

emaHizli = ta.ema(close, hizli)
emaYavas = ta.ema(close, yavas)
rsi = ta.rsi(close, rsiBoy)

al = ta.crossover(emaHizli, emaYavas) and rsi > rsiSiniri
sat = ta.crossunder(emaHizli, emaYavas) and rsi < rsiSiniri

p1 = plot(emaHizli, ""Hızlı EMA"", color=color.orange)
p2 = plot(emaYavas, ""Yavaş EMA"", color=color.blue)
fill(p1, p2, color=color.new(color.green, 85))
plotshape(al, ""Al sinyali"", shape.triangleup, location.belowbar, color.green)
plotshape(sat, ""Sat sinyali"", shape.triangledown, location.abovebar, color.red)
";

    /// <summary>Örnek göstergeyi bir kez ekler (silinirse tekrar eklenmez).</summary>
    public static void EnsureSample()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string marker = Path.Combine(Folder, ".sample-added");
            if (File.Exists(marker)) return;
            if (Get(SampleName) == null) Save(SampleName, SampleCode);
            File.WriteAllText(marker, DateTime.UtcNow.ToString("o"));
        }
        catch { /* örnek eklenemezse önemli değil */ }
    }
}
