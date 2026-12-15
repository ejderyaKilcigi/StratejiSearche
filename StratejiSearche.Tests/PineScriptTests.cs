using StratejiSearche.Core;
using StratejiSearche.Core.Pine;

namespace StratejiSearche.Tests;

/// <summary>Pine Script yorumlayıcısı: sözdizimi, ta.* fonksiyonları, girdiler, çıktılar ve strateji bağlantısı.</summary>
public class PineScriptTests
{
    private static readonly List<Candle> Data = TestData.RandomWalk(600, seed: 11);

    private static double[] Run(string code, int output = 0, IReadOnlyList<Candle>? data = null) =>
        PineScript.Compile(code).Run(data ?? Data)[output];

    private static void AssertSame(double[] expected, double[] actual, int from, string what, double tol = 1e-7)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = from; i < expected.Length; i++)
        {
            if (double.IsNaN(expected[i])) { Assert.True(double.IsNaN(actual[i]), $"{what} i={i}: NaN bekleniyordu, {actual[i]} bulundu"); continue; }
            double t = tol * Math.Max(1, Math.Abs(expected[i]));
            Assert.True(Math.Abs(expected[i] - actual[i]) <= t, $"{what} i={i}: beklenen {expected[i]}, bulunan {actual[i]}");
        }
    }

    private static double[] Lib(IndicatorKind k, double p1 = 0, double p2 = 0, double p3 = 0, int output = 0) =>
        IndicatorLibrary.Compute(Operand.Of(k, p1, p2, p3, output), Data);

    // ------------------------------------------------------------------ ta.* fonksiyonları kütüphaneyle aynı sonucu verir

    [Fact]
    public void Sma_Rsi_Atr_Wma_MatchLibrary()
    {
        AssertSame(Lib(IndicatorKind.Sma, 20), Run("indicator('x')\nplot(ta.sma(close, 20))"), 0, "SMA");
        AssertSame(Lib(IndicatorKind.Rsi, 14), Run("indicator('x')\nplot(ta.rsi(close, 14))"), 0, "RSI");
        AssertSame(Lib(IndicatorKind.Wma, 10), Run("indicator('x')\nplot(ta.wma(close, 10))"), 0, "WMA");
        // ATR: Pine ilk mumda tr = high - low kullanır, kütüphane kullanmaz; yeterli mumdan sonra aynıdır
        AssertSame(Lib(IndicatorKind.Atr, 14), Run("indicator('x')\nplot(ta.atr(14))"), 300, "ATR", 1e-6);
    }

    [Fact]
    public void Ema_Macd_Bollinger_MatchLibraryAfterWarmup()
    {
        AssertSame(Lib(IndicatorKind.Ema, 20), Run("indicator('x')\nplot(ta.ema(close, 20))"), 200, "EMA", 1e-6);
        const string macd = "indicator('x')\n[m, s, h] = ta.macd(close, 12, 26, 9)\nplot(m)\nplot(s)\nplot(h)";
        AssertSame(Lib(IndicatorKind.Macd, 12, 26, 9, 0), Run(macd, 0), 300, "MACD", 1e-6);
        AssertSame(Lib(IndicatorKind.Macd, 12, 26, 9, 1), Run(macd, 1), 300, "MACD sinyal", 1e-6);
        const string bb = "indicator('x')\n[mid, up, lo] = ta.bb(close, 20, 2)\nplot(up)\nplot(mid)\nplot(lo)";
        AssertSame(Lib(IndicatorKind.Bollinger, 20, 2, 0, 0), Run(bb, 0), 0, "BB üst", 1e-6);
        AssertSame(Lib(IndicatorKind.Bollinger, 20, 2, 0, 2), Run(bb, 2), 0, "BB alt", 1e-6);
    }

    [Fact]
    public void Cci_Stoch_Obv_MatchLibrary()
    {
        AssertSame(Lib(IndicatorKind.Cci, 20), Run("indicator('x')\nplot(ta.cci(hlc3, 20))"), 0, "CCI", 1e-6);
        AssertSame(Lib(IndicatorKind.Stochastic, 14, 3, 0, 0), Run("indicator('x')\nplot(ta.stoch(close, high, low, 14))"), 0, "Stoch %K", 1e-6);
        AssertSame(Lib(IndicatorKind.Obv), Run("indicator('x')\nplot(ta.obv)"), 0, "OBV", 1e-6);
    }

    // ------------------------------------------------------------------ dil özellikleri

    [Fact]
    public void Variables_History_Var_And_Ternary()
    {
        var data = TestData.Hourly((1, 1, 1, 1), (2, 2, 2, 2), (3, 3, 3, 3), (4, 4, 4, 4));
        const string code = @"//@version=5
indicator(""test"")
var toplam = 0.0
toplam := toplam + close
fark = close - close[1]
sayac = 0
sayac := sayac + 1
plot(toplam, ""Toplam"")
plot(fark)
plot(close > 2 ? 10 : -10)
plot(toplam[2])
plot(sayac)";
        var s = PineScript.Compile(code);
        var o = s.Run(data);
        Assert.Equal(new[] { 1.0, 3, 6, 10 }, o[0]);
        Assert.True(double.IsNaN(o[1][0]));
        Assert.Equal(1.0, o[1][3]);
        Assert.Equal(new[] { -10.0, -10, 10, 10 }, o[2]);
        Assert.Equal(3.0, o[3][3]);
        Assert.Equal(new[] { 1.0, 1, 1, 1 }, o[4]);   // var olmayan değişken her mumda yeniden başlar
        Assert.Equal("Toplam", s.Plots[0].Title);
    }

    [Fact]
    public void IfElse_For_While_Switch_And_UserFunctions()
    {
        var data = TestData.Hourly((1, 1, 1, 1), (5, 5, 5, 5), (3, 3, 3, 3));
        const string code = @"indicator(""test"")
kare(x) => x * x
topla(a, b = 10) =>
    t = a + b
    t * 2
cift(n) =>
    [n, n * 2]
seviye = if close > 4
    2
else if close > 2
    1
else
    0
toplam = 0.0
for i = 1 to 3
    toplam += i
j = 0
while j < 5
    j += 1
    if j == 3
        break
tip = 'b'
deger = switch tip
    'a' => 1
    'b' => 2
    => 3
[a1, a2] = cift(close)
plot(kare(close))
plot(topla(close))
plot(seviye)
plot(toplam)
plot(j)
plot(deger)
plot(a2)";
        var o = PineScript.Compile(code).Run(data);
        Assert.Equal(new[] { 1.0, 25, 9 }, o[0]);
        Assert.Equal(new[] { 22.0, 30, 26 }, o[1]);
        Assert.Equal(new[] { 0.0, 2, 1 }, o[2]);
        Assert.Equal(6.0, o[3][0]);
        Assert.Equal(3.0, o[4][0]);
        Assert.Equal(2.0, o[5][0]);
        Assert.Equal(new[] { 2.0, 10, 6 }, o[6]);
    }

    [Fact]
    public void UserFunction_HasItsOwnStatePerCallSite()
    {
        const string code = @"indicator(""t"")
ort(src, len) => ta.sma(src, len)
plot(ort(close, 5))
plot(ort(open, 5))";
        var o = PineScript.Compile(code).Run(Data);
        AssertSame(Lib(IndicatorKind.Sma, 5), o[0], 0, "close SMA");
        var openSma = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Sma, 5), Data.Select(c => c with { Close = c.Open }).ToList());
        AssertSame(openSma, o[1], 0, "open SMA");
    }

    [Fact]
    public void LineContinuation_And_Comments()
    {
        const string code = "indicator('t') // başlık\n" +
                            "x = close +\n" +
                            "     open\n" +
                            "y = math.max(1,\n" +
                            "   2, 3)\n" +
                            "plot(x - y)";
        var o = Run(code);
        Assert.Equal((double)(Data[5].Close + Data[5].Open) - 3, o[5], 6);
    }

    [Fact]
    public void Version4_Syntax_IsSupported()
    {
        const string code = @"//@version=4
study(""v4 RSI"", overlay=false)
len = input(14, title=""Length"")
r = rsi(close, len)
plot(r, color=color.purple)
hline(70)
hline(30)";
        var s = PineScript.Compile(code);
        Assert.False(s.Overlay);
        Assert.Equal("v4 RSI", s.Title);
        Assert.Equal(PineInputKind.Int, s.Inputs[0].Kind);
        Assert.Equal(new[] { 70.0, 30.0 }, s.HLines);
        Assert.Equal("#9C27B0", s.Plots[0].Color);
        AssertSame(Lib(IndicatorKind.Rsi, 14), s.Run(Data)[0], 0, "v4 RSI");
    }

    // ------------------------------------------------------------------ girdiler ve çıktılar

    [Fact]
    public void Inputs_AreCollected_And_CanBeOverridden()
    {
        const string code = @"indicator(""t"", overlay=true)
len = input.int(10, ""Periyot"", minval=2, maxval=50)
src = input.source(close, ""Kaynak"")
mult = input.float(1.5, ""Çarpan"", step=0.5)
goster = input.bool(true, ""Göster"")
tip = input.string(""SMA"", ""Tip"", options=[""SMA"", ""EMA""])
ma = tip == ""SMA"" ? ta.sma(src, len) : ta.ema(src, len)
plot(goster ? ma * mult : na)";
        var s = PineScript.Compile(code);
        Assert.True(s.Overlay);
        Assert.Equal(5, s.Inputs.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, s.ParamInputs);   // ilk 4 parametre gösterilir
        Assert.Equal(2, s.Inputs[0].Min);
        Assert.Equal(PineInputKind.Source, s.Inputs[1].Kind);
        Assert.Equal(3, s.Inputs[1].Default);   // close
        Assert.Equal(new[] { "SMA", "EMA" }, s.Inputs[4].Options);

        var def = s.Run(Data)[0];
        var sma10 = Lib(IndicatorKind.Sma, 10);
        Assert.Equal(sma10[100] * 1.5, def[100], 6);

        var o = s.Run(Data, new Dictionary<int, double> { [0] = 20, [2] = 1, [4] = 1 })[0];
        Assert.Equal(Lib(IndicatorKind.Ema, 20)[300], o[300], 5);

        var hidden = s.Run(Data, new Dictionary<int, double> { [3] = 0 })[0];
        Assert.True(hidden.All(double.IsNaN));
    }

    [Fact]
    public void PlotShape_And_AlertCondition_AreSignalOutputs()
    {
        const string code = @"indicator(""t"", overlay=true)
f = ta.ema(close, 5)
s = ta.ema(close, 20)
al = ta.crossover(f, s)
plot(f)
plotshape(al, title=""Al"", location=location.belowbar, color=color.green)
alertcondition(ta.crossunder(f, s), ""Sat"")";
        var sc = PineScript.Compile(code);
        Assert.Equal(3, sc.Plots.Count);
        Assert.Equal(PinePlotKind.Signal, sc.Plots[1].Kind);
        Assert.True(sc.Plots[1].Below);
        Assert.Equal("Sat", sc.Plots[2].Title);
        var o = sc.Run(Data);
        var fast = Lib(IndicatorKind.Ema, 5);
        var slow = Lib(IndicatorKind.Ema, 20);
        int crosses = 0;
        for (int i = 100; i < Data.Count; i++)
        {
            bool expected = fast[i] > slow[i] && fast[i - 1] <= slow[i - 1];
            Assert.Equal(expected ? 1.0 : 0.0, o[1][i]);
            if (expected) crosses++;
        }
        Assert.True(crosses > 3);
        Assert.Contains(o[2], v => v == 1);
    }

    [Fact]
    public void Fill_Between_Plots_IsRecorded()
    {
        var s = PineScript.Compile(PineLibrary.SampleCode);
        Assert.Single(s.Fills);
        Assert.Equal(0, s.Fills[0].From);
        Assert.Equal(1, s.Fills[0].To);
        Assert.Equal(4, s.Plots.Count);
        Assert.Equal(4, s.Inputs.Count);
        Assert.True(s.Overlay);
    }

    // ------------------------------------------------------------------ anlaşılır hatalar

    [Theory]
    [InlineData("indicator('t')\nx = request.security(syminfo.tickerid, 'D', close)\nplot(x)", "request.security")]
    [InlineData("strategy('t')\nplot(close)", "strategy")]
    [InlineData("indicator('t')\nplot(ta.bilinmeyen(close))", "ta.bilinmeyen")]
    [InlineData("indicator('t')\nplot(yok)", "Tanımlanmamış değişken")]
    [InlineData("indicator('t')\nx = close", "plot")]
    [InlineData("indicator('t')\nvar a = array.new_float(0)\nplot(close)", "Diziler")]
    [InlineData("indicator('t')\nx = (close + \nplot(x)", "Satır")]
    public void UnsupportedFeatures_GiveTurkishErrors(string code, string expected)
    {
        var ex = Assert.ThrowsAny<PineException>(() => PineScript.Compile(code).Run(Data));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Error_ReportsLineNumber()
    {
        var ex = Assert.Throws<PineException>(() => PineScript.Compile("indicator('t')\n\nplot(close)\nplot(foo(close))").Run(Data));
        Assert.Equal(4, ex.Line);
        Assert.StartsWith("Satır 4:", ex.Message);
    }

    [Fact]
    public void DrawingCalls_AreIgnoredWithWarning()
    {
        const string code = "indicator('t', overlay=true)\nbgcolor(close > open ? color.green : na)\nif barstate.islast\n    label.new(bar_index, high, 'x')\nplot(close)";
        var s = PineScript.Compile(code);
        Assert.Contains(s.Warnings, w => w.Contains("bgcolor"));
        Assert.Contains(s.Warnings, w => w.Contains("label.new"));
        Assert.Equal(Data.Count, s.Run(Data)[0].Length);
    }

    [Fact]
    public void InfiniteLoop_IsStopped()
    {
        var ex = Assert.Throws<PineException>(() => PineScript.Compile("indicator('t')\nx = 0\nwhile true\n    x += 1\nplot(x)").Run(Data));
        Assert.Contains("while", ex.Message);
    }

    // ------------------------------------------------------------------ strateji ve grafik bağlantısı

    [Fact]
    public void Operand_UsesScript_WithParams_AndOutputs()
    {
        const string name = "test-pine-operand";
        Assert.Null(PineLibrary.Register(name, @"indicator(""Benim MA"", overlay=true)
len = input.int(10, ""Periyot"")
plot(ta.sma(close, len), ""MA"")
plot(ta.sma(close, len * 2), ""MA2"")"));

        var op = Operand.PineOf(name);
        Assert.Equal(10, op.P1);
        var info = IndicatorCatalog.For(op);
        Assert.Equal(new[] { "MA", "MA2" }, info.Outputs);
        Assert.Equal("Periyot", info.Params[0].Name);
        Assert.Equal($"{name}(10) MA", op.Describe());

        AssertSame(Lib(IndicatorKind.Sma, 10), IndicatorLibrary.Compute(op, Data), 0, "pine MA");
        op.P1 = 7;
        AssertSame(Lib(IndicatorKind.Sma, 14), IndicatorLibrary.Compute(op.WithOutput(1), Data), 0, "pine MA2 (P1=7)");
        Assert.NotEqual(op.Key(), Operand.Of(IndicatorKind.Pine, 7).Key());
    }

    [Fact]
    public void Strategy_CanUsePineSignal_AndTimeframe()
    {
        const string name = "test-pine-strategy";
        PineLibrary.Register(name, @"indicator(""Kesişim"")
f = ta.ema(close, 5)
s = ta.ema(close, 20)
plotshape(ta.crossover(f, s), ""Al"")
plotshape(ta.crossunder(f, s), ""Sat"")");

        var def = new StrategyDefinition
        {
            Name = "pine",
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = Operand.PineOf(name, 0), Op = Comparator.EqualTo, Right = Operand.Const(1) } } },
            LongExit = new RuleGroup { Conditions = { new Condition { Left = Operand.PineOf(name, 1), Op = Comparator.EqualTo, Right = Operand.Const(1) } } },
        };
        var reference = new StrategyDefinition
        {
            Name = "ref",
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = Operand.Of(IndicatorKind.Ema, 5), Op = Comparator.CrossesAbove, Right = Operand.Of(IndicatorKind.Ema, 20) } } },
            LongExit = new RuleGroup { Conditions = { new Condition { Left = Operand.Of(IndicatorKind.Ema, 5), Op = Comparator.CrossesBelow, Right = Operand.Of(IndicatorKind.Ema, 20) } } },
        };
        var cache = new Dictionary<string, double[]>();
        var a = RuleEvaluator.Evaluate(def.LongEntry, Data, cache);
        var b = RuleEvaluator.Evaluate(reference.LongEntry, Data, cache);
        for (int i = 100; i < Data.Count; i++) Assert.Equal(b[i], a[i]);

        // büyük zaman dilimi: hata vermeden hesaplanır
        var htf = IndicatorLibrary.Compute(Operand.PineOf(name, 0).OnTimeframe("4h"), Data);
        Assert.Equal(Data.Count, htf.Length);
    }

    [Fact]
    public void MissingOrBrokenScript_ReturnsNaN_NotCrash()
    {
        var missing = IndicatorLibrary.Compute(new Operand { Kind = IndicatorKind.Pine, Script = "olmayan-gosterge" }, Data);
        Assert.True(missing.All(double.IsNaN));

        PineLibrary.Register("test-pine-runtime-error", "indicator('t')\nplot(close)\nif bar_index > 10\n    runtime.error('dur')");
        var broken = IndicatorLibrary.Compute(Operand.PineOf("test-pine-runtime-error"), Data);
        Assert.True(broken.All(double.IsNaN));
        Assert.Contains("dur", PineLibrary.LastRunError("test-pine-runtime-error"));
    }

    [Fact]
    public void Operand_WithScript_SurvivesJsonRoundTrip()
    {
        var def = new StrategyDefinition
        {
            LongEntry = new RuleGroup { Conditions = { new Condition { Left = new Operand { Kind = IndicatorKind.Pine, Script = "abc", P1 = 3, Output = 1 }, Right = Operand.Const(1) } } }
        };
        var copy = ParameterSweep.Clone(def);
        var l = copy.LongEntry.Conditions[0].Left;
        Assert.Equal(IndicatorKind.Pine, l.Kind);
        Assert.Equal("abc", l.Script);
        Assert.Equal(1, l.Output);
    }

    [Fact]
    public void Performance_IsReasonable()
    {
        var big = TestData.RandomWalk(5000, seed: 3);
        var s = PineScript.Compile(PineLibrary.SampleCode);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        s.Run(big);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
    }
}

