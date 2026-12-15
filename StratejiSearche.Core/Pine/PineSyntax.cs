using System.Globalization;
using System.Text;

namespace StratejiSearche.Core.Pine;

/// <summary>Pine Script derleme ya da çalıştırma hatası. Mesaj Türkçedir ve satır numarası içerir.</summary>
public class PineException : Exception
{
    public int Line { get; }
    public PineException(string message, int line = 0) : base(line > 0 ? $"Satır {line}: {message}" : message) { Line = line; }
}

// ===================================================================== Sözcükler (token)

internal enum Tk { Num, Str, Color, Ident, Op, End }

internal readonly record struct Token(Tk Kind, string Text, double Value, bool IsInt, int Line)
{
    public bool Is(string s) => (Kind == Tk.Op || Kind == Tk.Ident) && Text == s;
    public override string ToString() => Kind == Tk.End ? "satır sonu" : $"'{Text}'";
}

/// <summary>Bir mantıksal satır: girinti seviyesi (4 boşluk = 1) ve sözcükleri.</summary>
internal sealed class SourceLine
{
    public int Indent;
    public int Line;
    public List<Token> Tokens = new();
}

internal static class PineLexer
{
    private static readonly string[] Ops3 = { };
    private static readonly string[] Ops2 = { ":=", "==", "!=", "<=", ">=", "=>", "+=", "-=", "*=", "/=", "%=" };
    private const string Ops1 = "+-*/%<>=?:()[],.";

    /// <summary>Kodu mantıksal satırlara böler: yorumlar atılır, devam satırları ve parantez içindeki satır sonları birleştirilir.</summary>
    public static List<SourceLine> Split(string code)
    {
        var raw = code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lines = new List<SourceLine>();
        int depth = 0;
        for (int li = 0; li < raw.Length; li++)
        {
            string text = raw[li];
            int indentSpaces = 0, p = 0;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) { indentSpaces += text[p] == '\t' ? 4 : 1; p++; }
            var tokens = Tokenize(text, li + 1);
            if (tokens.Count == 0) continue;

            var prev = lines.Count > 0 ? lines[^1] : null;
            bool cont = prev != null && (depth > 0 || indentSpaces % 4 != 0 || EndsWithContinuation(prev.Tokens));
            if (cont)
            {
                prev!.Tokens.AddRange(tokens);
            }
            else
            {
                lines.Add(new SourceLine { Indent = indentSpaces / 4, Line = li + 1, Tokens = tokens });
            }
            foreach (var t in tokens)
            {
                if (t.Kind != Tk.Op) continue;
                if (t.Text is "(" or "[") depth++;
                else if (t.Text is ")" or "]") depth = Math.Max(0, depth - 1);
            }
        }
        return lines;
    }

    private static bool EndsWithContinuation(List<Token> t)
    {
        if (t.Count == 0) return false;
        var last = t[^1];
        if (last.Kind == Tk.Op) return last.Text is "," or "+" or "-" or "*" or "/" or "%" or "?" or ":" or "==" or "!=" or "<" or ">" or "<=" or ">=";
        return last.Kind == Tk.Ident && last.Text is "and" or "or" or "not";
    }

    private static List<Token> Tokenize(string s, int line)
    {
        var list = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            char ch = s[i];
            if (ch == ' ' || ch == '\t') { i++; continue; }
            if (ch == '/' && i + 1 < s.Length && s[i + 1] == '/') break;   // yorum

            if (char.IsDigit(ch) || (ch == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
            {
                int st = i;
                bool isInt = true;
                while (i < s.Length && char.IsDigit(s[i])) i++;
                if (i < s.Length && s[i] == '.') { isInt = false; i++; while (i < s.Length && char.IsDigit(s[i])) i++; }
                if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
                {
                    int save = i;
                    i++;
                    if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                    if (i < s.Length && char.IsDigit(s[i])) { isInt = false; while (i < s.Length && char.IsDigit(s[i])) i++; }
                    else i = save;
                }
                string txt = s[st..i];
                list.Add(new Token(Tk.Num, txt, double.Parse(txt, NumberStyles.Float, CultureInfo.InvariantCulture), isInt, line));
                continue;
            }

            if (ch == '"' || ch == '\'')
            {
                var sb = new StringBuilder();
                i++;
                while (i < s.Length && s[i] != ch)
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        char e = s[i + 1];
                        sb.Append(e switch { 'n' => '\n', 't' => '\t', _ => e });
                        i += 2;
                        continue;
                    }
                    sb.Append(s[i++]);
                }
                if (i >= s.Length) throw new PineException("Metin (tırnak) kapatılmamış.", line);
                i++;
                list.Add(new Token(Tk.Str, sb.ToString(), 0, false, line));
                continue;
            }

            if (ch == '#')
            {
                int st = ++i;
                while (i < s.Length && Uri.IsHexDigit(s[i])) i++;
                int len = i - st;
                if (len != 6 && len != 8) throw new PineException($"Geçersiz renk: #{s[st..i]}", line);
                list.Add(new Token(Tk.Color, "#" + s[st..i].ToUpperInvariant(), 0, false, line));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                int st = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' ||
                                        (s[i] == '.' && i + 1 < s.Length && (char.IsLetter(s[i + 1]) || s[i + 1] == '_'))))
                    i++;
                list.Add(new Token(Tk.Ident, s[st..i], 0, false, line));
                continue;
            }

            if (i + 1 < s.Length)
            {
                string two = s.Substring(i, 2);
                if (Array.IndexOf(Ops2, two) >= 0) { list.Add(new Token(Tk.Op, two, 0, false, line)); i += 2; continue; }
            }
            if (Ops1.IndexOf(ch) >= 0) { list.Add(new Token(Tk.Op, ch.ToString(), 0, false, line)); i++; continue; }
            throw new PineException($"Tanınmayan karakter: '{ch}'", line);
        }
        return list;
    }
}

