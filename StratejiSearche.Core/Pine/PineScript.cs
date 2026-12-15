using System.Globalization;

namespace StratejiSearche.Core.Pine;

public enum PineInputKind { Int, Float, Bool, Source, String, Other }

/// <summary>Script'teki bir input() çağrısı.</summary>
public sealed class PineInput
{
    public int Index { get; init; }
    public PineInputKind Kind { get; init; }
    public string Title { get; init; } = "";
    /// <summary>Sayısal varsayılan; Bool'da 0/1, Source ve seçenekli String'de seçeneğin sırası.</summary>
    public double Default { get; init; }
    public string? DefaultText { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public string[]? Options { get; init; }

    /// <summary>Strateji editöründe parametre olarak gösterilebilir mi (sayı, evet/hayır, kaynak ya da seçenekli metin).</summary>
    public bool IsParameter => Kind is PineInputKind.Int or PineInputKind.Float or PineInputKind.Bool or PineInputKind.Source
                               || (Kind == PineInputKind.String && Options is { Length: > 0 });
}

public enum PinePlotKind { Line, Signal }

/// <summary>Script'in bir çıktısı: plot() çizgisi ya da plotshape/plotchar/alertcondition sinyali (1 = var, 0 = yok).</summary>
public sealed class PinePlot
{
    public int Index { get; init; }
    public string Title { get; init; } = "";
    public PinePlotKind Kind { get; init; }
    /// <summary>Sabit renk verilmişse "#RRGGBB".</summary>
    public string? Color { get; init; }
    public bool Dots { get; init; }
    public int Offset { get; init; }
    /// <summary>Sinyal işaretinin yeri: true = mumun altı (belowbar), false = üstü.</summary>
    public bool Below { get; init; }
    /// <summary>Grafikte çizilmez (alertcondition ya da display=display.none); strateji kurallarında kullanılabilir.</summary>
    public bool Hidden { get; init; }
}

/// <summary>fill(p1, p2): iki plot arası boyama.</summary>
public sealed record PineFill(int From, int To, string? Color);

/// <summary>Derlenmiş Pine Script göstergesi. <see cref="Run"/> her çağrıda yeni bir yorumlayıcı kullanır (iş parçacığı güvenli).</summary>
public sealed class PineScript
{
    internal List<Stmt> Program { get; }
    internal Dictionary<string, FuncDef> Functions { get; }

    public string Title { get; private set; } = "Pine göstergesi";
    public bool Overlay { get; private set; }
    public List<PineInput> Inputs { get; } = new();
    public List<PinePlot> Plots { get; } = new();
    public List<double> HLines { get; } = new();
    public List<PineFill> Fills { get; } = new();
    /// <summary>Hata olmayan ama yok sayılan şeyler (ör. label.new, bgcolor).</summary>
    public List<string> Warnings { get; } = new();

    /// <summary>Strateji editöründe parametre olarak gösterilen ilk 4 girdinin <see cref="PineInput.Index"/> değerleri.</summary>
    public List<int> ParamInputs { get; } = new();
    public const int MaxParams = 4;

    private PineScript(List<Stmt> program, Dictionary<string, FuncDef> functions)
    {
        Program = program;
        Functions = functions;
    }

    public static readonly string[] SourceNames = { "open", "high", "low", "close", "hl2", "hlc3", "ohlc4", "hlcc4", "volume" };

    /// <summary>Kodu derler; hata varsa <see cref="PineException"/> fırlatır.</summary>
    public static PineScript Compile(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new PineException("Kod boş.");
        var parser = new PineParser(code);
        var program = parser.ParseProgram();
        var s = new PineScript(program, parser.Functions);
        s.Analyze();
        return s;
    }

    // ---------------------------------------------------------------- derleme zamanı inceleme

    private readonly Dictionary<string, int> _plotVars = new();
    private readonly Dictionary<string, double> _hlineVars = new();

    private void Analyze()
    {
        foreach (var st in Program) Walk(st, topLevel: true);
        if (Plots.Count == 0)
            throw new PineException("Script hiç çıktı üretmiyor: en az bir plot(...) (ya da plotshape / alertcondition) ekleyin.");
        foreach (var inp in Inputs.Where(i => i.IsParameter).Take(MaxParams)) ParamInputs.Add(inp.Index);
    }

