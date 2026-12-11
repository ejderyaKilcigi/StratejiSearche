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

    public static List<StrategyDefinition> LoadAll()
    {
        var list = new List<StrategyDefinition>();
        if (!Directory.Exists(Folder)) return list;

        foreach (var file in Directory.GetFiles(Folder, "*.json"))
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

    public static void Save(StrategyDefinition def)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(PathFor(def.Name), JsonSerializer.Serialize(def, Options));
    }

    public static void Delete(string name)
    {
        string path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    private static string PathFor(string name)
    {
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return Path.Combine(Folder, name + ".json");
    }

    /// <summary>Klasör boşsa örnek stratejileri oluşturur.</summary>
    public static void EnsureSamples()
    {
        if (Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.json").Length > 0) return;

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