using StratejiSearche.Core;

namespace StratejiSearche;

/// <summary>İşlemin kararları nereye gidiyor?</summary>
internal enum DealTarget { Virtual, Testnet, Live }

internal enum DealState { Starting, Running, Stopping, Stopped }

/// <summary>
/// "Paper / Canlı" sekmesindeki tek bir işlem: bir coin üzerinde çalışan bir strateji. Her işlemin kendi sanal bakiyesi,
/// ayarları, veri döngüsü, Telegram göndericisi ve (seçildiyse) borsa emir yürütücüsü vardır; işlemler birbirinden bağımsızdır.
/// </summary>
internal sealed class PaperDeal
{
    public required StrategyDefinition Def { get; init; }
    public required PaperTradingSession Session { get; init; }
    public required BacktestSettings Settings { get; init; }
    public required TimeSpan Span { get; init; }
    public required DealTarget Target { get; init; }

    public string Symbol => Session.Symbol;
    public string Interval => Session.Interval;
    public string Title => $"{Symbol} {Interval}";
    public DealState State { get; set; } = DealState.Starting;
    public DataGridViewRow? Row { get; set; }

    // ---- veri döngüsü
    public PaperTradingRunner? Runner { get; set; }
    public CancellationTokenSource Cts { get; } = new();
    public Task? RunTask { get; set; }
    public TelegramNotifier? Telegram { get; set; }

    // ---- borsa emirleri (Target = Virtual ise boş)
    public TestnetExecutor? Executor { get; set; }
    public ExchangeSlot? Slot { get; set; }
    /// <summary>Canlı işlemin başlatıldığı ayarlar (acil kapat, ayarlar sonradan değişse de bu hesaba gider).</summary>
    public LiveOptions? LiveOptions { get; set; }
    /// <summary>Emir yürütücüsü çalışıyor (durdurma tamamlanana kadar true kalır).</summary>
    public bool ExchangeActive { get; set; }
    /// <summary>Durdurma bir kez yapılır; ikinci isteyen aynı işi bekler.</summary>
    public Task? ExchangeStop { get; set; }
    public bool ExchangeRefreshing { get; set; }
    public decimal ExchangeAmount { get; set; }
    public string ExchangeText { get; set; } = "Borsaya emir kapalı (yalnızca sanal işlem).";
    /// <summary>1 kârda, -1 zararda / hata, 0 nötr.</summary>
    public int ExchangeSign { get; set; }

    private volatile bool _forward;
    /// <summary>Paper kararları borsaya iletilsin mi? (veri iş parçacığından okunur)</summary>
    public bool Forward { get => _forward; set => _forward = value; }

    public bool IsRealMoney => LiveOptions?.IsRealMoney == true;

    public string TargetText => Target == DealTarget.Virtual ? "Sanal"
        : (Target == DealTarget.Testnet ? "Testnet" : "CANLI " + LiveOptions?.ShortName) +
          (State != DealState.Starting && !ExchangeActive ? " (durdu)" : "");

    /// <summary>Paper durumunu emir yürütücüsüne iletir (runner iş parçacığından çağrılır).</summary>
    public void ForwardStatus(PaperStatus st)
    {
        var ex = Executor;
        if (ex == null || !Forward) return;
        ex.OnTarget(st.Direction, st.Direction != 0 ? st.EntryPrice : st.LastPrice, st.LastPrice);
    }
}
