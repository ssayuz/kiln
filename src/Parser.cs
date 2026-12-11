namespace Kiln;

enum Ty { Int, Bool, Str, Void }

abstract class Node { public int Line, Col; }

abstract class Expr : Node { public Ty Type; }
class IntLit : Expr { public long V; }
class BoolLit : Expr { public bool V; }
class StrLit : Expr { public string V; }
class VarRef : Expr { public string Name; public Local Sym; }
class Binary : Expr { public T Op; public Expr L, R; }
class Unary : Expr { public T Op; public Expr E; }
class Ternary : Expr { public Expr C, A, B; }
class Call : Expr { public string Name; public List<Expr> Args = new(); public FnDecl Target; }

abstract class Stmt : Node { }
class Block : Stmt { public List<Stmt> Stmts = new(); }
/// `x ~ e` declares a mutable variable.
class DeclStmt : Stmt { public string Name; public bool Mutable; public Expr Init; public Local Sym; }
/// `x = e` declares a constant, or assigns if x is an existing `~` variable. Also `x += e` etc.
class AssignStmt : Stmt { public string Name; public T Op; public Expr Value; public Local Sym; public bool Declares; }
class IfStmt : Stmt { public Expr Cond; public Block Then; public Block Else; }
class LoopStmt : Stmt { public Expr Cond; public Block Body; }                     // Cond null = forever
class RangeLoop : Stmt { public string Var; public Expr From, To; public Block Body; public Local Sym, EndSym; }
class ReturnStmt : Stmt { public Expr Value; }
class StopStmt : Stmt { }
class NextStmt : Stmt { }
class OutStmt : Stmt { public List<Expr> Values = new(); }
class CheckStmt : Stmt { public Expr Cond; public string Message; }
class TimeStmt : Stmt { public string Label; public Block Body; public Local Start; }
class ExprStmt : Stmt { public Expr E; }

class Param { public string Name; public Ty Type; public int Line, Col; }
class FnDecl : Node
{
    public string Name;
    public List<Param> Params = new();
    public Ty Ret;
    public Block Body;
    public List<Local> ParamSyms = new();
    public int LocalCount;
}

class Local
{
    public string Name;
    public Ty Type;
    public bool Mutable;
    public int Disp; // offset from rbp
    public int Index; // slot for the compile-time interpreter
}

class Parser
{
    readonly List<Token> t;
    int p;

    public Parser(List<Token> tokens) { t = tokens; }

    Token Peek => t[p];
    bool At(T k) => t[p].Kind == k;
    Token Next() => t[p++];
    bool Accept(T k) { if (At(k)) { p++; return true; } return false; }

    static CompileError Err(Token tk, string msg) => new(tk.Line, tk.Col, msg);

    static string Show(Token tk) => tk.Kind switch
    {
        T.Newline => "end of line",
        T.Eof => "end of file",
        T.Str => "a string",
        _ => $"'{tk.Text}'",
    };

    Token Expect(T k, string what)
    {
        if (!At(k)) throw Err(Peek, $"expected {what}, found {Show(Peek)}");
        return Next();
    }

    void SkipNl() { while (At(T.Newline) || At(T.Semi)) p++; }

    bool AtEndOfStmt => At(T.Newline) || At(T.Semi) || At(T.RBrace) || At(T.Colon) || At(T.Eof);

    static N Pos<N>(N n, Token tk) where N : Node { n.Line = tk.Line; n.Col = tk.Col; return n; }

    public List<FnDecl> ParseProgram()
    {
        var fns = new List<FnDecl>();
        SkipNl();
        while (!At(T.Eof))
        {
            if (!At(T.At)) throw Err(Peek, $"expected '@' to start a function, found {Show(Peek)}");
            fns.Add(ParseFn());
            SkipNl();
        }
        return fns;
    }

