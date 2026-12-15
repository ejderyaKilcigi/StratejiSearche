using System.Globalization;

namespace StratejiSearche.Core.Pine;

internal sealed partial class PineRuntime
{
    // ================================================================= sabitler

    internal static readonly Dictionary<string, string> NamedColors = BuildColors();

    private static Dictionary<string, string> BuildColors()
    {
        var baseColors = new Dictionary<string, string>
        {
            ["aqua"] = "#00BCD4", ["black"] = "#363A45", ["blue"] = "#2196F3", ["fuchsia"] = "#E040FB", ["gray"] = "#787B86",
            ["green"] = "#4CAF50", ["lime"] = "#00E676", ["maroon"] = "#880E4F", ["navy"] = "#311B92", ["olive"] = "#808000",
            ["orange"] = "#FF9800", ["purple"] = "#9C27B0", ["red"] = "#FF5252", ["silver"] = "#B2B5BE", ["teal"] = "#00897B",
            ["white"] = "#FFFFFF", ["yellow"] = "#FFEB3B",
        };
        var d = new Dictionary<string, string>();
        foreach (var (k, v) in baseColors) { d["color." + k] = v; d[k] = v; }
        return d;
    }

    private static readonly string[] EnumPrefixes =
    {
        "plot.", "shape.", "location.", "size.", "display.", "position.", "format.", "scale.", "hline.", "extend.", "xloc.", "yloc.",
        "text.", "line.style", "label.style", "alert.", "order.", "currency.", "session.", "font.", "barmerge.", "adjustment.",
        "plot.style", "math.", "strategy.", "settlement_as_close.", "backadjustment.", "dividends.", "earnings.", "splits."
    };