// ===================================================================== Sözdizimi ağacı

internal abstract class Node
{
    public int Line;
    public int Id;
}

internal abstract class Expr : Node { }

internal sealed class NumExpr : Expr { public double Value; public bool IsInt; }
internal sealed class StrExpr : Expr { public string Value = ""; }
internal sealed class ColorExpr : Expr { public string Hex = ""; }
internal sealed class BoolExpr : Expr { public bool Value; }
internal sealed class NaExpr : Expr { }
internal sealed class IdentExpr : Expr { public string Name = ""; }
internal sealed class IndexExpr : Expr { public Expr Target = null!; public Expr Index = null!; }
internal sealed class UnaryExpr : Expr { public string Op = ""; public Expr Operand = null!; }
internal sealed class BinaryExpr : Expr { public string Op = ""; public Expr Left = null!, Right = null!; }
internal sealed class TernaryExpr : Expr { public Expr Cond = null!, Then = null!, Else = null!; }
internal sealed class TupleExpr : Expr { public List<Expr> Items = new(); }

internal sealed class CallExpr : Expr
{
    public string Name = "";
    public List<Expr> Args = new();
    public List<(string Name, Expr Value)> Named = new();
    /// <summary>Derlemede atanır: input çağrısıysa girdinin sırası, plot benzeri çağrıysa çıktının sırası.</summary>
    public int InputIndex = -1;
    public int PlotIndex = -1;
    public double HLineLevel = double.NaN;

    public Expr? Arg(int pos, string name)
    {
        foreach (var (n, v) in Named) if (n == name) return v;
        return pos >= 0 && pos < Args.Count ? Args[pos] : null;
    }
}

internal sealed class IfExpr : Expr
{
    public List<(Expr Cond, List<Stmt> Body)> Branches = new();
    public List<Stmt>? Else;
}

internal sealed class SwitchExpr : Expr
{
    public Expr? Subject;
    public List<(Expr? Match, List<Stmt> Body)> Cases = new();   // Match null = varsayılan
}

internal abstract class Stmt : Node { }
internal sealed class ExprStmt : Stmt { public Expr E = null!; }
internal sealed class DeclStmt : Stmt { public string Name = ""; public bool IsVar; public Expr Value = null!; }
internal sealed class TupleDeclStmt : Stmt { public List<string> Names = new(); public Expr Value = null!; }
internal sealed class AssignStmt : Stmt { public string Name = ""; public string Op = ":="; public Expr Value = null!; }
internal sealed class ForStmt : Stmt { public string Var = ""; public Expr From = null!, To = null!; public Expr? By; public List<Stmt> Body = new(); }
internal sealed class WhileStmt : Stmt { public Expr Cond = null!; public List<Stmt> Body = new(); }
internal sealed class BreakStmt : Stmt { }
internal sealed class ContinueStmt : Stmt { }