    // @ name(a int, b int) int { ... }      parens optional when there are no parameters
    FnDecl ParseFn()
    {
        Expect(T.At, "'@'");
        var name = Expect(T.Ident, "function name");
        var fn = Pos(new FnDecl { Name = name.Text }, name);
        if (Accept(T.LParen))
        {
            if (!At(T.RParen))
            {
                do
                {
                    var pn = Expect(T.Ident, "parameter name");
                    fn.Params.Add(new Param { Name = pn.Text, Type = ParseType(), Line = pn.Line, Col = pn.Col });
                } while (Accept(T.Comma));
            }
            Expect(T.RParen, "')'");
        }
        fn.Ret = At(T.Ident) ? ParseType() : Ty.Void;
        fn.Body = ParseBlock();
        return fn;
    }

    Ty ParseType()
    {
        var tk = Expect(T.Ident, "a type");
        return tk.Text switch
        {
            "int" => Ty.Int,
            "bool" => Ty.Bool,
            "str" => Ty.Str,
            _ => throw Err(tk, $"unknown type '{tk.Text}' (known: int, bool, str)"),
        };
    }

    Block ParseBlock()
    {
        var lb = Expect(T.LBrace, "'{'");
        var b = Pos(new Block(), lb);
        while (true)
        {
            SkipNl();
            if (Accept(T.RBrace)) break;
            if (At(T.Eof)) throw Err(lb, "this '{' is never closed");
            b.Stmts.Add(ParseStmt());
            if (!At(T.Newline) && !At(T.Semi) && !At(T.RBrace))
                throw Err(Peek, $"expected end of statement, found {Show(Peek)}");
        }
        return b;
    }

    // A block, or a single statement wrapped in a block (for `cond ? stmt`).
    Block ParseBody()
    {
        if (At(T.LBrace)) return ParseBlock();
        var tk = Peek;
        var b = Pos(new Block(), tk);
        b.Stmts.Add(ParseStmt());
        return b;
    }

    Stmt ParseStmt()
    {
        var tk = Peek;
        switch (tk.Kind)
        {
            case T.Arrow:
            {
                p++;
                return Pos(new ReturnStmt { Value = AtEndOfStmt ? null : ParseExpr() }, tk);
            }
            case T.Out:
            {
                p++;
                var o = Pos(new OutStmt(), tk);
                if (!AtEndOfStmt)
                    do o.Values.Add(ParseExpr()); while (Accept(T.Comma));
                return o;
            }
            case T.Check:
            {
                p++;
                var c = Pos(new CheckStmt { Cond = ParseExpr() }, tk);
                if (Accept(T.Comma)) c.Message = Expect(T.Str, "a message string").Text;
                return c;
            }
            case T.Loop:
                return ParseLoop();
            case T.Stop: p++; return Pos(new StopStmt(), tk);
            case T.Next: p++; return Pos(new NextStmt(), tk);
            case T.Time:
            {
                p++;
                string label = At(T.Str) ? Next().Text : $"time (line {tk.Line})";
                return Pos(new TimeStmt { Label = label, Body = ParseBlock() }, tk);
            }
            case T.LBrace:
                return ParseBlock();
        }
        if (tk.Kind == T.Ident)
        {
            var k = t[p + 1].Kind;
            if (k == T.Tilde)
            {
                p += 2;
                return Pos(new DeclStmt { Name = tk.Text, Mutable = true, Init = ParseExpr() }, tk);
            }
            if (k is T.Assign or T.PlusEq or T.MinusEq or T.StarEq or T.SlashEq or T.PercentEq)
            {
                p += 2;
                return Pos(new AssignStmt { Name = tk.Text, Op = k, Value = ParseExpr() }, tk);
            }
        }

        var e = ParseExpr(allowTernary: false);
        if (Accept(T.Question))
        {
            var s = Pos(new IfStmt { Cond = e, Then = ParseBody() }, tk);
            int save = p;
            SkipNl();
            if (Accept(T.Colon)) s.Else = ParseBody();
            else p = save;
            return s;
        }
        return Pos(new ExprStmt { E = e }, tk);
    }