    private void Walk(Stmt st, bool topLevel)
    {
        switch (st)
        {
            case ExprStmt es: WalkExpr(es.E, null); break;
            case DeclStmt d: WalkExpr(d.Value, d.Name); break;
            case TupleDeclStmt td: WalkExpr(td.Value, null); break;
            case AssignStmt a: WalkExpr(a.Value, null); break;
            case ForStmt f: WalkExpr(f.From, null); WalkExpr(f.To, null); if (f.By != null) WalkExpr(f.By, null); foreach (var s in f.Body) Walk(s, false); break;
            case WhileStmt w: WalkExpr(w.Cond, null); foreach (var s in w.Body) Walk(s, false); break;
            case FuncDef fd: foreach (var s in fd.Body) Walk(s, false); break;
        }
    }

    private void WalkExpr(Expr e, string? assignedTo)
    {
        switch (e)
        {
            case CallExpr c:
                foreach (var a in c.Args) WalkExpr(a, null);
                foreach (var (_, v) in c.Named) WalkExpr(v, null);
                OnCall(c, assignedTo);
                break;
            case IndexExpr ix: WalkExpr(ix.Target, null); WalkExpr(ix.Index, null); break;
            case UnaryExpr u: WalkExpr(u.Operand, null); break;
            case BinaryExpr b: WalkExpr(b.Left, null); WalkExpr(b.Right, null); break;
            case TernaryExpr t: WalkExpr(t.Cond, null); WalkExpr(t.Then, null); WalkExpr(t.Else, null); break;
            case TupleExpr tu: foreach (var i in tu.Items) WalkExpr(i, null); break;
            case IfExpr ie:
                foreach (var (c, body) in ie.Branches) { WalkExpr(c, null); foreach (var s in body) Walk(s, false); }
                if (ie.Else != null) foreach (var s in ie.Else) Walk(s, false);
                break;
            case SwitchExpr sw:
                if (sw.Subject != null) WalkExpr(sw.Subject, null);
                foreach (var (m, body) in sw.Cases) { if (m != null) WalkExpr(m, null); foreach (var s in body) Walk(s, false); }
                break;
        }
    }

    private void Warn(string w) { if (!Warnings.Contains(w)) Warnings.Add(w); }

    private void OnCall(CallExpr c, string? assignedTo)
    {
        string name = c.Name;
        switch (name)
        {
            case "indicator":
            case "study":
                {
                    if (Const(c.Arg(0, "title")) is string t) Title = t;
                    var ov = Const(c.Arg(2, "overlay"));
                    Overlay = ov is bool b && b;
                    return;
                }
            case "strategy":
                throw new PineException("strategy(...) script'leri desteklenmiyor. Başlığı indicator(...) yapın; al/sat kurallarını strateji editöründe bu göstergenin çıktılarıyla kurun.", c.Line);
            case "plot":
                {
                    var style = Const(c.Arg(4, "style")) as string ?? "";
                    int offset = (int)NumOr(Const(c.Arg(-1, "offset")), 0);
                    if (offset < 0) { Warn("Negatif offset (geleceğe kaydırma) yok sayıldı."); offset = 0; }
                    AddPlot(c, assignedTo, new PinePlot
                    {
                        Index = Plots.Count,
                        Title = Const(c.Arg(1, "title")) as string ?? $"Çizgi {Plots.Count + 1}",
                        Kind = PinePlotKind.Line,
                        Color = ColorOf(c.Arg(2, "color")),
                        Dots = style.Contains("circles") || style.Contains("cross"),
                        Offset = offset,
                        Hidden = Const(c.Arg(-1, "display")) is string disp && disp == "display.none",
                    });
                    if (style.Contains("histogram") || style.Contains("columns") || style.Contains("area"))
                        Warn("Histogram/sütun/alan çizim stilleri çizgi olarak gösterilir.");
                    return;
                }
            case "plotshape":
            case "plotchar":
            case "plotarrow":
                {
                    string loc = Const(c.Arg(name == "plotshape" ? 3 : name == "plotchar" ? 3 : -1, "location")) as string ?? "";
                    AddPlot(c, assignedTo, new PinePlot
                    {
                        Index = Plots.Count,
                        Title = Const(c.Arg(1, "title")) as string ?? $"Sinyal {Plots.Count + 1}",
                        Kind = PinePlotKind.Signal,
                        Color = ColorOf(c.Arg(name == "plotshape" ? 4 : name == "plotchar" ? 4 : -1, "color")),
                        Below = loc.Contains("below") || loc.Contains("bottom"),
                        Hidden = Const(c.Arg(-1, "display")) is string disp && disp == "display.none",
                    });
                    return;
                }
            case "alertcondition":
                AddPlot(c, assignedTo, new PinePlot
                {
                    Index = Plots.Count,
                    Title = Const(c.Arg(1, "title")) as string ?? $"Alarm {Plots.Count + 1}",
                    Kind = PinePlotKind.Signal,
                    Hidden = true,
                });
                return;
            case "hline":
                {
                    if (Const(c.Arg(0, "price")) is double lv)
                    {
                        c.HLineLevel = lv;
                        if (!HLines.Contains(lv)) HLines.Add(lv);
                        if (assignedTo != null) _hlineVars[assignedTo] = lv;
                    }
                    return;
                }
            case "fill":
                {
                    if (c.Arg(0, "plot1") is IdentExpr a && c.Arg(1, "plot2") is IdentExpr b
                        && _plotVars.TryGetValue(a.Name, out int pa) && _plotVars.TryGetValue(b.Name, out int pb))
                        Fills.Add(new PineFill(pa, pb, ColorOf(c.Arg(2, "color"))));
                    return;
                }
        }

        if (name == "input" || name.StartsWith("input."))
        {
            c.InputIndex = Inputs.Count;
            Inputs.Add(MakeInput(c));
            return;
        }

        if (PineRuntime.IsIgnoredCall(name)) Warn($"{name}(...) grafikte gösterilmez, yok sayıldı.");
    }