internal sealed class FuncDef : Stmt
{
    public string Name = "";
    public List<(string Name, Expr? Default)> Params = new();
    public List<Stmt> Body = new();
}

// ===================================================================== Ayrıştırıcı (parser)

internal sealed class PineParser
{
    private readonly List<SourceLine> _lines;
    private int _li;
    private List<Token> _t = new();
    private int _p;
    private int _nextId = 1;
    public readonly Dictionary<string, FuncDef> Functions = new();

    private static readonly HashSet<string> TypeWords = new()
    {
        "int", "float", "bool", "color", "string", "series", "simple", "const", "line", "label", "box", "table", "linefill", "polyline"
    };

    private static readonly HashSet<string> Unsupported = new() { "import", "export", "method", "type", "enum" };

    public PineParser(string code) { _lines = PineLexer.Split(code); }

    public List<Stmt> ParseProgram()
    {
        _li = 0;
        var body = ParseBlock(0);
        if (_li < _lines.Count) throw new PineException("Beklenmeyen girinti.", _lines[_li].Line);
        return body;
    }

    private T Mk<T>(int line) where T : Node, new() => new() { Line = line, Id = _nextId++ };

    /// <summary>Verilen girinti seviyesindeki satırları okur; daha az girintili satırda durur.</summary>
    private List<Stmt> ParseBlock(int indent)
    {
        var list = new List<Stmt>();
        while (_li < _lines.Count)
        {
            var ln = _lines[_li];
            if (ln.Indent < indent) break;
            if (ln.Indent > indent) throw new PineException("Beklenmeyen girinti (fazla boşluk).", ln.Line);
            var st = ParseStatement(indent);
            if (st != null) list.Add(st);
        }
        return list;
    }

    private bool HasChildBlock(int indent) => _li < _lines.Count && _lines[_li].Indent > indent;

    private List<Stmt> ChildBlock(int indent, int line)
    {
        if (!HasChildBlock(indent)) throw new PineException("Bu satırın altında girintili bir blok bekleniyordu.", line);
        return ParseBlock(_lines[_li].Indent);
    }

    private void Begin(SourceLine ln) { _t = ln.Tokens; _p = 0; }
    private Token Peek(int k = 0) => _p + k < _t.Count ? _t[_p + k] : new Token(Tk.End, "", 0, false, _t.Count > 0 ? _t[^1].Line : 0);
    private Token Next() { var t = Peek(); _p++; return t; }
    private bool AtEnd => _p >= _t.Count;

    private void Expect(string s)
    {
        var t = Next();
        if (!t.Is(s)) throw new PineException($"'{s}' bekleniyordu, {t} bulundu.", t.Line);
    }

    private void ExpectEnd()
    {
        if (!AtEnd) throw new PineException($"Beklenmeyen ifade: {Peek()}", Peek().Line);
    }

