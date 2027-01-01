using System.Text.Json;
using System.Text.Json.Serialization;

namespace StratejiSearche.Core;

/// <summary>Stratejileri %AppData%\StratejiSearche\strategies klasöründe JSON olarak saklar.</summary>
public static class StrategyStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "StratejiSearche", "strategies");

    public static List<StrategyDefinition> LoadAll(string? folder = null)
    {
        folder ??= Folder;
        var list = new List<StrategyDefinition>();
        if (!Directory.Exists(folder)) return list;

        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            try
            {
                var def = JsonSerializer.Deserialize<StrategyDefinition>(File.ReadAllText(file), Options);
                if (def != null) list.Add(def);
            }
            catch { /* bozuk dosyayı atla */ }
        }
        return list.OrderBy(x => x.Name).ToList();
    }

    public static void Save(StrategyDefinition def, string? folder = null)
    {
        Directory.CreateDirectory(folder ?? Folder);
        File.WriteAllText(PathFor(def.Name, folder), JsonSerializer.Serialize(def, Options));
    }

    public static void Delete(string name)
    {
        string path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    private static string PathFor(string name, string? folder = null)
    {
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return Path.Combine(folder ?? Folder, name + ".json");
    }

    /// <summary>Klasör boşsa örnek stratejileri oluşturur; çoklu zaman dilimi örneğini bir kez ekler.</summary>
    public static void EnsureSamples()
    {
        EnsureMtfSample();
        if (!(Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.json").Length > 1)) EnsureBasicSamples();
        EnsureBranchSample();   // temel örneklerden sonra: boş klasör kontrolünü bozmasın
        EnsureOnce(".kivanc-sample-added", KivancSampleName, KivancSample);
        EnsurePresets();        // en sonda: boş klasör kontrolünü bozmasın
    }

    /// <summary>
    /// 30m ve 1h hazır stratejilerini bir kez ekler. Aynı adlı kayıt varsa üzerine yazmaz; silinen ya da adı değiştirilen tekrar eklenmez.
    /// </summary>
    public static void EnsurePresets(string? folder = null)
    {
        foreach (var p in PresetStrategies.All)
            EnsureOnce($".preset-{p.Interval}-{p.TemplateId}-added", p.Name, p.Build, folder);
    }

    public const string KivancSampleName = "Örnek: OTT + PMax (Kıvanç Özbilgiç)";

    /// <summary>
    /// Kıvanç Özbilgiç göstergeleri örneği: OTT destek çizgisi (VAR) OTT'yi yukarı keserken PMax yükseliş yönündeyse long,
    /// aşağı keserken PMax düşüş yönündeyse short. Destek çizgisi OTT'yi ters yönde kesince çıkılır. Silinirse tekrar eklenmez.
    /// </summary>
    public static StrategyDefinition KivancSample()
    {
        var ott = Operand.WithDefaults(IndicatorKind.Ott);              // OTT(2, 1.4, VAR), çıktı 0: OTT çizgisi
        var support = Operand.WithDefaults(IndicatorKind.Ott).WithOutput(1);   // destek çizgisi (MAvg)
        var pmaxDir = Operand.WithDefaults(IndicatorKind.PMax).WithOutput(2);  // PMax(10, 3, 10, EMA) yönü

        Condition C(Operand l, Comparator op, Operand r) => new() { Left = l, Op = op, Right = r };
        return new StrategyDefinition
        {
            Name = KivancSampleName,
            LongEntry = new RuleGroup { Conditions = { C(support, Comparator.CrossesAbove, ott), C(pmaxDir, Comparator.Above, Operand.Const(0)) } },
            LongExit = new RuleGroup { Conditions = { C(support, Comparator.CrossesBelow, ott) } },
            ShortEntry = new RuleGroup { Conditions = { C(support, Comparator.CrossesBelow, ott), C(pmaxDir, Comparator.Below, Operand.Const(0)) } },
            ShortExit = new RuleGroup { Conditions = { C(support, Comparator.CrossesAbove, ott) } },
        };
    }

    private static void EnsureOnce(string markerName, string sampleName, Func<StrategyDefinition> create, string? folder = null)
    {
        try
        {
            Directory.CreateDirectory(folder ?? Folder);
            string marker = Path.Combine(folder ?? Folder, markerName);
            if (File.Exists(marker)) return;
            if (!File.Exists(PathFor(sampleName, folder))) Save(create(), folder);
            File.WriteAllText(marker, DateTime.UtcNow.ToString("o"));
        }
        catch { /* örnek eklenemezse önemli değil */ }
    }

    public const string MtfSampleName = "Örnek: 4s Trend Filtreli Giriş (MTF)";

    /// <summary>
    /// Çoklu zaman dilimi örneği: 4 saatlik kapanış 4s EMA 50'nin üstündeyken (yükseliş trendi) küçük zaman diliminde
    /// RSI 40'ı yukarı kesince long; trend aşağıdayken RSI 60'ı aşağı kesince short. Silinirse tekrar eklenmez.
    /// </summary>
    public static StrategyDefinition MtfSample()
    {
        var price4h = Operand.Price().OnTimeframe("4h");
        var ema4h = Operand.Of(IndicatorKind.Ema, 50).OnTimeframe("4h");
        var rsi = Operand.Of(IndicatorKind.Rsi, 14);
        return new StrategyDefinition
        {
            Name = MtfSampleName,
            LongEntry = new RuleGroup
            {
                MatchAll = true,
                Conditions =
                {
                    new Condition { Left = price4h, Op = Comparator.Above, Right = ema4h },
                    new Condition { Left = rsi, Op = Comparator.CrossesAbove, Right = Operand.Const(40) },
                }
            },
            LongExit = new RuleGroup
            {
                MatchAll = false,
                Conditions =
                {
                    new Condition { Left = price4h, Op = Comparator.Below, Right = ema4h },
                    new Condition { Left = rsi, Op = Comparator.CrossesBelow, Right = Operand.Const(70) },
                }
            },
            ShortEntry = new RuleGroup
            {
                MatchAll = true,
                Conditions =
                {
                    new Condition { Left = price4h, Op = Comparator.Below, Right = ema4h },
                    new Condition { Left = rsi, Op = Comparator.CrossesBelow, Right = Operand.Const(60) },
                }
            },
            ShortExit = new RuleGroup
            {
                MatchAll = false,
                Conditions =
                {
                    new Condition { Left = price4h, Op = Comparator.Above, Right = ema4h },
                    new Condition { Left = rsi, Op = Comparator.CrossesAbove, Right = Operand.Const(30) },
                }
            },
        };
    }

    public const string BranchSampleName = "Örnek: ADX Rejim (EĞER trend / DEĞİLSE yatay)";

    /// <summary>
    /// Koşullu dal örneği: EĞER ADX(14) > 25 (trend var) → EMA 20/50 kesişimi, +DI/-DI ya da EMA 200 onayıyla (iç içe VEYA grubu);
    /// DEĞİLSE (yatay piyasa) → RSI ortalamaya dönüş. Silinirse tekrar eklenmez.
    /// </summary>
    public static StrategyDefinition BranchSample()
    {
        var adx = Operand.Of(IndicatorKind.Adx, 14, output: 0);
        var plusDi = Operand.Of(IndicatorKind.Adx, 14, output: 1);
        var minusDi = Operand.Of(IndicatorKind.Adx, 14, output: 2);
        var ema20 = Operand.Of(IndicatorKind.Ema, 20);
        var ema50 = Operand.Of(IndicatorKind.Ema, 50);
        var ema200 = Operand.Of(IndicatorKind.Ema, 200);
        var price = Operand.Price();
        var rsi = Operand.Of(IndicatorKind.Rsi, 14);

        return new StrategyDefinition
        {
            Name = BranchSampleName,
            Branches =
            {
                new StrategyBranch
                {
                    Name = "Trend",
                    When = new RuleGroup { Conditions = { new Condition { Left = adx, Op = Comparator.Above, Right = Operand.Const(25) } } },
                    LongEntry = new RuleGroup
                    {
                        MatchAll = true,
                        Conditions = { new Condition { Left = ema20, Op = Comparator.CrossesAbove, Right = ema50, WithinBars = 3 } },
                        Groups =
                        {
                            new RuleGroup
                            {
                                MatchAll = false,
                                Conditions =
                                {
                                    new Condition { Left = plusDi, Op = Comparator.Above, Right = minusDi },
                                    new Condition { Left = price, Op = Comparator.Above, Right = ema200 },
                                }
                            }
                        }
                    },
                    LongExit = new RuleGroup { Conditions = { new Condition { Left = ema20, Op = Comparator.CrossesBelow, Right = ema50 } } },
                    ShortEntry = new RuleGroup
                    {
                        MatchAll = true,
                        Conditions = { new Condition { Left = ema20, Op = Comparator.CrossesBelow, Right = ema50, WithinBars = 3 } },
                        Groups =
                        {
                            new RuleGroup
                            {
                                MatchAll = false,
                                Conditions =
                                {
                                    new Condition { Left = minusDi, Op = Comparator.Above, Right = plusDi },
                                    new Condition { Left = price, Op = Comparator.Below, Right = ema200 },
                                }
                            }
                        }
                    },
                    ShortExit = new RuleGroup { Conditions = { new Condition { Left = ema20, Op = Comparator.CrossesAbove, Right = ema50 } } },
                }
            },
            // DEĞİLSE: yatay piyasa → RSI ortalamaya dönüş
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Below, Right = Operand.Const(30) } } },
            LongExit = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Above, Right = Operand.Const(50) } } },
            ShortEntry = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Above, Right = Operand.Const(70) } } },
            ShortExit = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Below, Right = Operand.Const(50) } } },
        };
    }

    private static void EnsureBranchSample()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string marker = Path.Combine(Folder, ".branch-sample-added");
            if (File.Exists(marker)) return;
            if (!File.Exists(PathFor(BranchSampleName))) Save(BranchSample());
            File.WriteAllText(marker, DateTime.UtcNow.ToString("o"));
        }
        catch { /* örnek eklenemezse önemli değil */ }
    }

    private static void EnsureMtfSample()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string marker = Path.Combine(Folder, ".mtf-sample-added");
            if (File.Exists(marker)) return;
            if (!File.Exists(PathFor(MtfSampleName))) Save(MtfSample());
            File.WriteAllText(marker, DateTime.UtcNow.ToString("o"));
        }
        catch { /* örnek eklenemezse önemli değil */ }
    }

    private static void EnsureBasicSamples()
    {
        if (Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.json").Any(f => !f.EndsWith(PathFor(MtfSampleName)[(Folder.Length + 1)..]))) return;

        var ema20 = Operand.Of(IndicatorKind.Ema, 20);
        var ema50 = Operand.Of(IndicatorKind.Ema, 50);
        Save(new StrategyDefinition
        {
            Name = "Örnek: EMA 20/50 Kesişim",
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = ema20, Op = Comparator.CrossesAbove, Right = ema50 } } },
            ShortEntry = new RuleGroup { Conditions = { new Condition { Left = ema20, Op = Comparator.CrossesBelow, Right = ema50 } } },
        });

        var rsi = Operand.Of(IndicatorKind.Rsi, 14);
        Save(new StrategyDefinition
        {
            Name = "Örnek: RSI Ortalamaya Dönüş",
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Below, Right = Operand.Const(30) } } },
            LongExit = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Above, Right = Operand.Const(50) } } },
            ShortEntry = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Above, Right = Operand.Const(70) } } },
            ShortExit = new RuleGroup { Conditions = { new Condition { Left = rsi, Op = Comparator.Below, Right = Operand.Const(50) } } },
        });

        var macd = Operand.Of(IndicatorKind.Macd, 12, 26, 9, 0);
        var signal = Operand.Of(IndicatorKind.Macd, 12, 26, 9, 1);
        Save(new StrategyDefinition
        {
            Name = "Örnek: MACD + RSI Filtreli",
            LongEntry = new RuleGroup
            {
                MatchAll = true,
                Conditions =
                {
                    new Condition { Left = macd, Op = Comparator.CrossesAbove, Right = signal, WithinBars = 3 },
                    new Condition { Left = rsi, Op = Comparator.Above, Right = Operand.Const(50) },
                }
            },
            ShortEntry = new RuleGroup
            {
                MatchAll = true,
                Conditions =
                {
                    new Condition { Left = macd, Op = Comparator.CrossesBelow, Right = signal, WithinBars = 3 },
                    new Condition { Left = rsi, Op = Comparator.Below, Right = Operand.Const(50) },
                }
            },
        });
    }
}