    internal static bool IsEnumConstant(string name) =>
        name != "math.pi" && name != "math.e" && name != "math.phi" && name != "math.rphi" &&
        EnumPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) && !name.StartsWith("strategy.", StringComparison.Ordinal);

    private static readonly HashSet<string> IgnoredCalls = new()
    {
        "bgcolor", "barcolor", "plotcandle", "plotbar", "alert", "max_bars_back", "fill"
    };

    private static readonly string[] IgnoredPrefixes = { "label.", "line.", "box.", "table.", "linefill.", "polyline.", "log.", "chart.point." };

    internal static bool IsIgnoredCall(string name) =>
        (IgnoredCalls.Contains(name) && name != "fill") || IgnoredPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    /// <summary>v4 yazımı: önekleri olmayan ta/math fonksiyonları (sma, rsi, abs...).</summary>
    private static readonly HashSet<string> TaNames = new()
    {
        "sma", "ema", "wma", "rma", "vwma", "hma", "swma", "alma", "linreg", "rsi", "atr", "tr", "stdev", "variance", "dev",
        "highest", "lowest", "highestbars", "lowestbars", "crossover", "crossunder", "cross", "change", "mom", "roc", "macd",
        "bb", "bbw", "kc", "stoch", "cci", "mfi", "wpr", "cum", "valuewhen", "barssince", "rising", "falling", "pivothigh",
        "pivotlow", "supertrend", "dmi", "sar", "median", "range", "cmo", "tsi", "percentrank", "correlation"
    };

    private static readonly HashSet<string> MathNames = new()
    {
        "abs", "max", "min", "pow", "sqrt", "log", "log10", "exp", "round", "floor", "ceil", "sign", "avg", "sin", "cos", "tan",
        "asin", "acos", "atan", "sum", "todegrees", "toradians"
    };

    // ================================================================= hazır değişkenler

    private double O(int b) => b >= 0 && b < _n ? (double)_c[b].Open : double.NaN;
    private double H(int b) => b >= 0 && b < _n ? (double)_c[b].High : double.NaN;
    private double L(int b) => b >= 0 && b < _n ? (double)_c[b].Low : double.NaN;
    private double C(int b) => b >= 0 && b < _n ? (double)_c[b].Close : double.NaN;
    private double V(int b) => b >= 0 && b < _n ? (double)_c[b].Volume : double.NaN;

    private double SourceValue(string name, int b) => name switch
    {
        "open" => O(b),
        "high" => H(b),
        "low" => L(b),
        "close" => C(b),
        "volume" => V(b),
        "hl2" => (H(b) + L(b)) / 2,
        "hlc3" => (H(b) + L(b) + C(b)) / 3,
        "ohlc4" => (O(b) + H(b) + L(b) + C(b)) / 4,
        "hlcc4" => (H(b) + L(b) + 2 * C(b)) / 4,
        _ => double.NaN
    };

    private double TrueRange(int b, bool handleNa)
    {
        if (b < 0 || b >= _n) return double.NaN;
        if (b == 0) return handleNa ? H(b) - L(b) : double.NaN;
        double pc = C(b - 1);
        return Math.Max(H(b) - L(b), Math.Max(Math.Abs(H(b) - pc), Math.Abs(L(b) - pc)));
    }

    private readonly Dictionary<string, double[]> _precomputed = new();

    /// <summary>Tüm mumlar için bir kez hesaplanan seriler (ta.obv, ta.vwap...). i. değer yalnızca i'ye kadarki mumları kullanır.</summary>
    private double[] Pre(string name)
    {
        if (_precomputed.TryGetValue(name, out var arr)) return arr;
        arr = new double[_n];
        switch (name)
        {
            case "ta.obv":
                for (int i = 0; i < _n; i++)
                    arr[i] = i == 0 ? 0 : arr[i - 1] + Math.Sign(C(i) - C(i - 1)) * V(i);
                break;
            case "ta.accdist":
                for (int i = 0; i < _n; i++)
                {
                    double range = H(i) - L(i);
                    double mfm = range == 0 ? 0 : ((C(i) - L(i)) - (H(i) - C(i))) / range;
                    arr[i] = (i == 0 ? 0 : arr[i - 1]) + mfm * V(i);
                }
                break;
            case "ta.vwap":
                {
                    double pv = 0, vol = 0;
                    for (int i = 0; i < _n; i++)
                    {
                        if (i == 0 || _c[i].OpenTime.Date != _c[i - 1].OpenTime.Date) { pv = 0; vol = 0; }
                        double tp = SourceValue("hlc3", i);
                        pv += tp * V(i);
                        vol += V(i);
                        arr[i] = vol == 0 ? double.NaN : pv / vol;
                    }
                    break;
                }
        }
        _precomputed[name] = arr;
        return arr;
    }

    private object? Builtin(IdentExpr id, int bar, int k)
    {
        string name = id.Name;
        switch (name)
        {
            case "open": case "high": case "low": case "close": case "volume":
            case "hl2": case "hlc3": case "ohlc4": case "hlcc4":
                return SourceValue(name, bar);
            case "bar_index": return bar >= 0 ? bar : double.NaN;
            case "last_bar_index": return (double)(_n - 1);
            case "time": case "time_open": return bar >= 0 && bar < _n ? UnixMs(_c[bar].OpenTime) : double.NaN;
            case "time_close":
                return bar >= 0 && bar < _n - 1 ? UnixMs(_c[bar + 1].OpenTime) : double.NaN;
            case "timenow": return _n > 0 ? UnixMs(_c[_n - 1].OpenTime) : double.NaN;
            case "year": return bar >= 0 && bar < _n ? _c[bar].OpenTime.Year : double.NaN;
            case "month": return bar >= 0 && bar < _n ? _c[bar].OpenTime.Month : double.NaN;
            case "dayofmonth": return bar >= 0 && bar < _n ? _c[bar].OpenTime.Day : double.NaN;
            case "dayofweek": return bar >= 0 && bar < _n ? (int)_c[bar].OpenTime.DayOfWeek + 1 : double.NaN;
            case "hour": return bar >= 0 && bar < _n ? _c[bar].OpenTime.Hour : double.NaN;
            case "minute": return bar >= 0 && bar < _n ? _c[bar].OpenTime.Minute : double.NaN;
            case "second": return bar >= 0 && bar < _n ? _c[bar].OpenTime.Second : double.NaN;
            case "weekofyear": return bar >= 0 && bar < _n ? ISOWeek.GetWeekOfYear(_c[bar].OpenTime) : double.NaN;
            case "barstate.isfirst": return bar == 0;
            case "barstate.islast": case "barstate.islastconfirmedhistory": return bar == _n - 1;
            case "barstate.isconfirmed": case "barstate.ishistory": case "barstate.isnew": return true;
            case "barstate.isrealtime": return false;
            case "math.pi": return Math.PI;
            case "math.e": return Math.E;
            case "math.phi": return 1.6180339887498949;
            case "math.rphi": return 0.6180339887498949;
            case "syminfo.mintick": return 1e-8;
            case "syminfo.pointvalue": return 1.0;
            case "syminfo.ticker": case "syminfo.tickerid": case "syminfo.description": case "syminfo.currency":
            case "syminfo.basecurrency": case "syminfo.type": case "syminfo.prefix": case "syminfo.root":
            case "timeframe.period": case "timeframe.main_period":
                return "";
            case "timeframe.multiplier": return 1.0;
            case "timeframe.isintraday": case "timeframe.isminutes": return true;
            case "timeframe.isdaily": case "timeframe.isweekly": case "timeframe.ismonthly": case "timeframe.isseconds":
            case "timeframe.isdwm": case "timeframe.isticks":
                return false;
            case "ta.tr": case "tr": return TrueRange(bar, false);
            case "ta.obv": case "ta.accdist": case "ta.vwap": case "obv": case "accdist": case "vwap":
                {
                    var arr = Pre(name.StartsWith("ta.") ? name : "ta." + name);
                    return bar >= 0 && bar < _n ? arr[bar] : double.NaN;
                }
        }
        if (name.StartsWith("dayofweek."))
        {
            int d = Array.IndexOf(new[] { "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday" }, name[10..]);
            if (d >= 0) return (double)(d + 1);
        }
        if (NamedColors.TryGetValue(name, out var hex)) return new PineColor(hex, 0);
        if (IsEnumConstant(name)) return name;
        if (name.StartsWith("strategy.")) throw Err(id, "strategy.* değişkenleri desteklenmiyor (yalnızca gösterge script'leri).");
        if (_script.Functions.ContainsKey(name)) throw Err(id, $"'{name}' bir fonksiyondur; parantezle çağırın: {name}(...)");
        throw Err(id, $"Tanımlanmamış değişken: '{name}'");
    }

    private static double UnixMs(DateTime t) =>
        (DateTime.SpecifyKind(t, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalMilliseconds;

    // ================================================================= çağrılar

    private sealed class Args
    {
        public readonly CallExpr Call;
        public readonly object?[] Pos;
        public readonly Dictionary<string, object?> Named = new();

        public Args(CallExpr call, object?[] pos) { Call = call; Pos = pos; }

        public bool Has(int i, string name) => Named.ContainsKey(name) || (i >= 0 && i < Pos.Length);

        public object? Get(int i, string name, object? def = null)
        {
            if (Named.TryGetValue(name, out var v)) return v;
            return i >= 0 && i < Pos.Length ? Pos[i] : def;
        }

        public double N(int i, string name, double def = double.NaN)
        {
            if (!Has(i, name)) return def;
            return Num(Get(i, name), Call);
        }

        public int Len(int i, string name, int def = -1)
        {
            if (!Has(i, name))
            {
                if (def >= 0) return def;
                throw new PineException($"{Call.Name}: '{name}' parametresi eksik.", Call.Line);
            }
            double d = Num(Get(i, name), Call);
            return double.IsNaN(d) ? 0 : (int)Math.Round(d);
        }
    }

    private object? Call(CallExpr call)
    {
        if (++_ops > MaxOps) throw Err(call, "Script çok uzun sürüyor (sonsuz döngü olabilir).");
        string name = call.Name;

        if (call.InputIndex >= 0) return InputValue(call);

        if (_script.Functions.TryGetValue(name, out var fd)) return CallUser(call, fd);

        var pos = new object?[call.Args.Count];
        for (int i = 0; i < pos.Length; i++) pos[i] = Eval(call.Args[i]);
        var a = new Args(call, pos);
        foreach (var (n, v) in call.Named) a.Named[n] = Eval(v);

        if (call.PlotIndex >= 0)
        {
            var v = a.Get(0, name == "alertcondition" ? "condition" : "series");
            var p = _script.Plots[call.PlotIndex];
            double val;
            if (p.Kind == PinePlotKind.Line) val = v is bool bb ? (bb ? 1 : 0) : Num(v, call);
            else
            {
                double d = v is bool b2 ? (b2 ? 1 : 0) : Num(v, call);
                val = name == "plotarrow" ? (double.IsNaN(d) ? 0 : Math.Sign(d)) : (double.IsNaN(d) || d == 0 ? 0 : 1);
            }
            _out[call.PlotIndex][_bar] = val;
            return double.NaN;
        }

        if (name is "indicator" or "study" or "hline") return double.NaN;
        if (IsIgnoredCall(name) || name == "fill") return double.NaN;

        if (!name.Contains('.'))
        {
            if (TaNames.Contains(name)) name = "ta." + name;
            else if (MathNames.Contains(name)) name = "math." + name;
        }
        return CallBuiltin(name, a);
    }

    private object? InputValue(CallExpr call)
    {
        var inp = _script.Inputs[call.InputIndex];
        bool has = _inputs != null && _inputs.TryGetValue(inp.Index, out double ov);
        double v = has ? _inputs![inp.Index] : inp.Default;
        switch (inp.Kind)
        {
            case PineInputKind.Int: return Math.Round(v);
            case PineInputKind.Float: return v;
            case PineInputKind.Bool: return v >= 0.5;
            case PineInputKind.Source:
                {
                    int ix = Math.Clamp((int)Math.Round(v), 0, PineScript.SourceNames.Length - 1);
                    return SourceValue(PineScript.SourceNames[ix], _bar);
                }
            case PineInputKind.String:
                if (inp.Options is { Length: > 0 }) return inp.Options[Math.Clamp((int)Math.Round(v), 0, inp.Options.Length - 1)];
                return inp.DefaultText ?? "";
            default:
                {
                    var d = call.Arg(0, "defval");
                    if (d == null) return double.NaN;
                    return Eval(d);
                }
        }
    }

    private object? CallUser(CallExpr call, FuncDef fd)
    {
        if (++_depth > 64) throw Err(call, "Fonksiyonlar çok derin iç içe (özyineleme desteklenmez).");
        try
        {
            var values = new object?[fd.Params.Count];
            if (call.Args.Count > fd.Params.Count) throw Err(call, $"{fd.Name}: en fazla {fd.Params.Count} parametre alır.");
            for (int i = 0; i < fd.Params.Count; i++)
            {
                Expr? src = i < call.Args.Count ? call.Args[i] : null;
                foreach (var (n, v) in call.Named) if (n == fd.Params[i].Name) src = v;
                src ??= fd.Params[i].Default;
                if (src == null) throw Err(call, $"{fd.Name}: '{fd.Params[i].Name}' parametresi eksik.");
                values[i] = Eval(src);
            }
            string saved = _ctx;
            _ctx = saved + "/" + call.Id;
            try
            {
                for (int i = 0; i < fd.Params.Count; i++)
                {
                    var slot = NewSlot(fd.Params[i].Name);
                    slot.Cur = values[i];
                    slot.Initialized = true;
                }
                return ExecBlock(fd.Body);
            }
            finally { _ctx = saved; }
        }
        finally { _depth--; }
    }

    // ================================================================= durum sınıfları

    /// <summary>Bir çağrı yerinin aldığı değerlerin geçmişi.</summary>
    private sealed class Buf
    {
        private readonly List<double> _v = new();
        public int Count => _v.Count;
        public void Push(double x) => _v.Add(x);
        /// <summary>k mum önceki değer (0 = son).</summary>
        public double this[int k] => k >= 0 && k < _v.Count ? _v[_v.Count - 1 - k] : double.NaN;
    }

    private static double SmaOf(Buf b, int len)
    {
        if (len < 1 || b.Count < len) return double.NaN;
        double s = 0;
        for (int k = 0; k < len; k++) s += b[k];
        return s / len;
    }

    private static double SumOf(Buf b, int len)
    {
        if (len < 1 || b.Count < len) return double.NaN;
        double s = 0;
        for (int k = 0; k < len; k++) s += b[k];
        return s;
    }

    private static double WmaOf(Buf b, int len)
    {
        if (len < 1 || b.Count < len) return double.NaN;
        double s = 0, norm = 0;
        for (int k = 0; k < len; k++) { double w = len - k; s += b[k] * w; norm += w; }
        return s / norm;
    }

    private static double StdevOf(Buf b, int len, bool biased)
    {
        if (len < 1 || b.Count < len) return double.NaN;
        double mean = SmaOf(b, len), ss = 0;
        for (int k = 0; k < len; k++) { double d = b[k] - mean; ss += d * d; }
        int div = biased ? len : len - 1;
        return div <= 0 ? double.NaN : Math.Sqrt(ss / div);
    }

    private static double DevOf(Buf b, int len)
    {
        if (len < 1 || b.Count < len) return double.NaN;
        double mean = SmaOf(b, len), s = 0;
        for (int k = 0; k < len; k++) s += Math.Abs(b[k] - mean);
        return s / len;
    }

    private static (double Value, int Offset) ExtremeOf(Buf b, int len, bool max)
    {
        if (len < 1 || b.Count < len) return (double.NaN, 0);
        double best = double.NaN;
        int off = 0;
        for (int k = 0; k < len; k++)
        {
            double x = b[k];
            if (double.IsNaN(x)) continue;
            if (double.IsNaN(best) || (max ? x > best : x < best)) { best = x; off = k; }
        }
        return (best, off);
    }

    /// <summary>Pine ema/rma: ilk değer SMA ile başlar, sonra üstel yumuşatma.</summary>
    private sealed class Smooth
    {
        public readonly Buf B = new();
        public double Prev = double.NaN;

        public double Step(double src, int len, bool wilder)
        {
            B.Push(src);
            if (len < 1) return double.NaN;
            double alpha = wilder ? 1.0 / len : 2.0 / (len + 1);
            Prev = double.IsNaN(Prev) ? SmaOf(B, len) : alpha * src + (1 - alpha) * Prev;
            return Prev;
        }
    }

    private sealed class Multi
    {
        private readonly Dictionary<string, object> _d = new();
        public T Get<T>(string k) where T : new()
        {
            if (!_d.TryGetValue(k, out var o)) _d[k] = o = new T()!;
            return (T)o;
        }
        public double Prev = double.NaN;
        public double Prev2 = double.NaN;
        public double Prev3 = double.NaN;
        public int Count;
    }

    private Multi M(CallExpr c) => State(c, () => new Multi());
    private Buf B(CallExpr c, string suffix = "") => State(c, () => new Buf(), suffix);

    private double EmaStep(Multi m, string key, double src, int len) => m.Get<Smooth>(key).Step(src, len, false);
    private double RmaStep(Multi m, string key, double src, int len) => m.Get<Smooth>(key).Step(src, len, true);

    private static double Push(Buf b, double x) { b.Push(x); return x; }

    // ================================================================= fonksiyonlar

    private object? CallBuiltin(string name, Args a)
    {
        var call = a.Call;
        switch (name)
        {
            // ---------------------------------------------------- genel
            case "na": return double.IsNaN(a.Get(0, "x") is bool ? 0 : Num(a.Get(0, "x"), call));
            case "nz":
                {
                    var x = a.Get(0, "source");
                    if (x is bool) return x;
                    double d = Num(x, call);
                    return double.IsNaN(d) ? a.N(1, "replacement", 0) : d;
                }
            case "fixnan":
                {
                    var m = M(call);
                    double d = a.N(0, "source");
                    if (!double.IsNaN(d)) m.Prev = d;
                    return m.Prev;
                }
            case "int": { double d = a.N(0, "x"); return double.IsNaN(d) ? d : Math.Truncate(d); }
            case "float": return a.N(0, "x");
            case "bool": return Bool(a.Get(0, "x"));
            case "iff": return Bool(a.Get(0, "condition")) ? a.Get(1, "then") : a.Get(2, "_else");
            case "color.new":
                {
                    var c = a.Get(0, "color") as PineColor;
                    return c == null ? double.NaN : c with { Transp = a.N(1, "transp", 0) };
                }
            case "color.rgb":
                return new PineColor($"#{Byte(a.N(0, "red")):X2}{Byte(a.N(1, "green")):X2}{Byte(a.N(2, "blue")):X2}", a.N(3, "transp", 0));
            case "color.from_gradient":
                {
                    double v = a.N(0, "value"), lo = a.N(1, "bottom_value"), hi = a.N(2, "top_value");
                    return v >= (lo + hi) / 2 ? a.Get(4, "top_color") : a.Get(3, "bottom_color");
                }
            case "color.r": case "color.g": case "color.b": case "color.t": return 0.0;
            case "str.tostring": return ToText(a.Get(0, "value"));
            case "str.format": return a.Get(0, "formatString") is string fs ? fs : "";
            case "str.length": return (double)(a.Get(0, "string") as string ?? "").Length;
            case "str.contains": return (a.Get(0, "source") as string ?? "").Contains(a.Get(1, "str") as string ?? "\u0001");
            case "str.upper": return (a.Get(0, "source") as string ?? "").ToUpperInvariant();
            case "str.lower": return (a.Get(0, "source") as string ?? "").ToLowerInvariant();
            case "str.tonumber":
                return double.TryParse(a.Get(0, "string") as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var pn) ? pn : double.NaN;
            case "runtime.error": throw Err(call, "Script hatası: " + ToText(a.Get(0, "message")));
            case "request.security":
            case "security":
            case "request.security_lower_tf":
                throw Err(call, "request.security (başka sembol / zaman dilimi) desteklenmiyor. Büyük zaman dilimi için strateji editöründe operandın 'Zaman dilimi' kutusunu kullanın.");
            case "timestamp":
                throw Err(call, "timestamp(...) desteklenmiyor.");

            // ---------------------------------------------------- math
            case "math.abs": return Math.Abs(a.N(0, "number"));
            case "math.sign": { double d = a.N(0, "number"); return double.IsNaN(d) ? d : Math.Sign(d); }
            case "math.sqrt": { double d = a.N(0, "number"); return d < 0 ? double.NaN : Math.Sqrt(d); }
            case "math.pow": return Math.Pow(a.N(0, "base"), a.N(1, "exponent"));
            case "math.log": { double d = a.N(0, "number"); return d <= 0 ? double.NaN : Math.Log(d); }
            case "math.log10": { double d = a.N(0, "number"); return d <= 0 ? double.NaN : Math.Log10(d); }
            case "math.exp": return Math.Exp(a.N(0, "number"));
            case "math.floor": return Math.Floor(a.N(0, "number"));
            case "math.ceil": return Math.Ceiling(a.N(0, "number"));
            case "math.round":
                {
                    double d = a.N(0, "number");
                    if (double.IsNaN(d)) return d;
                    int prec = a.Has(1, "precision") ? (int)a.N(1, "precision") : 0;
                    return Math.Round(d, Math.Clamp(prec, 0, 15), MidpointRounding.AwayFromZero);
                }
            case "math.round_to_mintick": return a.N(0, "number");
            case "math.sin": return Math.Sin(a.N(0, "angle"));
            case "math.cos": return Math.Cos(a.N(0, "angle"));
            case "math.tan": return Math.Tan(a.N(0, "angle"));
            case "math.asin": return Math.Asin(a.N(0, "angle"));
            case "math.acos": return Math.Acos(a.N(0, "angle"));
            case "math.atan": return Math.Atan(a.N(0, "angle"));
            case "math.todegrees": return a.N(0, "radians") * 180 / Math.PI;
            case "math.toradians": return a.N(0, "degrees") * Math.PI / 180;
            case "math.max":
            case "math.min":
                {
                    if (a.Pos.Length == 0) throw Err(call, $"{name}: en az bir değer gerekli.");
                    double r = double.NaN;
                    foreach (var v in a.Pos)
                    {
                        double d = Num(v, call);
                        if (double.IsNaN(d)) return double.NaN;
                        r = double.IsNaN(r) ? d : name == "math.max" ? Math.Max(r, d) : Math.Min(r, d);
                    }
                    return r;
                }
            case "math.avg":
                {
                    if (a.Pos.Length == 0) throw Err(call, "math.avg: en az bir değer gerekli.");
                    double s = 0;
                    foreach (var v in a.Pos) s += Num(v, call);
                    return s / a.Pos.Length;
                }
            case "math.sum":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    return SumOf(b, a.Len(1, "length"));
                }
            case "math.random": return 0.5;
        }

        if (name.StartsWith("ta.")) return CallTa(name, a);
        if (name.StartsWith("input")) throw Err(call, $"{name} desteklenmiyor.");
        if (name.StartsWith("strategy")) throw Err(call, "strategy.* komutları desteklenmiyor (yalnızca gösterge script'leri). Al/sat kurallarını strateji editöründe kurun.");
        if (name.StartsWith("array.") || name.StartsWith("matrix.") || name.StartsWith("map.")) throw Err(call, "Diziler (array/matrix/map) desteklenmiyor.");
        if (name.StartsWith("request.") || name.StartsWith("ticker.")) throw Err(call, $"{name} (başka sembol verisi) desteklenmiyor.");
        throw Err(call, $"Desteklenmeyen ya da tanımlanmamış fonksiyon: {call.Name}(...)");
    }

    private static int Byte(double d) => double.IsNaN(d) ? 0 : (int)Math.Clamp(Math.Round(d), 0, 255);

    private object? CallTa(string name, Args a)
    {
        var call = a.Call;
        switch (name)
        {
            case "ta.sma": { var b = B(call); b.Push(a.N(0, "source")); return SmaOf(b, a.Len(1, "length")); }
            case "ta.ema": return EmaStep(M(call), "e", a.N(0, "source"), a.Len(1, "length"));
            case "ta.rma": return RmaStep(M(call), "e", a.N(0, "source"), a.Len(1, "length"));
            case "ta.wma": { var b = B(call); b.Push(a.N(0, "source")); return WmaOf(b, a.Len(1, "length")); }
            case "ta.vwma":
                {
                    double src = a.N(0, "source");
                    var pv = B(call, "pv"); var vv = B(call, "v");
                    int len = a.Len(1, "length");
                    pv.Push(src * V(_bar)); vv.Push(V(_bar));
                    return Div(SmaOf(pv, len), SmaOf(vv, len));
                }
            case "ta.hma":
                {
                    int len = a.Len(1, "length");
                    double src = a.N(0, "source");
                    var b = B(call, "s");
                    b.Push(src);
                    double raw = 2 * WmaOf(b, Math.Max(1, len / 2)) - WmaOf(b, len);
                    var r = B(call, "r");
                    r.Push(raw);
                    return WmaOf(r, Math.Max(1, (int)Math.Floor(Math.Sqrt(len))));
                }
            case "ta.swma":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    if (b.Count < 4) return double.NaN;
                    return b[3] / 6 + b[2] * 2 / 6 + b[1] * 2 / 6 + b[0] / 6;
                }
            case "ta.alma":
                {
                    var b = B(call);
                    b.Push(a.N(0, "series"));
                    int len = a.Len(1, "length");
                    double offset = a.N(2, "offset", 0.85), sigma = a.N(3, "sigma", 6);
                    bool floor = Bool(a.Get(4, "floor", false));
                    if (len < 1 || b.Count < len) return double.NaN;
                    double m = offset * (len - 1);
                    if (floor) m = Math.Floor(m);
                    double s = len / sigma, norm = 0, sum = 0;
                    for (int i = 0; i < len; i++)
                    {
                        double w = Math.Exp(-((i - m) * (i - m)) / (2 * s * s));
                        norm += w;
                        sum += b[len - 1 - i] * w;
                    }
                    return sum / norm;
                }
            case "ta.linreg":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    int len = a.Len(1, "length");
                    int off = a.Len(2, "offset", 0);
                    if (len < 1 || b.Count < len) return double.NaN;
                    double sx = 0, sy = 0, sxx = 0, sxy = 0;
                    for (int i = 0; i < len; i++)
                    {
                        double x = i, y = b[len - 1 - i];
                        sx += x; sy += y; sxx += x * x; sxy += x * y;
                    }
                    double den = len * sxx - sx * sx;
                    double slope = den == 0 ? 0 : (len * sxy - sx * sy) / den;
                    double intercept = (sy - slope * sx) / len;
                    return intercept + slope * (len - 1 - off);
                }
            case "ta.stdev":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    return StdevOf(b, a.Len(1, "length"), Bool(a.Get(2, "biased", true)));
                }
            case "ta.variance":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    double sd = StdevOf(b, a.Len(1, "length"), Bool(a.Get(2, "biased", true)));
                    return sd * sd;
                }
            case "ta.dev": { var b = B(call); b.Push(a.N(0, "source")); return DevOf(b, a.Len(1, "length")); }
            case "ta.median":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    int len = a.Len(1, "length");
                    if (len < 1 || b.Count < len) return double.NaN;
                    var arr = Enumerable.Range(0, len).Select(k => b[k]).OrderBy(x => x).ToArray();
                    return len % 2 == 1 ? arr[len / 2] : (arr[len / 2 - 1] + arr[len / 2]) / 2;
                }
            case "ta.percentrank":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    int len = a.Len(1, "length");
                    if (len < 1 || b.Count < len + 1) return double.NaN;
                    double cur = b[0];
                    int cnt = 0;
                    for (int k = 1; k <= len; k++) if (b[k] <= cur) cnt++;
                    return 100.0 * cnt / len;
                }
            case "ta.highest":
            case "ta.lowest":
            case "ta.highestbars":
            case "ta.lowestbars":
                {
                    bool max = name.Contains("highest");
                    double src; int len;
                    if (a.Pos.Length >= 2 || a.Named.ContainsKey("source")) { src = a.N(0, "source"); len = a.Len(1, "length"); }
                    else { src = max ? H(_bar) : L(_bar); len = a.Len(0, "length"); }
                    var b = B(call);
                    b.Push(src);
                    var (v, off) = ExtremeOf(b, len, max);
                    return name.EndsWith("bars") ? (double.IsNaN(v) ? double.NaN : -off) : v;
                }
            case "ta.range":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    int len = a.Len(1, "length");
                    return ExtremeOf(b, len, true).Value - ExtremeOf(b, len, false).Value;
                }

            case "ta.tr": return TrueRange(_bar, Bool(a.Get(0, "handle_na", false)));
            case "ta.atr": return RmaStep(M(call), "atr", TrueRange(_bar, true), a.Len(0, "length"));

            case "ta.rsi":
                {
                    var m = M(call);
                    double src = a.N(0, "source");
                    int len = a.Len(1, "length");
                    double prev = m.Prev;
                    m.Prev = src;
                    double up = double.IsNaN(prev) || double.IsNaN(src) ? double.NaN : Math.Max(src - prev, 0);
                    double dn = double.IsNaN(prev) || double.IsNaN(src) ? double.NaN : Math.Max(prev - src, 0);
                    double ru = RmaStep(m, "u", up, len), rd = RmaStep(m, "d", dn, len);
                    if (double.IsNaN(ru) || double.IsNaN(rd)) return double.NaN;
                    return rd == 0 ? 100.0 : ru == 0 ? 0.0 : 100 - 100 / (1 + ru / rd);
                }

            case "ta.change":
            case "ta.mom":
            case "ta.roc":
                {
                    var x = a.Get(0, "source");
                    int len = a.Len(1, "length", name == "ta.change" ? 1 : -1);
                    var b = B(call);
                    b.Push(x is bool bx ? (bx ? 1 : 0) : Num(x, call));
                    double prev = b[len], cur = b[0];
                    if (x is bool) return !double.IsNaN(prev) && prev != cur;
                    if (name == "ta.roc") return prev == 0 || double.IsNaN(prev) ? double.NaN : 100 * (cur - prev) / prev;
                    return cur - prev;
                }

            case "ta.crossover":
            case "ta.crossunder":
            case "ta.cross":
                {
                    var m = M(call);
                    double x = a.N(0, "source1"), y = a.N(1, "source2");
                    double px = m.Prev, py = m.Prev2;
                    m.Prev = x; m.Prev2 = y;
                    if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(px) || double.IsNaN(py)) return false;
                    bool over = x > y && px <= py, under = x < y && px >= py;
                    return name == "ta.crossover" ? over : name == "ta.crossunder" ? under : over || under;
                }

            case "ta.rising":
            case "ta.falling":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    int len = a.Len(1, "length");
                    if (len < 1 || b.Count < len + 1) return false;
                    double cur = b[0];
                    for (int k = 1; k <= len; k++)
                        if (name == "ta.rising" ? !(cur > b[k]) : !(cur < b[k])) return false;
                    return true;
                }

            case "ta.cum":
                {
                    var m = M(call);
                    double d = a.N(0, "source");
                    m.Prev = (double.IsNaN(m.Prev) ? 0 : m.Prev) + (double.IsNaN(d) ? 0 : d);
                    return m.Prev;
                }

            case "ta.valuewhen":
                {
                    bool cond = Bool(a.Get(0, "condition"));
                    double src = a.N(1, "source");
                    int occ = a.Len(2, "occurrence", 0);
                    var b = B(call);
                    if (cond) b.Push(src);
                    return b[occ];
                }

            case "ta.barssince":
                {
                    var m = M(call);
                    bool cond = Bool(a.Get(0, "condition"));
                    if (cond) m.Count = 1;
                    else if (m.Count > 0) m.Count++;
                    return m.Count > 0 ? m.Count - 1 : double.NaN;
                }

            case "ta.macd":
                {
                    var m = M(call);
                    double src = a.N(0, "source");
                    double fast = EmaStep(m, "f", src, a.Len(1, "fastlen"));
                    double slow = EmaStep(m, "s", src, a.Len(2, "slowlen"));
                    double macd = fast - slow;
                    double sig = EmaStep(m, "g", macd, a.Len(3, "siglen"));
                    return new object?[] { macd, sig, macd - sig };
                }

            case "ta.bb":
            case "ta.bbw":
                {
                    var b = B(call);
                    b.Push(a.N(0, "series"));
                    int len = a.Len(1, "length");
                    double mult = a.N(2, "mult");
                    double mid = SmaOf(b, len), dev = mult * StdevOf(b, len, true);
                    if (name == "ta.bbw") return Div((mid + dev) - (mid - dev), mid) * 100;
                    return new object?[] { mid, mid + dev, mid - dev };
                }

            case "ta.kc":
                {
                    var m = M(call);
                    double src = a.N(0, "series");
                    int len = a.Len(1, "length");
                    double mult = a.N(2, "mult");
                    bool useTr = Bool(a.Get(3, "useTrueRange", true));
                    double basis = EmaStep(m, "b", src, len);
                    double range = EmaStep(m, "r", useTr ? TrueRange(_bar, true) : H(_bar) - L(_bar), len);
                    return new object?[] { basis, basis + range * mult, basis - range * mult };
                }

            case "ta.stoch":
                {
                    double src = a.N(0, "source"), hi = a.N(1, "high"), lo = a.N(2, "low");
                    int len = a.Len(3, "length");
                    var bh = B(call, "h"); var bl = B(call, "l");
                    bh.Push(hi); bl.Push(lo);
                    double hh = ExtremeOf(bh, len, true).Value, ll = ExtremeOf(bl, len, false).Value;
                    return Div(100 * (src - ll), hh - ll);
                }

            case "ta.wpr":
                {
                    int len = a.Len(0, "length");
                    var bh = B(call, "h"); var bl = B(call, "l");
                    bh.Push(H(_bar)); bl.Push(L(_bar));
                    double hh = ExtremeOf(bh, len, true).Value, ll = ExtremeOf(bl, len, false).Value;
                    return Div(100 * (C(_bar) - hh), hh - ll);
                }

            case "ta.cci":
                {
                    var b = B(call);
                    b.Push(a.N(0, "source"));
                    int len = a.Len(1, "length");
                    double ma = SmaOf(b, len), dev = DevOf(b, len);
                    return Div(b[0] - ma, 0.015 * dev);
                }

            case "ta.mfi":
                {
                    var m = M(call);
                    double src = a.N(0, "series");
                    int len = a.Len(1, "length");
                    double prev = m.Prev;
                    m.Prev = src;
                    double ch = src - prev;
                    var up = B(call, "u"); var dn = B(call, "d");
                    up.Push(double.IsNaN(ch) ? double.NaN : ch <= 0 ? 0 : V(_bar) * src);
                    dn.Push(double.IsNaN(ch) ? double.NaN : ch >= 0 ? 0 : V(_bar) * src);
                    double u = SumOf(up, len), d = SumOf(dn, len);
                    if (double.IsNaN(u) || double.IsNaN(d)) return double.NaN;
                    return d == 0 ? 100.0 : 100 - 100 / (1 + u / d);
                }

            case "ta.cmo":
                {
                    var m = M(call);
                    double src = a.N(0, "series");
                    int len = a.Len(1, "length");
                    double ch = src - m.Prev;
                    m.Prev = src;
                    var up = B(call, "u"); var dn = B(call, "d");
                    up.Push(double.IsNaN(ch) ? double.NaN : ch >= 0 ? ch : 0);
                    dn.Push(double.IsNaN(ch) ? double.NaN : ch >= 0 ? 0 : -ch);
                    double s1 = SumOf(up, len), s2 = SumOf(dn, len);
                    return Div(100 * (s1 - s2), s1 + s2);
                }

            case "ta.tsi":
                {
                    var m = M(call);
                    double src = a.N(0, "source");
                    int sl = a.Len(1, "short_length"), ll = a.Len(2, "long_length");
                    double pc = src - m.Prev;
                    m.Prev = src;
                    double d1 = EmaStep(m, "a2", EmaStep(m, "a1", pc, ll), sl);
                    double d2 = EmaStep(m, "b2", EmaStep(m, "b1", Math.Abs(pc), ll), sl);
                    return Div(d1, d2);
                }

            case "ta.correlation":
                {
                    var bx = B(call, "x"); var by = B(call, "y");
                    bx.Push(a.N(0, "source1")); by.Push(a.N(1, "source2"));
                    int len = a.Len(2, "length");
                    if (len < 2 || bx.Count < len) return double.NaN;
                    double mx = SmaOf(bx, len), my = SmaOf(by, len), sxy = 0, sxx = 0, syy = 0;
                    for (int k = 0; k < len; k++)
                    {
                        double dx = bx[k] - mx, dy = by[k] - my;
                        sxy += dx * dy; sxx += dx * dx; syy += dy * dy;
                    }
                    return Div(sxy, Math.Sqrt(sxx * syy));
                }

            case "ta.pivothigh":
            case "ta.pivotlow":
                {
                    bool high = name == "ta.pivothigh";
                    double src; int left, right;
                    if (a.Pos.Length >= 3) { src = a.N(0, "source"); left = a.Len(1, "leftbars"); right = a.Len(2, "rightbars"); }
                    else { src = high ? H(_bar) : L(_bar); left = a.Len(0, "leftbars"); right = a.Len(1, "rightbars"); }
                    var b = B(call);
                    b.Push(src);
                    if (b.Count < left + right + 1) return double.NaN;
                    double pv = b[right];
                    if (double.IsNaN(pv)) return double.NaN;
                    for (int k = 0; k <= left + right; k++)
                    {
                        if (k == right) continue;
                        double x = b[k];
                        if (double.IsNaN(x)) return double.NaN;
                        // yeni mumlar (k < right) eşit olabilir, eski mumlar kesinlikle geride kalmalı
                        bool fail = high ? (k < right ? x > pv : x >= pv) : (k < right ? x < pv : x <= pv);
                        if (fail) return double.NaN;
                    }
                    return pv;
                }

            case "ta.supertrend":
                {
                    var m = M(call);
                    double factor = a.N(0, "factor");
                    int len = a.Len(1, "atrPeriod");
                    double atr = RmaStep(m, "atr", TrueRange(_bar, true), len);
                    var st = m.Get<SupertrendState>("st");
                    double src = (H(_bar) + L(_bar)) / 2;
                    double up = src + factor * atr, lo = src - factor * atr;
                    double prevLo = double.IsNaN(st.Lower) ? 0 : st.Lower, prevUp = double.IsNaN(st.Upper) ? 0 : st.Upper;
                    double pc = C(_bar - 1);
                    lo = lo > prevLo || pc < prevLo ? lo : prevLo;
                    up = up < prevUp || pc > prevUp ? up : prevUp;
                    int dir;
                    if (double.IsNaN(st.PrevAtr)) dir = 1;
                    else if (st.Trend == st.Upper) dir = C(_bar) > up ? -1 : 1;
                    else dir = C(_bar) < lo ? 1 : -1;
                    double trend = dir == -1 ? lo : up;
                    st.Lower = lo; st.Upper = up; st.Trend = trend; st.PrevAtr = atr;
                    return new object?[] { trend, (double)dir };
                }

            case "ta.dmi":
                {
                    var m = M(call);
                    int len = a.Len(0, "diLength"), sig = a.Len(1, "adxSmoothing");
                    double up = _bar > 0 ? H(_bar) - H(_bar - 1) : double.NaN;
                    double down = _bar > 0 ? L(_bar - 1) - L(_bar) : double.NaN;
                    double plusDM = double.IsNaN(up) ? double.NaN : up > down && up > 0 ? up : 0;
                    double minusDM = double.IsNaN(down) ? double.NaN : down > up && down > 0 ? down : 0;
                    double trur = RmaStep(m, "tr", TrueRange(_bar, false), len);
                    double plus = 100 * RmaStep(m, "p", plusDM, len) / trur;
                    double minus = 100 * RmaStep(m, "m", minusDM, len) / trur;
                    if (double.IsNaN(plus) || double.IsInfinity(plus)) plus = m.Prev; else m.Prev = plus;
                    if (double.IsNaN(minus) || double.IsInfinity(minus)) minus = m.Prev2; else m.Prev2 = minus;
                    double sum = plus + minus;
                    double adx = 100 * RmaStep(m, "adx", Math.Abs(plus - minus) / (sum == 0 ? 1 : sum), sig);
                    return new object?[] { plus, minus, adx };
                }

            case "ta.sar":
                {
                    double start = a.N(0, "start"), inc = a.N(1, "inc"), max = a.N(2, "max");
                    var s = M(call).Get<SarState>("s");
                    return s.Step(this, start, inc, max);
                }
        }
        throw Err(call, $"Desteklenmeyen fonksiyon: {call.Name}(...)");
    }

    private sealed class SupertrendState
    {
        public double Lower = double.NaN, Upper = double.NaN, Trend = double.NaN, PrevAtr = double.NaN;
    }

    private sealed class SarState
    {
        private double _sar = double.NaN, _ep, _af;
        private bool _long, _started;

        public double Step(PineRuntime r, double start, double inc, double max)
        {
            int i = r._bar;
            if (i == 0) return double.NaN;
            double h = r.H(i), l = r.L(i);
            if (!_started)
            {
                _started = true;
                _long = r.C(i) >= r.C(i - 1);
                _af = start;
                if (_long) { _sar = r.L(i - 1); _ep = Math.Max(r.H(i - 1), h); }
                else { _sar = r.H(i - 1); _ep = Math.Min(r.L(i - 1), l); }
            }
            else
            {
                _sar += _af * (_ep - _sar);
                if (_long)
                {
                    _sar = Math.Min(_sar, Math.Min(r.L(i - 1), i >= 2 ? r.L(i - 2) : r.L(i - 1)));
                    if (l < _sar) { _long = false; _sar = Math.Max(_ep, h); _ep = l; _af = start; }
                    else if (h > _ep) { _ep = h; _af = Math.Min(max, _af + inc); }
                }
                else
                {
                    _sar = Math.Max(_sar, Math.Max(r.H(i - 1), i >= 2 ? r.H(i - 2) : r.H(i - 1)));
                    if (h > _sar) { _long = true; _sar = Math.Min(_ep, l); _ep = h; _af = start; }
                    else if (l < _ep) { _ep = l; _af = Math.Min(max, _af + inc); }
                }
            }
            return _sar;
        }
    }
}