    private Stmt? ParseStatement(int indent)
    {
        var ln = _lines[_li++];
        Begin(ln);
        var first = Peek();
        int line = ln.Line;

        if (first.Kind == Tk.Ident && Unsupported.Contains(first.Text))
            throw new PineException($"'{first.Text}' desteklenmiyor (kütüphane, tip ve metot tanımları bu sürümde yok).", line);

        if (first.Is("if"))
        {
            var e = ParseIfRest(indent, line);
            var s = Mk<ExprStmt>(line); s.E = e; return s;
        }
        if (first.Is("switch"))
        {
            var e = ParseSwitchRest(indent, line);
            var s = Mk<ExprStmt>(line); s.E = e; return s;
        }
        if (first.Is("else")) throw new PineException("'else' bir 'if' bloğunun hemen ardından gelmeli.", line);
        if (first.Is("for")) return ParseFor(indent, line);
        if (first.Is("while"))
        {
            Next();
            var w = Mk<WhileStmt>(line);
            w.Cond = ParseExpr();
            ExpectEnd();
            w.Body = ChildBlock(indent, line);
            return w;
        }
        if (first.Is("break")) { Next(); ExpectEnd(); return Mk<BreakStmt>(line); }
        if (first.Is("continue")) { Next(); ExpectEnd(); return Mk<ContinueStmt>(line); }

        // fonksiyon tanımı: ad(...) =>
        if (first.Kind == Tk.Ident && Peek(1).Is("(") && IsFuncDef())
            return ParseFuncDef(indent, line);

        // demet: [a, b] = ...
        if (first.Is("[") && IsTupleDecl())
        {
            Next();
            var td = Mk<TupleDeclStmt>(line);
            while (true)
            {
                var id = Next();
                if (id.Kind != Tk.Ident) throw new PineException("Demet içinde değişken adı bekleniyordu.", line);
                td.Names.Add(id.Text);
                if (Peek().Is(",")) { Next(); continue; }
                break;
            }
            Expect("]");
            Expect("=");
            td.Value = ParseRhs(indent, line);
            return td;
        }

        // bildirim: [var|varip] [tip...] ad = ifade
        int save = _p;
        bool isVar = false;
        if (Peek().Is("var") || Peek().Is("varip")) { Next(); isVar = true; }
        while (Peek().Kind == Tk.Ident && TypeWords.Contains(Peek().Text) && Peek(1).Kind == Tk.Ident) Next();
        if (Peek().Kind == Tk.Ident && (Peek().Text.StartsWith("array") || Peek().Text.StartsWith("matrix") || Peek().Text.StartsWith("map")) && Peek(1).Is("<"))
            throw new PineException("Diziler (array/matrix/map) desteklenmiyor.", line);
        if (Peek().Kind == Tk.Ident && Peek(1).Is("="))
        {
            var name = Next().Text;
            Next();
            var d = Mk<DeclStmt>(line);
            d.Name = name;
            d.IsVar = isVar;
            d.Value = ParseRhs(indent, line);
            return d;
        }
        if (isVar) throw new PineException("'var' sonrasında 'ad = değer' bekleniyordu.", line);
        _p = save;

        // atama: ad := ifade, ad += ifade
        if (Peek().Kind == Tk.Ident && Peek(1).Kind == Tk.Op && Peek(1).Text is ":=" or "+=" or "-=" or "*=" or "/=" or "%=")
        {
            var a = Mk<AssignStmt>(line);
            a.Name = Next().Text;
            a.Op = Next().Text;
            a.Value = ParseRhs(indent, line);
            return a;
        }

        var es = Mk<ExprStmt>(line);
        es.E = ParseExpr();
        ExpectEnd();
        return es;
    }

    /// <summary>Atamanın sağ tarafı: ifade ya da girintili blokla devam eden if/switch.</summary>
    private Expr ParseRhs(int indent, int line)
    {
        if (Peek().Is("if")) return ParseIfRest(indent, line);
        if (Peek().Is("switch")) return ParseSwitchRest(indent, line);
        if (Peek().Is("for") || Peek().Is("while")) throw new PineException("Döngünün değer olarak kullanılması desteklenmiyor.", line);
        var e = ParseExpr();
        ExpectEnd();
        return e;
    }

    private bool IsFuncDef()
    {
        int depth = 0;
        for (int k = _p + 1; k < _t.Count; k++)
        {
            if (_t[k].Is("(")) depth++;
            else if (_t[k].Is(")"))
            {
                depth--;
                if (depth == 0) return k + 1 < _t.Count && _t[k + 1].Is("=>");
            }
        }
        return false;
    }

    private bool IsTupleDecl()
    {
        int depth = 0;
        for (int k = _p; k < _t.Count; k++)
        {
            if (_t[k].Is("[")) depth++;
            else if (_t[k].Is("]"))
            {
                depth--;
                if (depth == 0) return k + 1 < _t.Count && _t[k + 1].Is("=");
            }
        }
        return false;
    }

    private Stmt ParseFuncDef(int indent, int line)
    {
        var f = Mk<FuncDef>(line);
        f.Name = Next().Text;
        Expect("(");
        if (!Peek().Is(")"))
        {
            while (true)
            {
                while (Peek().Kind == Tk.Ident && TypeWords.Contains(Peek().Text) && Peek(1).Kind == Tk.Ident) Next();
                var id = Next();
                if (id.Kind != Tk.Ident) throw new PineException("Fonksiyon parametresi bekleniyordu.", line);
                Expr? def = null;
                if (Peek().Is("=")) { Next(); def = ParseExpr(); }
                f.Params.Add((id.Text, def));
                if (Peek().Is(",")) { Next(); continue; }
                break;
            }
        }
        Expect(")");
        Expect("=>");
        if (AtEnd) f.Body = ChildBlock(indent, line);
        else
        {
            var s = Mk<ExprStmt>(line);
            s.E = ParseExpr();
            ExpectEnd();
            f.Body = new List<Stmt> { s };
        }
        if (Functions.ContainsKey(f.Name)) throw new PineException($"'{f.Name}' fonksiyonu iki kez tanımlanmış.", line);
        Functions[f.Name] = f;
        return f;
    }