    // loop { }   loop cond { }   loop i a..b { }
    Stmt ParseLoop()
    {
        var kw = Expect(T.Loop, "'loop'");
        if (At(T.LBrace)) return Pos(new LoopStmt { Body = ParseBlock() }, kw);
        if (At(T.Ident) && t[p + 1].Kind is T.Int or T.Ident)
        {
            var v = Next();
            var from = ParseExpr();
            Expect(T.DotDot, "'..' in a range loop");
            var to = ParseExpr();
            return Pos(new RangeLoop { Var = v.Text, From = from, To = to, Body = ParseBlock() }, v);
        }
        var cond = ParseExpr();
        return Pos(new LoopStmt { Cond = cond, Body = ParseBlock() }, kw);
    }

    // ---- expressions, lowest precedence first ----

    Expr ParseExpr(bool allowTernary = true)
    {
        var c = ParseOr();
        if (allowTernary && At(T.Question))
        {
            var q = Next();
            var a = ParseExpr();
            Expect(T.Colon, "':' in a ? b : c");
            var b = ParseExpr();
            return Pos(new Ternary { C = c, A = a, B = b }, q);
        }
        return c;
    }

    Expr ParseOr()
    {
        var l = ParseAnd();
        while (At(T.Or)) { var op = Next(); l = Pos(new Binary { Op = T.Or, L = l, R = ParseAnd() }, op); }
        return l;
    }

    Expr ParseAnd()
    {
        var l = ParseCmp();
        while (At(T.And)) { var op = Next(); l = Pos(new Binary { Op = T.And, L = l, R = ParseCmp() }, op); }
        return l;
    }

    static bool IsCmp(T k) => k is T.EqEq or T.NotEq or T.Lt or T.Le or T.Gt or T.Ge;

    Expr ParseCmp()
    {
        var l = ParseAdd();
        if (IsCmp(Peek.Kind))
        {
            var op = Next();
            l = Pos(new Binary { Op = op.Kind, L = l, R = ParseAdd() }, op);
            if (IsCmp(Peek.Kind)) throw Err(Peek, "comparisons cannot be chained; use 'and'");
        }
        return l;
    }

    Expr ParseAdd()
    {
        var l = ParseMul();
        while (Peek.Kind is T.Plus or T.Minus) { var op = Next(); l = Pos(new Binary { Op = op.Kind, L = l, R = ParseMul() }, op); }
        return l;
    }

    Expr ParseMul()
    {
        var l = ParseUnary();
        while (Peek.Kind is T.Star or T.Slash or T.Percent) { var op = Next(); l = Pos(new Binary { Op = op.Kind, L = l, R = ParseUnary() }, op); }
        return l;
    }

    Expr ParseUnary()
    {
        if (Peek.Kind is T.Minus or T.Not)
        {
            var op = Next();
            var e = ParseUnary();
            if (op.Kind == T.Minus && e is IntLit lit) { lit.V = -lit.V; return lit; }
            return Pos(new Unary { Op = op.Kind, E = e }, op);
        }
        return ParsePrimary();
    }

    Expr ParsePrimary()
    {
        var tk = Next();
        switch (tk.Kind)
        {
            case T.Int: return Pos(new IntLit { V = tk.Value }, tk);
            case T.True: return Pos(new BoolLit { V = true }, tk);
            case T.False: return Pos(new BoolLit { V = false }, tk);
            case T.Str: return Pos(new StrLit { V = tk.Text }, tk);
            case T.LParen:
            {
                var e = ParseExpr();
                Expect(T.RParen, "')'");
                return e;
            }
            case T.Ident:
                if (Accept(T.LParen))
                {
                    var c = Pos(new Call { Name = tk.Text }, tk);
                    if (!At(T.RParen))
                        do c.Args.Add(ParseExpr()); while (Accept(T.Comma));
                    Expect(T.RParen, "')'");
                    return c;
                }
                return Pos(new VarRef { Name = tk.Text }, tk);
        }
        throw Err(tk, $"expected an expression, found {Show(tk)}");
    }
}
