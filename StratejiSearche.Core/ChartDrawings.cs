using System.Globalization;

namespace StratejiSearche.Core;

/// <summary>Grafik üzerine elle çizilen araç türleri.</summary>
public enum DrawingKind
{
    TrendLine, HorizontalLine, VerticalLine, Rectangle, Measure,
    FibRetracement, FibExtension, FibFan, FibTimeZones
}

/// <summary>
/// Grafikteki bir çizim. Noktalar veri koordinatındadır: X = mum zamanı (OADate), Y = fiyat.
/// Zamana bağlı olduğu için aynı sembolün her zaman diliminde aynı yerde görünür.
/// </summary>
public class ChartDrawing
{
    public DrawingKind Kind { get; set; }
    public List<double> X { get; set; } = new();
    public List<double> Y { get; set; } = new();
    public string Color { get; set; } = "#2962FF";
    /// <summary>Çizimin bulunduğu panel: "price" ya da gösterge paneli ("rsi", "macd" ...).</summary>
    public string Panel { get; set; } = "price";

    /// <summary>Çizimi bitirmek için gereken nokta sayısı.</summary>
    public static int PointsNeeded(DrawingKind k) => k switch
    {
        DrawingKind.HorizontalLine or DrawingKind.VerticalLine => 1,
        DrawingKind.FibExtension => 3,
        _ => 2
    };

    public static string DisplayName(DrawingKind k) => k switch
    {
        DrawingKind.TrendLine => "Trend çizgisi",
        DrawingKind.HorizontalLine => "Yatay çizgi",
        DrawingKind.VerticalLine => "Dikey çizgi",
        DrawingKind.Rectangle => "Dikdörtgen",
        DrawingKind.Measure => "Ölçüm",
        DrawingKind.FibRetracement => "Fibonacci düzeltme",
        DrawingKind.FibExtension => "Fibonacci uzatma (trend bazlı)",
        DrawingKind.FibFan => "Fibonacci yelpaze",
        DrawingKind.FibTimeZones => "Fibonacci zaman bölgeleri",
        _ => k.ToString()
    };
}

/// <summary>Çizimin ekrana basılacak parçaları (hepsi veri koordinatında).</summary>
public class DrawingShape
{
    public record Segment(double X1, double Y1, double X2, double Y2, bool Dashed = false, bool Faint = false);
    public record Label(double X, double Y, string Text, bool Right = false, bool Above = false);
    public record Box(double X1, double Y1, double X2, double Y2, string? FillHex = null);

    public List<Segment> Segments { get; } = new();
    public List<Label> Labels { get; } = new();
    public List<Box> Boxes { get; } = new();
    /// <summary>Sonsuz yatay / dikey çizgiler.</summary>
    public List<double> HLines { get; } = new();
    public List<double> VLines { get; } = new();
}

/// <summary>Çizimlerin geometrisi: Fibonacci seviyeleri, ölçüm metni vb. Arayüzden bağımsızdır (test edilebilir).</summary>
public static class DrawingGeometry
{
    public static readonly double[] RetracementLevels = { 0, 0.236, 0.382, 0.5, 0.618, 0.786, 1 };
    public static readonly double[] ExtensionLevels = { 0, 0.382, 0.618, 1, 1.272, 1.618, 2.618 };
    public static readonly double[] FanLevels = { 0.236, 0.382, 0.5, 0.618, 0.786 };
    public static readonly int[] TimeZoneNumbers = { 0, 1, 2, 3, 5, 8, 13, 21, 34, 55, 89, 144 };

    /// <summary>Fiyatı, büyüklüğüne göre uygun ondalıkla yazar.</summary>
    public static string FormatPrice(double v)
    {
        double a = Math.Abs(v);
        string fmt = a >= 1000 ? "#,0.00" : a >= 1 ? "0.0000" : a >= 0.01 ? "0.00000" : "0.00000000";
        return v.ToString(fmt, CultureInfo.GetCultureInfo("tr-TR"));
    }

    /// <summary>Düzeltme seviyesi: 0 = ikinci nokta (B), 1 = ilk nokta (A).</summary>
    public static double RetracementPrice(double a, double b, double level) => b - (b - a) * level;