    private Stmt ParseFor(int indent, int line)
    {
        Next();
        var f = Mk<ForStmt>(line);
        if (Peek().Is("[") || Peek(1).Is("in")) throw new PineException("'for ... in' döngüsü (dizi) desteklenmiyor; 'for i = a to b' kullanın.", line);
        while (Peek().Kind == Tk.Ident && TypeWords.Contains(Peek().Text) && Peek(1).Kind == Tk.Ident) Next();
        var id = Next();
        if (id.Kind != Tk.Ident) throw new PineException("Döngü değişkeni bekleniyordu.", line);
        f.Var = id.Text;
        Expect("=");
        f.From = ParseExpr();
        Expect("to");
        f.To = ParseExpr();
        if (Peek().Is("by")) { Next(); f.By = ParseExpr(); }
        ExpectEnd();
        f.Body = ChildBlock(indent, line);
        return f;
    }

    /// <summary>"if koşul" (sözcükler kalan kısım) ve girintili blok; ardından else if / else satırları.</summary>
    private IfExpr ParseIfRest(int indent, int line)
    {
        Expect("if");
        var ie = Mk<IfExpr>(line);
        var cond = ParseExpr();
        ExpectEnd();
        ie.Branches.Add((cond, ChildBlock(indent, line)));

        while (_li < _lines.Count && _lines[_li].Indent == indent && _lines[_li].Tokens[0].Is("else"))
        {
            var ln = _lines[_li++];
            Begin(ln);
            Next();
            if (Peek().Is("if"))
            {
                Next();
                var c = ParseExpr();
                ExpectEnd();
                ie.Branches.Add((c, ChildBlock(indent, ln.Line)));
                continue;
            }
            ExpectEnd();
            ie.Else = ChildBlock(indent, ln.Line);
            break;
        }
        return ie;
    }

    private SwitchExpr ParseSwitchRest(int indent, int line)
    {
        Expect("switch");
        var sw = Mk<SwitchExpr>(line);
        if (!AtEnd) sw.Subject = ParseExpr();
        ExpectEnd();
        if (!HasChildBlock(indent)) throw new PineException("switch altında durumlar bekleniyordu.", line);
        int ci = _lines[_li].Indent;
        while (_li < _lines.Count && _lines[_li].Indent == ci)
        {
            var ln = _lines[_li++];
            Begin(ln);
            Expr? match = null;
            if (!Peek().Is("=>")) match = ParseExpr();
            Expect("=>");
            List<Stmt> body;
            if (AtEnd) body = ChildBlock(ci, ln.Line);
            else
            {
                var s = Mk<ExprStmt>(ln.Line);
                s.E = ParseExpr();
                ExpectEnd();
                body = new List<Stmt> { s };
            }
            sw.Cases.Add((match, body));
        }
        return sw;
    }

    // ---------------------------------------------------------------- ifadeler

    public Expr ParseExpr() => ParseTernary();

    private Expr ParseTernary()
    {
        var c = ParseOr();
        if (!Peek().Is("?")) return c;
        var t = Mk<TernaryExpr>(Next().Line);
        t.Cond = c;
        t.Then = ParseTernary();
        Expect(":");
        t.Else = ParseTernary();
        return t;
    }

    private Expr ParseOr()
    {
        var l = ParseAnd();
        while (Peek().Is("or")) { var b = Mk<BinaryExpr>(Next().Line); b.Op = "or"; b.Left = l; b.Right = ParseAnd(); l = b; }
        return l;
    }

    private Expr ParseAnd()
    {
        var l = ParseEq();
        while (Peek().Is("and")) { var b = Mk<BinaryExpr>(Next().Line); b.Op = "and"; b.Left = l; b.Right = ParseEq(); l = b; }
        return l;
    }

    private Expr ParseEq()
    {
        var l = ParseRel();
        while (Peek().Kind == Tk.Op && Peek().Text is "==" or "!=")
        { var t = Next(); var b = Mk<BinaryExpr>(t.Line); b.Op = t.Text; b.Left = l; b.Right = ParseRel(); l = b; }
        return l;
    }

