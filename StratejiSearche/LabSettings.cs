using System.Text.Json;

namespace StratejiSearche;

/// <summary>
/// Strateji Laboratuvarı'nın son ayarları (%AppData%\StratejiSearche\lab.json): sembol, zaman dilimi, gün, strateji,
/// risk ayarları, açık sekmeler ve pencere konumu. Program yeniden açıldığında kaldığı yerden devam eder.
/// </summary>
internal class LabSettings
{
    public string Symbol { get; set; } = "BTCUSDT";
    public string Interval { get; set; } = "1h";
    public int Days { get; set; } = 365;
    public string? Strategy { get; set; }
    public decimal Leverage { get; set; } = 1;
    public decimal StopLoss { get; set; } = 3;
    public decimal TakeProfit { get; set; }
    public decimal Funding { get; set; } = 0.01m;
    public decimal Fee { get; set; } = 0.05m;
    public decimal Slippage { get; set; } = 0.02m;
    public bool Long { get; set; } = true;
    public bool Short { get; set; } = true;
    public decimal PaperCapital { get; set; } = 10_000;

    public int MainTab { get; set; }
    public int BacktestTab { get; set; }
    public int OptimizationTab { get; set; }

    /// <summary>Normal (büyütülmemiş) pencere konumu; boşsa varsayılan.</summary>
    public int[]? Bounds { get; set; }
    public bool Maximized { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StratejiSearche", "lab.json");

    public static LabSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<LabSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* bozuk dosya: varsayılanlar */ }
        return new();
    }

    public void Save()
    {
        try { SettingsFile.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch { /* kaydedilemezse bir sonraki açılışta varsayılanlar */ }
    }
}