    private void AddPlot(CallExpr c, string? assignedTo, PinePlot p)
    {
        if (Plots.Count >= 16) throw new PineException("En fazla 16 çıktı (plot/plotshape/alertcondition) desteklenir.", c.Line);
        c.PlotIndex = p.Index;
        Plots.Add(p);
        if (assignedTo != null) _plotVars[assignedTo] = p.Index;
    }

    private PineInput MakeInput(CallExpr c)
    {
        string name = c.Name;
        var defExpr = c.Arg(0, "defval");
        object? def = Const(defExpr);
        string title = Const(c.Arg(1, "title")) as string ?? $"Girdi {Inputs.Count + 1}";
        double? min = Const(c.Arg(-1, "minval")) as double?;
        double? max = Const(c.Arg(-1, "maxval")) as double?;
        double? step = Const(c.Arg(-1, "step")) as double?;
        string[]? options = null;
        if (c.Arg(-1, "options") is TupleExpr te)
            options = te.Items.Select(i => Const(i)).Select(o => o switch
            {
                string s => s,
                double d => d.ToString(CultureInfo.InvariantCulture),
                bool b => b ? "true" : "false",
                _ => "?"
            }).ToArray();

        PineInputKind kind = name switch
        {
            "input.int" => PineInputKind.Int,
            "input.float" or "input.price" => PineInputKind.Float,
            "input.bool" => PineInputKind.Bool,
            "input.source" => PineInputKind.Source,
            "input.string" => PineInputKind.String,
            "input" => def switch
            {
                bool => PineInputKind.Bool,
                string => PineInputKind.String,
                double => defExpr is NumExpr { IsInt: true } || defExpr is UnaryExpr { Operand: NumExpr { IsInt: true } }
                    ? PineInputKind.Int : PineInputKind.Float,
                _ => defExpr is IdentExpr id && Array.IndexOf(SourceNames, id.Name) >= 0 ? PineInputKind.Source : PineInputKind.Other
            },
            _ => PineInputKind.Other
        };
        // v4: input(14, type=input.integer)
        if (name == "input" && Const(c.Arg(-1, "type")) is string ty)
        {
            if (ty.EndsWith("integer")) kind = PineInputKind.Int;
            else if (ty.EndsWith("float")) kind = PineInputKind.Float;
            else if (ty.EndsWith("bool")) kind = PineInputKind.Bool;
            else if (ty.EndsWith("source")) kind = PineInputKind.Source;
            else if (ty.EndsWith("string")) kind = PineInputKind.String;
        }

        double dv = 0;
        string? text = null;
        switch (kind)
        {
            case PineInputKind.Int:
            case PineInputKind.Float:
                if (def is not double d) throw new PineException("Sayısal girdinin varsayılan değeri sabit bir sayı olmalı.", c.Line);
                dv = d;
                break;
            case PineInputKind.Bool:
                dv = def is bool b && b ? 1 : 0;
                break;
            case PineInputKind.Source:
                {
                    string src = defExpr is IdentExpr id ? id.Name : "close";
                    int ix = Array.IndexOf(SourceNames, src);
                    if (ix < 0) throw new PineException($"Kaynak girdisi için desteklenmeyen varsayılan: {src}", c.Line);
                    dv = ix;
                    options = SourceNames;
                    break;
                }
            case PineInputKind.String:
                text = def as string ?? "";
                if (options != null)
                {
                    int ix = Array.IndexOf(options, text);
                    dv = Math.Max(0, ix);
                }
                break;
            default:
                text = def as string;
                break;
        }
        return new PineInput
        {
            Index = Inputs.Count, Kind = kind, Title = title, Default = dv, DefaultText = text,
            Min = min, Max = max, Step = step, Options = options
        };
    }