    private Expr ParseRel()
    {
        var l = ParseAdd();
        while (Peek().Kind == Tk.Op && Peek().Text is "<" or ">" or "<=" or ">=")
        { var t = Next(); var b = Mk<BinaryExpr>(t.Line); b.Op = t.Text; b.Left = l; b.Right = ParseAdd(); l = b; }
        return l;
    }

    private Expr ParseAdd()
    {
        var l = ParseMul();
        while (Peek().Kind == Tk.Op && Peek().Text is "+" or "-")
        { var t = Next(); var b = Mk<BinaryExpr>(t.Line); b.Op = t.Text; b.Left = l; b.Right = ParseMul(); l = b; }
        return l;
    }

    private Expr ParseMul()
    {
        var l = ParseUnary();
        while (Peek().Kind == Tk.Op && Peek().Text is "*" or "/" or "%")
        { var t = Next(); var b = Mk<BinaryExpr>(t.Line); b.Op = t.Text; b.Left = l; b.Right = ParseUnary(); l = b; }
        return l;
    }

    private Expr ParseUnary()
    {
        if (Peek().Is("not") || Peek().Is("-") || Peek().Is("+"))
        {
            var t = Next();
            var u = Mk<UnaryExpr>(t.Line);
            u.Op = t.Text;
            u.Operand = ParseUnary();
            return u;
        }
        return ParsePostfix();
    }

    private Expr ParsePostfix()
    {
        var e = ParsePrimary();
        while (Peek().Is("["))
        {
            var t = Next();
            var ix = Mk<IndexExpr>(t.Line);
            ix.Target = e;
            ix.Index = ParseExpr();
            Expect("]");
            e = ix;
        }
        return e;
    }

    private Expr ParsePrimary()
    {
        var t = Next();
        switch (t.Kind)
        {
            case Tk.Num: { var n = Mk<NumExpr>(t.Line); n.Value = t.Value; n.IsInt = t.IsInt; return n; }
            case Tk.Str: { var s = Mk<StrExpr>(t.Line); s.Value = t.Text; return s; }
            case Tk.Color: { var c = Mk<ColorExpr>(t.Line); c.Hex = t.Text; return c; }
            case Tk.End: throw new PineException("İfade eksik.", t.Line);
        }

        if (t.Is("("))
        {
            var e = ParseExpr();
            Expect(")");
            return e;
        }
        if (t.Is("["))
        {
            var tu = Mk<TupleExpr>(t.Line);
            if (!Peek().Is("]"))
            {
                while (true)
                {
                    tu.Items.Add(ParseExpr());
                    if (Peek().Is(",")) { Next(); continue; }
                    break;
                }
            }
            Expect("]");
            return tu;
        }
        if (t.Kind != Tk.Ident) throw new PineException($"Beklenmeyen {t}.", t.Line);

        if (t.Text == "true" || t.Text == "false") { var b = Mk<BoolExpr>(t.Line); b.Value = t.Text == "true"; return b; }
        if (t.Text == "na" && !Peek().Is("(")) return Mk<NaExpr>(t.Line);
        if (t.Text is "if" or "switch" or "for" or "while")
            throw new PineException($"'{t.Text}' burada kullanılamaz; ayrı bir satırda yazın.", t.Line);

        if (Peek().Is("("))
        {
            Next();
            var call = Mk<CallExpr>(t.Line);
            call.Name = t.Text;
            if (!Peek().Is(")"))
            {
                while (true)
                {
                    if (Peek().Kind == Tk.Ident && Peek(1).Is("="))
                    {
                        string name = Next().Text;
                        Next();
                        call.Named.Add((name, ParseExpr()));
                    }
                    else
                    {
                        if (call.Named.Count > 0) throw new PineException("Adlı parametrelerden sonra sıralı parametre yazılamaz.", t.Line);
                        call.Args.Add(ParseExpr());
                    }
                    if (Peek().Is(",")) { Next(); continue; }
                    break;
                }
            }
            Expect(")");
            if (Peek().Is("."))
                throw new PineException("Metot çağrıları (ör. x.method()) desteklenmiyor.", t.Line);
            return call;
        }

        if (t.Text.StartsWith("array.") || t.Text.StartsWith("matrix.") || t.Text.StartsWith("map."))
            throw new PineException("Diziler (array/matrix/map) desteklenmiyor.", t.Line);
        var id = Mk<IdentExpr>(t.Line);
        id.Name = t.Text;
        return id;
    }
}
