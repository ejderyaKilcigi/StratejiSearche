using System.Globalization;

namespace StratejiSearche.Core.Pine;

/// <summary>
/// Pine Script yorumlayıcısı: script'i her mum için baştan sona çalıştırır (TradingView gibi).
/// Değişkenlerin geçmişi (x[1]) mum sonunda kaydedilir; ta.* fonksiyonları her çağrı yeri için kendi durumunu tutar.
/// </summary>
internal sealed partial class PineRuntime
{
    private readonly PineScript _script;
    private readonly IReadOnlyList<Candle> _c;
    private readonly IReadOnlyDictionary<int, double>? _inputs;
    private readonly int _n;
    private int _bar;
    private readonly double[][] _out;

    /// <summary>Değişken: anlık değer ve mum sonu geçmişi.</summary>
    private sealed class Slot
    {
        public object? Cur = double.NaN;
        public object?[] Hist = null!;
        public bool Initialized;
    }

    private readonly Dictionary<string, Slot> _slots = new();
    private readonly List<Slot> _allSlots = new();
    private readonly Dictionary<string, object> _states = new();
    private string _ctx = "";
    private int _depth;
    private long _ops;
    private const long MaxOps = 200_000_000;

    private sealed class BreakSignal : Exception { }
    private sealed class ContinueSignal : Exception { }
    private static readonly BreakSignal BreakEx = new();
    private static readonly ContinueSignal ContinueEx = new();

    public PineRuntime(PineScript script, IReadOnlyList<Candle> candles, IReadOnlyDictionary<int, double>? inputs)
    {
        _script = script;
        _c = candles;
        _inputs = inputs;
        _n = candles.Count;
        _out = new double[script.Plots.Count][];
        for (int k = 0; k < _out.Length; k++) { _out[k] = new double[_n]; Array.Fill(_out[k], double.NaN); }
    }

    public double[][] Run()
    {
        for (_bar = 0; _bar < _n; _bar++)
        {
            _ctx = "";
            try
            {
                ExecBlock(_script.Program);
            }
            catch (BreakSignal) { throw new PineException("'break' yalnızca döngü içinde kullanılabilir."); }
            catch (ContinueSignal) { throw new PineException("'continue' yalnızca döngü içinde kullanılabilir."); }
            foreach (var s in _allSlots) s.Hist[_bar] = s.Cur;
        }
        return _out;
    }

    private static PineException Err(Node n, string msg) => new(msg, n.Line);

    // ---------------------------------------------------------------- değişkenler

    private Slot? FindSlot(string name)
    {
        if (_ctx.Length > 0 && _slots.TryGetValue(_ctx + "|" + name, out var s)) return s;
        return _slots.TryGetValue("|" + name, out s) ? s : null;
    }

    private Slot NewSlot(string name)
    {
        string key = _ctx + "|" + name;
        if (!_slots.TryGetValue(key, out var s))
        {
            s = new Slot { Hist = new object?[_n] };
            for (int i = 0; i < _n; i++) s.Hist[i] = double.NaN;
            _slots[key] = s;
            _allSlots.Add(s);
        }
        return s;
    }

    // ---------------------------------------------------------------- deyimler

    private object? ExecBlock(List<Stmt> body)
    {
        object? last = double.NaN;
        foreach (var st in body) last = Exec(st);
        return last;
    }