    private static double NumOr(object? v, double d) => v is double x ? x : d;

    /// <summary>Sabit ifadeyi derleme zamanında değerlendirir (sayı, metin, bool, renk). Sabit değilse null.</summary>
    internal static object? Const(Expr? e)
    {
        switch (e)
        {
            case null: return null;
            case NumExpr n: return n.Value;
            case StrExpr s: return s.Value;
            case BoolExpr b: return b.Value;
            case ColorExpr c: return new PineColor(c.Hex[..7], 0);
            case IdentExpr id:
                if (PineRuntime.NamedColors.TryGetValue(id.Name, out var hex)) return new PineColor(hex, 0);
                if (PineRuntime.IsEnumConstant(id.Name)) return id.Name;
                return null;
            case UnaryExpr { Op: "-" } u: return Const(u.Operand) is double d ? -d : null;
            case UnaryExpr { Op: "+" } u: return Const(u.Operand) as double?;
            case BinaryExpr b:
                {
                    var l = Const(b.Left);
                    var r = Const(b.Right);
                    if (l is double x && r is double y)
                        return b.Op switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" => y == 0 ? null : x / y, _ => null };
                    if (b.Op == "+" && l is string ls && r is string rs) return ls + rs;
                    return null;
                }
            case CallExpr call when call.Name is "color.new" or "color.rgb":
                if (call.Name == "color.new" && Const(call.Arg(0, "color")) is PineColor pc) return pc;
                if (call.Name == "color.rgb" && Const(call.Arg(0, "red")) is double r1 && Const(call.Arg(1, "green")) is double g1 && Const(call.Arg(2, "blue")) is double b1)
                    return new PineColor($"#{(int)Math.Clamp(r1, 0, 255):X2}{(int)Math.Clamp(g1, 0, 255):X2}{(int)Math.Clamp(b1, 0, 255):X2}", 0);
                return null;
            default: return null;
        }
    }

    /// <summary>Renk ifadesinden varsayılan renk: sabitse o renk, koşulluysa ilk sabit renk.</summary>
    private static string? ColorOf(Expr? e)
    {
        switch (e)
        {
            case null: return null;
            case TernaryExpr t: return ColorOf(t.Then) ?? ColorOf(t.Else);
            default: return Const(e) is PineColor c ? c.Hex : null;
        }
    }

    // ---------------------------------------------------------------- çalıştırma

    /// <summary>
    /// Script'i tüm mumlar üzerinde çalıştırır. Dönen dizinin k. elemanı k. çıktının (plot) mum başına değerleridir; na = NaN.
    /// <paramref name="inputs"/>: girdi sırası → değer (sayı; Bool'da 0/1; Source ve seçenekli String'de seçenek sırası).
    /// </summary>
    public double[][] Run(IReadOnlyList<Candle> candles, IReadOnlyDictionary<int, double>? inputs = null)
    {
        var rt = new PineRuntime(this, candles, inputs);
        var outputs = rt.Run();
        for (int k = 0; k < Plots.Count; k++)
        {
            int off = Plots[k].Offset;
            if (off <= 0) continue;
            var src = outputs[k];
            var dst = new double[src.Length];
            for (int i = 0; i < dst.Length; i++) dst[i] = i - off >= 0 ? src[i - off] : double.NaN;
            outputs[k] = dst;
        }
        return outputs;
    }
}

/// <summary>Pine rengi: "#RRGGBB" ve saydamlık (0-100).</summary>
internal sealed record PineColor(string Hex, double Transp);