public class PineScriptCompareTests
{
    private static readonly List<Candle> Data = TestData.RandomWalk(800, seed: 5);

    [Fact]
    public void Supertrend_Dmi_Sar_CloseToLibrary()
    {
        var o = PineScript.Compile("indicator('t')\n[st, d] = ta.supertrend(3, 10)\n[p, m, adx] = ta.dmi(14, 14)\nplot(st)\nplot(adx)\nplot(ta.sar(0.02, 0.02, 0.2))\nplot(p)").Run(Data);
        var st = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Supertrend, 10, 3), Data);
        var adx = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Adx, 14, 0, 0, 0), Data);
        var pdi = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Adx, 14, 0, 0, 1), Data);
        var sar = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.ParabolicSar, 0.02, 0.2), Data);
        int stBad = 0, adxBad = 0, sarBad = 0, pBad = 0;
        for (int i = 300; i < Data.Count; i++)
        {
            if (Math.Abs(st[i] - o[0][i]) > 1e-6 * st[i]) stBad++;
            if (Math.Abs(adx[i] - o[1][i]) > 1e-4) adxBad++;
            if (Math.Abs(sar[i] - o[2][i]) > 1e-6 * sar[i]) sarBad++;
            if (Math.Abs(pdi[i] - o[3][i]) > 1e-4) pBad++;
        }
        Assert.True(stBad == 0 && adxBad == 0 && sarBad == 0 && pBad == 0, $"st {stBad} adx {adxBad} sar {sarBad} +di {pBad}");
    }
}