    private object? Exec(Stmt st)
    {
        if (++_ops > MaxOps) throw Err(st, "Script çok uzun sürüyor (sonsuz döngü olabilir).");
        switch (st)
        {
            case ExprStmt es:
                return Eval(es.E);

            case DeclStmt d:
                {
                    var slot = NewSlot(d.Name);
                    if (d.IsVar)
                    {
                        if (!slot.Initialized) { slot.Cur = Eval(d.Value); slot.Initialized = true; }
                        return slot.Cur;
                    }
                    slot.Cur = Eval(d.Value);
                    slot.Initialized = true;
                    return slot.Cur;
                }

            case TupleDeclStmt td:
                {
                    var v = Eval(td.Value);
                    if (v is not object?[] arr) throw Err(td, "Sağ taraf birden fazla değer (demet) döndürmüyor.");
                    if (arr.Length < td.Names.Count) throw Err(td, $"Sağ taraf {arr.Length} değer döndürüyor, {td.Names.Count} bekleniyordu.");
                    for (int i = 0; i < td.Names.Count; i++)
                    {
                        if (td.Names[i] == "_") continue;
                        var slot = NewSlot(td.Names[i]);
                        slot.Cur = arr[i];
                        slot.Initialized = true;
                    }
                    return double.NaN;
                }

            case AssignStmt a:
                {
                    var slot = FindSlot(a.Name) ?? throw Err(a, $"'{a.Name}' tanımlanmamış; önce '{a.Name} = ...' ile tanımlayın.");
                    var v = Eval(a.Value);
                    slot.Cur = a.Op switch
                    {
                        ":=" => v,
                        "+=" => Add(slot.Cur, v, a),
                        "-=" => Num(slot.Cur, a) - Num(v, a),
                        "*=" => Num(slot.Cur, a) * Num(v, a),
                        "/=" => Div(Num(slot.Cur, a), Num(v, a)),
                        "%=" => Mod(Num(slot.Cur, a), Num(v, a)),
                        _ => v
                    };
                    return slot.Cur;
                }

            case ForStmt f:
                {
                    double from = Num(Eval(f.From), f), to = Num(Eval(f.To), f);
                    if (double.IsNaN(from) || double.IsNaN(to)) return double.NaN;
                    double step = f.By != null ? Math.Abs(Num(Eval(f.By), f)) : 1;
                    if (step == 0 || double.IsNaN(step)) throw Err(f, "Döngü adımı 0 olamaz.");
                    if (to < from) step = -step;
                    var slot = NewSlot(f.Var);
                    slot.Initialized = true;
                    object? last = double.NaN;
                    int guard = 0;
                    for (double i = from; step > 0 ? i <= to + 1e-9 : i >= to - 1e-9; i += step)
                    {
                        if (++guard > 100_000) throw Err(f, "Döngü 100.000 adımı aştı.");
                        slot.Cur = i;
                        try { last = ExecBlock(f.Body); }
                        catch (BreakSignal) { break; }
                        catch (ContinueSignal) { }
                    }
                    return last;
                }

            case WhileStmt w:
                {
                    int guard = 0;
                    object? last = double.NaN;
                    while (Bool(Eval(w.Cond)))
                    {
                        if (++guard > 100_000) throw Err(w, "while döngüsü 100.000 adımı aştı (sonsuz döngü olabilir).");
                        try { last = ExecBlock(w.Body); }
                        catch (BreakSignal) { break; }
                        catch (ContinueSignal) { }
                    }
                    return last;
                }

            case BreakStmt: throw BreakEx;
            case ContinueStmt: throw ContinueEx;
            case FuncDef: return double.NaN;
        }
        throw Err(st, "Bilinmeyen deyim.");
    }

    // ---------------------------------------------------------------- ifadeler

