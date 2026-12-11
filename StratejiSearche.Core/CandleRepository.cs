using Microsoft.Data.Sqlite;

namespace StratejiSearche.Core;

/// <summary>
/// Mumları SQLite'ta saklar. Sadece eksik kısmı Binance'ten çeker.
/// Henüz kapanmamış (devam eden) mumlar kaydedilmez ve döndürülmez.
/// </summary>
public class CandleRepository
{
    private static readonly Dictionary<string, long> IntervalMs = new()
    {
        ["1m"] = 60_000,
        ["5m"] = 300_000,
        ["15m"] = 900_000,
        ["30m"] = 1_800_000,
        ["1h"] = 3_600_000,
        ["4h"] = 14_400_000,
        ["1d"] = 86_400_000,
    };

    private readonly BinanceDataService _binance;
    private readonly string _connStr;

    public static string DbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "StratejiSearche", "candles.db");

    public CandleRepository(BinanceDataService binance)
    {
        _binance = binance;
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        _connStr = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
        Init();
    }

    private void Init()
    {
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS candles(
                symbol TEXT NOT NULL, interval TEXT NOT NULL, open_time INTEGER NOT NULL,
                open REAL NOT NULL, high REAL NOT NULL, low REAL NOT NULL,
                close REAL NOT NULL, volume REAL NOT NULL,
                PRIMARY KEY(symbol, interval, open_time));
            CREATE TABLE IF NOT EXISTS coverage(
                symbol TEXT NOT NULL, interval TEXT NOT NULL, covered_from INTEGER NOT NULL,
                PRIMARY KEY(symbol, interval));";
        cmd.ExecuteNonQuery();
    }

    public async Task<List<Candle>> GetCandlesAsync(
        string symbol, string interval, DateTime startUtc, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        long span = IntervalMs[interval];
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long startMs = new DateTimeOffset(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        long lastClosedOpen = nowMs - span;   // bu açılıştan büyük olan mum henüz kapanmamıştır

        long? coveredFrom = GetCoveredFrom(symbol, interval);
        long? lastCached = GetMaxOpenTime(symbol, interval);

        // 1) İstenen başlangıç, daha önce kapsanandan eskiyse baş kısmı çek
        if (coveredFrom != null && startMs < coveredFrom.Value)
        {
            progress?.Report($"{symbol} {interval}: eski veri indiriliyor...");
            var head = await _binance.GetCandlesAsync(symbol, interval,
                FromMs(startMs), FromMs(coveredFrom.Value - 1), ct);
            Store(symbol, interval, head, lastClosedOpen);
            SetCoveredFrom(symbol, interval, startMs);
        }

        // 2) Sondaki eksik kısım (ya da hiç veri yoksa tamamı)
        long fetchFrom = lastCached != null ? lastCached.Value + 1 : startMs;
        if (fetchFrom <= lastClosedOpen)
        {
            progress?.Report($"{symbol} {interval}: yeni veri indiriliyor...");
            var tail = await _binance.GetCandlesAsync(symbol, interval,
                FromMs(fetchFrom), FromMs(nowMs), ct);
            Store(symbol, interval, tail, lastClosedOpen);
        }

        if (coveredFrom == null) SetCoveredFrom(symbol, interval, startMs);

        return Load(symbol, interval, startMs, lastClosedOpen);
    }

    // ------------------------------------------------------------ yardımcılar

    private static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

    private long? GetCoveredFrom(string symbol, string interval)
    {
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT covered_from FROM coverage WHERE symbol=$s AND interval=$i";
        cmd.Parameters.AddWithValue("$s", symbol);
        cmd.Parameters.AddWithValue("$i", interval);
        var v = cmd.ExecuteScalar();
        return v == null || v is DBNull ? null : Convert.ToInt64(v);
    }

    private void SetCoveredFrom(string symbol, string interval, long ms)
    {
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO coverage(symbol, interval, covered_from) VALUES($s,$i,$f)";
        cmd.Parameters.AddWithValue("$s", symbol);
        cmd.Parameters.AddWithValue("$i", interval);
        cmd.Parameters.AddWithValue("$f", ms);
        cmd.ExecuteNonQuery();
    }

    private long? GetMaxOpenTime(string symbol, string interval)
    {
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT MAX(open_time) FROM candles WHERE symbol=$s AND interval=$i";
        cmd.Parameters.AddWithValue("$s", symbol);
        cmd.Parameters.AddWithValue("$i", interval);
        var v = cmd.ExecuteScalar();
        return v == null || v is DBNull ? null : Convert.ToInt64(v);
    }

    private void Store(string symbol, string interval, List<Candle> candles, long lastClosedOpen)
    {
        if (candles.Count == 0) return;
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"INSERT OR IGNORE INTO candles(symbol,interval,open_time,open,high,low,close,volume)
                            VALUES($s,$i,$t,$o,$h,$l,$c,$v)";
        var pS = cmd.Parameters.Add("$s", SqliteType.Text);
        var pI = cmd.Parameters.Add("$i", SqliteType.Text);
        var pT = cmd.Parameters.Add("$t", SqliteType.Integer);
        var pO = cmd.Parameters.Add("$o", SqliteType.Real);
        var pH = cmd.Parameters.Add("$h", SqliteType.Real);
        var pL = cmd.Parameters.Add("$l", SqliteType.Real);
        var pC = cmd.Parameters.Add("$c", SqliteType.Real);
        var pV = cmd.Parameters.Add("$v", SqliteType.Real);

        foreach (var c in candles)
        {
            long t = new DateTimeOffset(DateTime.SpecifyKind(c.OpenTime, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
            if (t > lastClosedOpen) continue;   // kapanmamış mumu kaydetme
            pS.Value = symbol; pI.Value = interval; pT.Value = t;
            pO.Value = (double)c.Open; pH.Value = (double)c.High; pL.Value = (double)c.Low;
            pC.Value = (double)c.Close; pV.Value = (double)c.Volume;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private List<Candle> Load(string symbol, string interval, long fromMs, long toMs)
    {
        var list = new List<Candle>();
        using var con = new SqliteConnection(_connStr);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = @"SELECT open_time,open,high,low,close,volume FROM candles
                            WHERE symbol=$s AND interval=$i AND open_time>=$f AND open_time<=$t
                            ORDER BY open_time";
        cmd.Parameters.AddWithValue("$s", symbol);
        cmd.Parameters.AddWithValue("$i", interval);
        cmd.Parameters.AddWithValue("$f", fromMs);
        cmd.Parameters.AddWithValue("$t", toMs);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Candle(FromMs(r.GetInt64(0)),
                (decimal)r.GetDouble(1), (decimal)r.GetDouble(2), (decimal)r.GetDouble(3),
                (decimal)r.GetDouble(4), (decimal)r.GetDouble(5)));
        return list;
    }
}