public class PineRealScriptTests
{
    private static readonly List<Candle> Data = TestData.RandomWalk(500, seed: 9);

    [Fact]
    public void SqueezeMomentum_V4Style_Runs()
    {
        const string code = @"//@version=4
study(shorttitle = ""SQZMOM"", title=""Squeeze Momentum"", overlay=false)

length = input(20, title=""BB Length"")
mult = input(2.0,title=""BB MultFactor"")
lengthKC=input(20, title=""KC Length"")
multKC = input(1.5, title=""KC MultFactor"")
useTrueRange = input(true, title=""Use TrueRange (KC)"", type=input.bool)

// Calculate BB
source = close
basis = sma(source, length)
dev = multKC * stdev(source, length)
upperBB = basis + dev
lowerBB = basis - dev

ma = sma(source, lengthKC)
range = useTrueRange ? tr : (high - low)
rangema = sma(range, lengthKC)
upperKC = ma + rangema * multKC
lowerKC = ma - rangema * multKC

sqzOn  = (lowerBB > lowerKC) and (upperBB < upperKC)
sqzOff = (lowerBB < lowerKC) and (upperBB > upperKC)
noSqz  = (sqzOn == false) and (sqzOff == false)

val = linreg(source  -  avg(avg(highest(high, lengthKC), lowest(low, lengthKC)),sma(close,lengthKC)),
           lengthKC,0)

bcolor = iff( val > 0, iff( val > nz(val[1]), lime, green), iff( val < nz(val[1]), red, maroon))
scolor = noSqz ? blue : sqzOn ? black : gray
plot(val, color=bcolor, style=plot.style_histogram, linewidth=4)
plot(0, color=scolor, style=plot.style_cross, linewidth=2)";
        var s = PineScript.Compile(code);
        Assert.Equal(5, s.Inputs.Count);
        Assert.Equal(PineInputKind.Bool, s.Inputs[4].Kind);
        Assert.True(s.Plots[1].Dots);
        var o = s.Run(Data);
        Assert.False(double.IsNaN(o[0][^1]));
        Assert.Equal(0, o[1][^1]);
    }