    /// <summary>Trend bazlı uzatma: C noktasından A→B hareketinin oranı kadar.</summary>
    public static double ExtensionPrice(double a, double b, double c, double level) => c + (b - a) * level;

    /// <summary>Ölçüm metni: fiyat farkı, yüzde, mum sayısı ve süre.</summary>
    public static string MeasureText(double x1, double y1, double x2, double y2, double barDays)
    {
        double diff = y2 - y1;
        double pct = y1 != 0 ? diff / y1 * 100 : 0;
        int bars = barDays > 0 ? (int)Math.Round(Math.Abs(x2 - x1) / barDays) : 0;
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string sign = diff >= 0 ? "+" : "−";
        return $"{sign}{FormatPrice(Math.Abs(diff))} ({sign}{Math.Abs(pct).ToString("0.00", tr)}%)\n{bars} mum · {Duration(Math.Abs(x2 - x1))}";
    }

    public static string Duration(double days)
    {
        var t = TimeSpan.FromDays(days);
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}g {t.Hours}sa";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}sa {t.Minutes}dk";
        return $"{(int)Math.Round(t.TotalMinutes)}dk";
    }

    /// <summary>
    /// Çizimin parçalarını üretir. Eksik noktalı (yapım aşamasındaki) çizimler için de çalışır:
    /// o ana kadar verilen noktalarla çizilebilen kısmı döner.
    /// </summary>
    public static DrawingShape Build(ChartDrawing d, double barDays)
    {
        var s = new DrawingShape();
        var x = d.X; var y = d.Y;
        int n = Math.Min(x.Count, y.Count);
        if (n == 0) return s;
        double span = n >= 2 ? x[1] - x[0] : 0;

        switch (d.Kind)
        {
            case DrawingKind.HorizontalLine:
                s.HLines.Add(y[0]);
                break;

            case DrawingKind.VerticalLine:
                s.VLines.Add(x[0]);
                break;

            case DrawingKind.TrendLine:
                if (n >= 2) s.Segments.Add(new(x[0], y[0], x[1], y[1]));
                break;

            case DrawingKind.Rectangle:
                if (n >= 2) s.Boxes.Add(new(x[0], y[0], x[1], y[1]));
                break;

            case DrawingKind.Measure:
                if (n >= 2)
                {
                    bool up = y[1] >= y[0];
                    s.Boxes.Add(new(x[0], y[0], x[1], y[1], up ? "#26A69A" : "#EF5350"));
                    double mx = (x[0] + x[1]) / 2;
                    s.Segments.Add(new(mx, y[0], mx, y[1]));
                    s.Segments.Add(new(x[0], (y[0] + y[1]) / 2, x[1], (y[0] + y[1]) / 2, Dashed: true));
                    s.Labels.Add(new(mx, y[1], MeasureText(x[0], y[0], x[1], y[1], barDays), Above: up));
                }
                break;

            case DrawingKind.FibRetracement:
                if (n >= 2)
                {
                    double x1 = Math.Min(x[0], x[1]), x2 = Math.Max(x[0], x[1]);
                    s.Segments.Add(new(x[0], y[0], x[1], y[1], Dashed: true, Faint: true));
                    foreach (var lv in RetracementLevels)
                    {
                        double p = RetracementPrice(y[0], y[1], lv);
                        s.Segments.Add(new(x1, p, x2, p));
                        s.Labels.Add(new(x1, p, $"{lv.ToString("0.###", CultureInfo.InvariantCulture)} ({FormatPrice(p)})"));
                    }
                    // 0.382 - 0.618 arası (altın bölge) hafif boyanır
                    s.Boxes.Add(new(x1, RetracementPrice(y[0], y[1], 0.382), x2, RetracementPrice(y[0], y[1], 0.618), "#FFB300"));
                }
                break;

            case DrawingKind.FibExtension:
                if (n >= 2) s.Segments.Add(new(x[0], y[0], x[1], y[1], Dashed: true, Faint: true));
                if (n >= 3)
                {
                    s.Segments.Add(new(x[1], y[1], x[2], y[2], Dashed: true, Faint: true));
                    double w = Math.Max(Math.Abs(x[1] - x[0]), Math.Abs(x[2] - x[1]));
                    double x1 = x[2], x2 = x[2] + w;
                    foreach (var lv in ExtensionLevels)
                    {
                        double p = ExtensionPrice(y[0], y[1], y[2], lv);
                        s.Segments.Add(new(x1, p, x2, p));
                        s.Labels.Add(new(x1, p, $"{lv.ToString("0.###", CultureInfo.InvariantCulture)} ({FormatPrice(p)})"));
                    }
                }
                break;

            case DrawingKind.FibFan:
                if (n >= 2 && span != 0)
                {
                    s.Segments.Add(new(x[0], y[0], x[1], y[1], Dashed: true, Faint: true));
                    double reach = x[0] + span * 4;   // ışınlar ikinci noktanın 4 katı ileri uzar
                    foreach (var lv in FanLevels.Append(0))
                    {
                        double py = y[1] - (y[1] - y[0]) * lv;        // B'nin zamanındaki seviye
                        double slope = (py - y[0]) / span;
                        double ey = y[0] + slope * (reach - x[0]);
                        s.Segments.Add(new(x[0], y[0], reach, ey));
                        if (lv > 0) s.Labels.Add(new(x[1], py, lv.ToString("0.###", CultureInfo.InvariantCulture), Right: true));
                    }
                }
                break;

            case DrawingKind.FibTimeZones:
                if (n >= 2 && span != 0)
                {
                    foreach (var z in TimeZoneNumbers)
                    {
                        double vx = x[0] + span * z;
                        s.VLines.Add(vx);
                        s.Labels.Add(new(vx, Math.Max(y[0], y[1]), z.ToString(CultureInfo.InvariantCulture), Right: true));
                    }
                }
                break;
        }
        return s;
    }

    /// <summary>Bir noktanın doğru parçasına uzaklığı (piksel hesapları için).</summary>
    public static double DistanceToSegment(double px, double py, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double len2 = dx * dx + dy * dy;
        double t = len2 == 0 ? 0 : Math.Clamp(((px - x1) * dx + (py - y1) * dy) / len2, 0, 1);
        double cx = x1 + t * dx, cy = y1 + t * dy;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
    }
}

/// <summary>
/// Kullanıcının yazdığı fiyatları okur ve giriş kutuları için yazar. "40.016,21", "40016,21", "40,016.21" ve "40016.21"
/// hepsi aynı sayı olarak okunur: iki ayırıcı varsa sondaki ondalıktır; tek ayırıcı birden çok kez geçiyorsa binlik ayırıcıdır.
/// </summary>
public static class PriceText
{
    public static bool TryParse(string? text, out double value, CultureInfo? culture = null)
    {
        value = 0;
        culture ??= CultureInfo.CurrentCulture;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = new string(text.Where(ch => !char.IsWhiteSpace(ch) && ch != ' ' && ch != '\'').ToArray());
        int lastDot = s.LastIndexOf('.'), lastComma = s.LastIndexOf(',');
        char? dec = null;
        if (lastDot >= 0 && lastComma >= 0) dec = lastDot > lastComma ? '.' : ',';
        else if (lastDot >= 0 || lastComma >= 0)
        {
            char sep = lastDot >= 0 ? '.' : ',';
            int count = s.Count(ch => ch == sep);
            int digitsAfter = s.Length - s.LastIndexOf(sep) - 1;
            string group = culture.NumberFormat.NumberGroupSeparator;
            if (count > 1) dec = null;                                            // 1.234.567
            else if (digitsAfter == 3 && group == sep.ToString() && s.IndexOf(sep) > 0) dec = null;   // tr-TR'de 40.016 = 40016
            else dec = sep;
        }
        char thousands = dec == '.' ? ',' : '.';
        if (dec == null) s = s.Replace(".", "").Replace(",", "");
        else s = s.Replace(thousands.ToString(), "").Replace(dec.Value, '.');
        return double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    /// <summary>Giriş kutusu için: binlik ayırıcı yok, ondalık ayırıcı bilgisayarın ayarındaki gibi.</summary>
    public static string Format(double v, CultureInfo? culture = null)
    {
        double a = Math.Abs(v);
        string fmt = a >= 1000 ? "0.##" : a >= 1 ? "0.####" : a >= 0.01 ? "0.######" : "0.##########";
        return v.ToString(fmt, culture ?? CultureInfo.CurrentCulture);
    }
}