    private object? Eval(Expr e)
    {
        switch (e)
        {
            case NumExpr n: return n.Value;
            case StrExpr s: return s.Value;
            case BoolExpr b: return b.Value;
            case NaExpr: return double.NaN;
            case ColorExpr c: return new PineColor(c.Hex[..7], c.Hex.Length == 9 ? Math.Round((255 - int.Parse(c.Hex[7..], NumberStyles.HexNumber)) / 2.55) : 0);
            case IdentExpr id: return Ident(id, 0);

            case IndexExpr ix:
                {
                    double kd = Num(Eval(ix.Index), ix);
                    if (double.IsNaN(kd)) return double.NaN;
                    int k = (int)Math.Floor(kd);
                    if (k < 0) throw Err(ix, "Geçmiş indeksi negatif olamaz (geleceğe bakılamaz).");
                    if (ix.Target is IdentExpr tid) return Ident(tid, k);
                    // genel ifade: her mumda hesaplanıp kendi geçmişinde tutulur
                    var hist = State(ix, () => { var h = new object?[_n]; Array.Fill(h, double.NaN); return h; });
                    var v = Eval(ix.Target);
                    hist[_bar] = v;
                    return _bar - k >= 0 ? hist[_bar - k] : double.NaN;
                }

            case UnaryExpr u:
                {
                    var v = Eval(u.Operand);
                    return u.Op switch
                    {
                        "not" => !Bool(v),
                        "-" => -Num(v, u),
                        _ => Num(v, u)
                    };
                }

            case BinaryExpr b:
                {
                    if (b.Op == "and") return Bool(Eval(b.Left)) && Bool(Eval(b.Right));
                    if (b.Op == "or") return Bool(Eval(b.Left)) || Bool(Eval(b.Right));
                    var l = Eval(b.Left);
                    var r = Eval(b.Right);
                    switch (b.Op)
                    {
                        case "+": return Add(l, r, b);
                        case "-": return Num(l, b) - Num(r, b);
                        case "*": return Num(l, b) * Num(r, b);
                        case "/": return Div(Num(l, b), Num(r, b));
                        case "%": return Mod(Num(l, b), Num(r, b));
                        case "==": return Equal(l, r);
                        case "!=": return !Equal(l, r);
                        case "<": return Num(l, b) < Num(r, b);
                        case ">": return Num(l, b) > Num(r, b);
                        case "<=": return Num(l, b) <= Num(r, b);
                        case ">=": return Num(l, b) >= Num(r, b);
                    }
                    throw Err(b, $"Bilinmeyen işlem: {b.Op}");
                }

            case TernaryExpr t: return Bool(Eval(t.Cond)) ? Eval(t.Then) : Eval(t.Else);

            case TupleExpr tu: return tu.Items.Select(Eval).ToArray();

            case IfExpr ie:
                foreach (var (cond, body) in ie.Branches)
                    if (Bool(Eval(cond))) return ExecBlock(body);
                return ie.Else != null ? ExecBlock(ie.Else) : double.NaN;

            case SwitchExpr sw:
                {
                    object? subject = sw.Subject != null ? Eval(sw.Subject) : null;
                    foreach (var (m, body) in sw.Cases)
                    {
                        if (m == null) return ExecBlock(body);
                        var mv = Eval(m);
                        bool hit = sw.Subject != null ? Equal(subject, mv) : Bool(mv);
                        if (hit) return ExecBlock(body);
                    }
                    return double.NaN;
                }

            case CallExpr call: return Call(call);
        }
        throw Err(e, "Bilinmeyen ifade.");
    }

    private object? Ident(IdentExpr id, int k)
    {
        var slot = FindSlot(id.Name);
        if (slot != null)
        {
            if (k == 0) return slot.Cur;
            return _bar - k >= 0 ? slot.Hist[_bar - k] : double.NaN;
        }
        int bar = _bar - k;
        return Builtin(id, bar, k);
    }

    // ---------------------------------------------------------------- yardımcılar

    internal static double Num(object? v, Node n) => v switch
    {
        double d => d,
        bool b => b ? 1 : 0,
        int i => i,
        null => double.NaN,
        string => throw Err(n, "Metin, sayı yerine kullanılamaz."),
        PineColor => throw Err(n, "Renk, sayı yerine kullanılamaz."),
        object?[] => throw Err(n, "Birden fazla değer döndüren ifade burada kullanılamaz; [a, b] = ... ile ayırın."),
        _ => throw Err(n, "Sayı bekleniyordu.")
    };

    internal static bool Bool(object? v) => v switch
    {
        bool b => b,
        double d => !double.IsNaN(d) && d != 0,
        null => false,
        _ => true
    };

    private static double Div(double a, double b) => b == 0 ? double.NaN : a / b;
    private static double Mod(double a, double b) => b == 0 ? double.NaN : a % b;

    private static object? Add(object? l, object? r, Node n)
    {
        if (l is string ls) return ls + ToText(r);
        if (r is string rs) return ToText(l) + rs;
        return Num(l, n) + Num(r, n);
    }

    internal static string ToText(object? v) => v switch
    {
        double d => double.IsNaN(d) ? "NaN" : d.ToString("0.########", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        string s => s,
        PineColor c => c.Hex,
        _ => ""
    };

    private static bool Equal(object? a, object? b)
    {
        if (a is string || b is string) return Equals(a, b);
        if (a is PineColor ca && b is PineColor cb) return ca.Hex == cb.Hex;
        if (a is bool || b is bool) return Bool(a) == Bool(b);
        double x = a is double dx ? dx : double.NaN, y = b is double dy ? dy : double.NaN;
        return x == y;
    }

    /// <summary>Çağrı yerine (ve kullanıcı fonksiyonu bağlamına) özel durum nesnesi.</summary>
    private T State<T>(Node n, Func<T> create, string suffix = "") where T : class
    {
        string key = _ctx + "#" + n.Id + suffix;
        if (_states.TryGetValue(key, out var o)) return (T)o;
        var s = create();
        _states[key] = s;
        return s;
    }
}