    [Fact]
    public void SupertrendStyle_V5Script_Runs()
    {
        const string code = @"//@version=5
indicator(""Supertrend"", overlay = true, timeframe = """", timeframe_gaps = true)
atrPeriod = input.int(10, ""ATR Length"", minval = 1)
factor = input.float(3.0, ""Factor"", minval = 0.01, step = 0.01)
maType = input.string(""EMA"", ""MA"", options = [""SMA"", ""EMA"", ""RMA""])
ma(src, len) =>
    switch maType
        ""SMA"" => ta.sma(src, len)
        ""EMA"" => ta.ema(src, len)
        => ta.rma(src, len)

[supertrend, direction] = ta.supertrend(factor, atrPeriod)
supertrend := barstate.isfirst ? na : supertrend
bodyMiddle = plot(barstate.isfirst ? na : (open + close) / 2, display = display.none)
upTrend = plot(direction < 0 ? supertrend : na, ""Up Trend"", color = color.green, style = plot.style_linebr)
downTrend = plot(direction < 0 ? na : supertrend, ""Down Trend"", color = color.red, style = plot.style_linebr)
fill(bodyMiddle, upTrend, color.new(color.green, 90), fillgaps = false)
fill(bodyMiddle, downTrend, color.new(color.red, 90), fillgaps = false)
plot(ma(close, 20), ""MA"")
alertcondition(direction[1] > direction, title='Downtrend to Uptrend', message='The Supertrend value switched from Downtrend to Uptrend ')
alertcondition(direction[1] < direction, title='Uptrend to Downtrend', message='The Supertrend value switched from Uptrend to Downtrend')";
        var s = PineScript.Compile(code);
        Assert.Equal(6, s.Plots.Count);
        Assert.Equal(2, s.Fills.Count);
        Assert.Equal("#4CAF50", s.Plots[1].Color);
        var o = s.Run(Data);
        var st = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Supertrend, 10, 3), Data);
        for (int i = 200; i < Data.Count; i++)
        {
            double pine = double.IsNaN(o[1][i]) ? o[2][i] : o[1][i];
            Assert.Equal(st[i], pine, 6);
        }
        var ema = IndicatorLibrary.Compute(Operand.Of(IndicatorKind.Ema, 20), Data);
        Assert.Equal(ema[^1], o[3][^1], 4);
    }
}
