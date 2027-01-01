namespace StratejiSearche.Core;

/// <summary>
/// 30 dakikalık ya da 1 saatlik grafik için parametreleri seçilmiş hazır strateji ve denetim sonucu.
/// Dev: kilitli dönemden önceki geliştirme dönemi. Locked: seçimde hiç kullanılmayan son 12 ay. Yüzdeler BTC ve ETH'nin eşit ağırlıklı ortalamasıdır.
/// </summary>
public record PresetStrategy(string TemplateId, string Interval, double Param1, double Param2,
    double DevReturnPct, double DevSharpe, double DevDrawdownPct, int DevTrades,
    double LockedReturnPct, double LockedSharpe, double LockedDrawdownPct, int LockedTrades,
    RobustnessVerdict Verdict, int Passed, int Evaluated)
{
    public string Name => $"Hazır {Interval}: {PresetStrategies.ShortName(TemplateId)}";

    public StrategyDefinition Build()
    {
        var def = ShortTermStrategies.All.First(t => t.Id == TemplateId).Build(new[] { Param1, Param2 });
        def.Name = Name;
        return def;
    }
}

/// <summary>
/// Strateji listesine eklenen altı hazır strateji (30m ve 1h). Parametreler ShortTermStrategies ızgaralarından, yalnızca
/// <see cref="LockedFrom"/> öncesindeki BTC ve ETH verisiyle (en yüksek Sharpe) seçildi; kilitli dönem seçimden sonra bir kez
/// hesaplandı ve sonuca bakılarak hiçbir ayar değiştirilmedi. Sonuçlar kötüyse de olduğu gibi yazılıdır.
/// Koşullar: kaldıraç 1x, sabit stop ve hedef yok (stratejinin kendi ATR stopu var), yön başına %0,05 komisyon ve %0,02 kayma,
/// 8 saatte %0,01 funding, long ve short açık, düzeltilmiş Sharpe için 198 deneme. SOL yalnızca görülmemiş coin kontrolünde kullanıldı.
/// 30m mumları yerel 15m mumlarından birleştirildi. Son veri: 1h 2026-12-20; 30m BTC 2026-12-18, ETH 2026-12-20.
/// Parametre ya da kural değişirse denetim yeniden yapılmalı ve bu tablo güncellenmelidir.
/// </summary>
public static class PresetStrategies
{
    public static readonly DateTime DataFrom = new(2021, 6, 19, 0, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime LockedFrom = new(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime AuditedAt = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public const string AuditConditions = "1x kaldıraç, sabit stop yok, yön başına %0,05 komisyon + %0,02 kayma, 8 saatte %0,01 funding; BTC ve ETH";

    public static readonly IReadOnlyList<PresetStrategy> All = new PresetStrategy[]
    {
        new("keltner", "30m", 50, 4, 121.9, 0.69, 42.1, 1120, 11.8, 0.49, 23.6, 250, RobustnessVerdict.Rejected, 7, 10),
        new("trend-vote", "30m", 480, 2, 94.0, 0.59, 33.1, 668, -16.6, -0.47, 30.9, 140, RobustnessVerdict.Rejected, 6, 10),
        new("ema-slow", "30m", 100, 400, 81.6, 0.57, 35.1, 472, -25.4, -0.92, 34.2, 105, RobustnessVerdict.Rejected, 7, 10),
        new("donchian", "30m", 192, 8, 59.7, 0.48, 33.3, 530, -27.0, -1.03, 40.8, 120, RobustnessVerdict.Rejected, 6, 10),
        new("momentum", "30m", 384, 2, 92.6, 0.60, 36.2, 933, -10.0, -0.23, 29.5, 197, RobustnessVerdict.Rejected, 6, 10),
        new("ema-fast", "30m", 12, 34, -88.3, -0.60, 91.7, 4854, -35.7, -0.61, 54.3, 1088, RobustnessVerdict.Rejected, 2, 10),
        new("keltner", "1h", 100, 4, 148.0, 0.72, 33.7, 552, -0.5, 0.16, 39.0, 128, RobustnessVerdict.Doubtful, 7, 10),
        new("trend-vote", "1h", 288, 2, 141.1, 0.72, 43.2, 414, -10.1, -0.16, 34.1, 98, RobustnessVerdict.Rejected, 6, 10),
        new("ema-slow", "1h", 50, 400, 176.8, 0.84, 36.5, 266, 3.7, 0.27, 24.6, 55, RobustnessVerdict.Doubtful, 8, 10),
        new("donchian", "1h", 192, 4, 91.1, 0.86, 15.1, 277, -6.4, -0.39, 15.1, 53, RobustnessVerdict.Rejected, 7, 10),
        new("momentum", "1h", 192, 4, 99.4, 0.59, 37.7, 522, 29.5, 0.93, 25.0, 96, RobustnessVerdict.Rejected, 6, 10),
        new("ema-fast", "1h", 12, 34, -84.1, -0.49, 85.4, 2423, -21.3, -0.27, 49.8, 528, RobustnessVerdict.Rejected, 2, 10),
    };

    private static readonly Lazy<Dictionary<string, PresetStrategy>> ByRules =
        new(() => All.ToDictionary(p => AuditStore.KeyFor(p.Build(), p.Interval)));

    public static string ShortName(string templateId) => templateId switch
    {
        "keltner" => "Keltner Kırılımı",
        "trend-vote" => "Trend Oylaması",
        "ema-slow" => "Yavaş EMA",
        "donchian" => "Kanal Kırılımı",
        "momentum" => "Momentum",
        "ema-fast" => "Hızlı EMA Kesişimi",
        _ => templateId
    };

    /// <summary>Kuralları bu zaman diliminin hazır stratejisiyle birebir aynıysa onu döndürür (adı değişmiş olabilir).</summary>
    public static PresetStrategy? Find(StrategyDefinition def, string interval) =>
        ByRules.Value.GetValueOrDefault(AuditStore.KeyFor(def, interval));
}
