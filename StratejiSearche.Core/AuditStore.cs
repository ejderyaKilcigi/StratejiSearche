using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StratejiSearche.Core;

/// <param name="BuiltIn">Kullanıcının kendi denetimi değil, uygulamayla gelen hazır strateji denetimi.</param>
public record AuditRecord(DateTime Utc, string Interval, RobustnessVerdict Verdict, int Passed, int Evaluated, bool BuiltIn = false);

/// <summary>
/// Son aşırı uyum denetimi sonuçları (%AppData%\StratejiSearche\audits.json). Anahtar stratejinin adı değil kurallarıdır:
/// strateji değiştirilirse eski denetim geçersiz olur, yalnızca adı değişirse geçerli kalır.
/// </summary>
public static class AuditStore
{
    private static readonly object Gate = new();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "audits.json");

    public static string KeyFor(StrategyDefinition def, string interval)
    {
        var copy = ParameterSweep.Clone(def);
        copy.Name = "";
        return interval + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(copy))))[..24];
    }

    /// <summary>Kullanıcının kendi denetimi; yoksa hazır stratejinin uygulamayla gelen denetimi; o da yoksa null.</summary>
    public static AuditRecord? Find(StrategyDefinition def, string interval, string? path = null)
    {
        lock (Gate)
            if (Load(path ?? DefaultPath).GetValueOrDefault(KeyFor(def, interval)) is { } own) return own;
        return PresetStrategies.Find(def, interval) is { } p
            ? new AuditRecord(PresetStrategies.AuditedAt, interval, p.Verdict, p.Passed, p.Evaluated, BuiltIn: true) : null;
    }

    public static void Save(IEnumerable<RobustnessReport> reports, string? path = null)
    {
        path ??= DefaultPath;
        lock (Gate)
        {
            var all = Load(path);
            foreach (var r in reports)
                all[KeyFor(r.Strategy, r.Interval)] = new AuditRecord(DateTime.UtcNow, r.Interval, r.Verdict, r.Passed, r.Evaluated);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all));
            File.Move(tmp, path, true);
        }
    }

    /// <summary>Canlı işlem onayında gösterilecek tek satır.</summary>
    public static string Describe(AuditRecord? a) => a == null
        ? "Aşırı uyum denetimi: YAPILMADI (Optimizasyon > Aşırı Uyum Denetimi)"
        : $"Aşırı uyum denetimi: {(a.Verdict switch { RobustnessVerdict.Robust => "Sağlam", RobustnessVerdict.Doubtful => "ŞÜPHELİ", _ => "ELENDİ" })} " +
          $"({a.Passed}/{a.Evaluated} kontrol geçti, {a.Utc.ToLocalTime():dd.MM.yyyy}{(a.BuiltIn ? ", hazır strateji denetimi" : "")})";

    private static Dictionary<string, AuditRecord> Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<Dictionary<string, AuditRecord>>(File.ReadAllText(path)) ?? new();
        }
        catch { /* bozuk dosya: denetim yapılmamış sayılır */ }
        return new();
    }
}
