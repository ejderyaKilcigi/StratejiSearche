using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class NewIndicatorTests
{
    private static readonly List<Candle> Data = TestData.RandomWalk(1500, seed: 21);

    public static IEnumerable<object[]> AllOperands()
    {
        foreach (var info in IndicatorCatalog.All)
        {
            if (info.Kind is IndicatorKind.Constant) continue;
            for (int k = 0; k < info.Outputs.Length; k++)
                yield return new object[] { info.Kind, k };
        }
    }

    private static Operand Default(IndicatorKind kind, int output)
    {
        var o = Operand.WithDefaults(kind);
        o.Output = output;
        return o;
    }

    /// <summary>Hiçbir gösterge geleceği görmemeli: ilk N mumdaki değerler, sonradan gelen mumlardan etkilenmemeli.</summary>
    [Theory]
    [MemberData(nameof(AllOperands))]
    public void Indicator_never_uses_future_candles(IndicatorKind kind, int output)
    {
        var o = Default(kind, output);
        var full = IndicatorLibrary.Compute(o, Data);
        var prefix = IndicatorLibrary.Compute(o, Data.Take(1000).ToList());

        for (int i = 0; i < 1000; i++)
        {
            if (double.IsNaN(prefix[i])) { Assert.True(double.IsNaN(full[i]), $"{kind}/{output} i={i}"); continue; }
            Assert.True(Math.Abs(prefix[i] - full[i]) <= 1e-9 * Math.Max(1, Math.Abs(full[i])), $"{kind}/{output} i={i}: {prefix[i]} != {full[i]}");
        }
        Assert.Contains(full, v => !double.IsNaN(v));   // en az bir geçerli değer üretmeli
    }

    /// <summary>Her yeni gösterge stratejide kullanılabilmeli ve backtest çalışmalı.</summary>
    [Theory]
    [InlineData(IndicatorKind.Wma, 0)]
    [InlineData(IndicatorKind.Vwap, 0)]
    [InlineData(IndicatorKind.Supertrend, 0)]
    [InlineData(IndicatorKind.ParabolicSar, 0)]
    [InlineData(IndicatorKind.Ichimoku, 1)]
    [InlineData(IndicatorKind.Donchian, 1)]
    public void Overlay_indicators_work_in_backtest(IndicatorKind kind, int output)
    {
        var line = Default(kind, output);
        var def = new StrategyDefinition
        {
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = Operand.Price(), Op = Comparator.CrossesAbove, Right = line } } },
            ShortEntry = new RuleGroup { Conditions = { new Condition { Left = Operand.Price(), Op = Comparator.CrossesBelow, Right = line } } },
        };
        var r = new BacktestEngine().Run(Data, new RuleBasedStrategy(def).GenerateTargets(Data), new BacktestSettings());
        Assert.True(r.Trades.Count > 5, $"{kind}: {r.Trades.Count} işlem");
    }

    [Fact]
    public void Williams_r_equals_stochastic_k_minus_100()
    {
        var wr = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.WilliamsR, 14), Data);
        var k = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Stochastic, 14, 3), Data);
        for (int i = 13; i < Data.Count; i++) Assert.Equal(k[i] - 100, wr[i], 9);
    }

    [Fact]
    public void Donchian_uses_previous_candles_only()
    {
        var up = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Donchian, 20, 0, 0, 0), Data);
        var dn = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Donchian, 20, 0, 0, 2), Data);
        for (int i = 20; i < Data.Count; i++)
        {
            var prev = Data.Skip(i - 20).Take(20).ToList();
            Assert.Equal(prev.Max(x => (double)x.High), up[i], 9);
            Assert.Equal(prev.Min(x => (double)x.Low), dn[i], 9);
        }
    }

    [Fact]
    public void Parabolic_sar_is_always_outside_the_candle()
    {
        var sar = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.ParabolicSar, 0.02, 0.2), Data);
        for (int i = 2; i < Data.Count; i++)
            Assert.True(sar[i] <= (double)Data[i].Low || sar[i] >= (double)Data[i].High, $"i={i}");
    }

    [Fact]
    public void Supertrend_line_is_on_the_correct_side_of_close()
    {
        var line = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Supertrend, 10, 3, 0, 0), Data);
        var dir = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Supertrend, 10, 3, 0, 1), Data);
        int flips = 0;
        for (int i = 11; i < Data.Count; i++)
        {
            double close = (double)Data[i].Close;
            if (dir[i] == 1) Assert.True(line[i] <= close, $"i={i}");
            else Assert.True(line[i] >= close, $"i={i}");
            if (dir[i] != dir[i - 1]) flips++;
        }
        Assert.True(flips > 5);
    }

    [Theory]
    [InlineData(IndicatorKind.Adx, 0)]
    [InlineData(IndicatorKind.Adx, 1)]
    [InlineData(IndicatorKind.Adx, 2)]
    [InlineData(IndicatorKind.Mfi, 0)]
    public void Bounded_indicators_stay_between_0_and_100(IndicatorKind kind, int output)
    {
        var v = IndicatorLibrary.Compute(Default(kind, output), Data);
        Assert.All(v.Where(x => !double.IsNaN(x)), x => Assert.InRange(x, 0, 100));
    }

    [Fact]
    public void Obv_roc_and_cci_match_hand_calculation()
    {
        var c = TestData.Hourly((10, 10, 10, 10), (10, 11, 10, 11), (11, 11, 9, 9), (9, 9, 9, 9), (9, 12, 9, 12));
        // TestData.Hourly hacmi her mum için 1000
        var obv = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Obv), c);
        Assert.Equal(new[] { 0.0, 1000, 0, 0, 1000 }, obv);

        var roc = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Roc, 2), c);
        Assert.Equal((9.0 / 10 - 1) * 100, roc[2], 9);
        Assert.Equal((12.0 / 9 - 1) * 100, roc[4], 9);

        var flat = TestData.Flat(30);
        var cci = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Cci, 20), flat);
        Assert.Equal(0, cci[25]);
    }

    [Fact]
    public void Vwap_resets_each_utc_day()
    {
        // 23:00 ve 00:00 mumları: yeni günde VWAP o mumun tipik fiyatına eşit olmalı
        var t = new DateTime(2025, 1, 1, 22, 0, 0, DateTimeKind.Utc);
        var c = new List<Candle>
        {
            new(t, 100, 100, 100, 100, 10),
            new(t.AddHours(1), 200, 200, 200, 200, 10),
            new(t.AddHours(2), 300, 330, 270, 300, 5),
        };
        var v = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Vwap), c);
        Assert.Equal(150, v[1], 9);
        Assert.Equal(300, v[2], 9);
    }

    [Fact]
    public void Strategy_with_new_indicators_round_trips_through_json_store_format()
    {
        var def = new StrategyDefinition
        {
            Name = "ADX + Supertrend",
            LongEntry = new RuleGroup
            {
                Conditions =
                {
                    new Condition { Left = Operand.Of(IndicatorKind.Supertrend, 10, 3, 0, 1), Op = Comparator.CrossesAbove, Right = Operand.Const(0) },
                    new Condition { Left = Operand.Of(IndicatorKind.Adx, 14), Op = Comparator.Above, Right = Operand.Const(25) },
                }
            }
        };
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        string json = System.Text.Json.JsonSerializer.Serialize(def, options);
        Assert.Contains("\"Supertrend\"", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<StrategyDefinition>(json, options)!;
        Assert.Equal(def.LongEntry.Conditions[1].Left.Key(), back.LongEntry.Conditions[1].Left.Key());
    }
}
