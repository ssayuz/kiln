namespace Kiln;

class Checker
{
    readonly Dictionary<string, FnDecl> fns = new();
    readonly List<Dictionary<string, Local>> scopes = new();
    FnDecl cur;
    int slots;
    int loopDepth;

    static CompileError Err(Node n, string msg) => new(n.Line, n.Col, msg);

    public static string Name(Ty t) => t.ToString().ToLowerInvariant();

    public FnDecl Check(List<FnDecl> program)
    {
        foreach (var f in program)
            if (!fns.TryAdd(f.Name, f)) throw Err(f, $"function '{f.Name}' is defined twice");
        if (!fns.TryGetValue("main", out var main))
            throw new CompileError(1, 1, "no '@ main' function found");
        if (main.Params.Count != 0) throw Err(main, "'main' takes no parameters");
        if (main.Ret is not (Ty.Void or Ty.Int)) throw Err(main, "'main' must return nothing or int (the exit code)");

        foreach (var f in program) CheckFn(f);
        return main;
    }

    void CheckFn(FnDecl f)
    {
        cur = f;
        slots = 0;
        scopes.Clear();
        scopes.Add(new());
        for (int i = 0; i < f.Params.Count; i++)
        {
            var p = f.Params[i];
            var sym = new Local { Name = p.Name, Type = p.Type, Mutable = false, Disp = 16 + 8 * i, Index = i };
            if (!scopes[0].TryAdd(p.Name, sym)) throw new CompileError(p.Line, p.Col, $"parameter '{p.Name}' is declared twice");
            f.ParamSyms.Add(sym);
        }
        CheckBlock(f.Body);
        if (f.Ret != Ty.Void && !AlwaysReturns(f.Body))
            throw Err(f, $"'{f.Name}' must return {Name(f.Ret)} on every path (add '<- value' at the end)");
        f.LocalCount = slots;
    }

    static bool AlwaysReturns(Stmt s) => s switch
    {
        ReturnStmt => true,
        Block b => b.Stmts.Count > 0 && AlwaysReturns(b.Stmts[^1]),
        IfStmt i => i.Else != null && AlwaysReturns(i.Then) && AlwaysReturns(i.Else),
        LoopStmt l => (l.Cond == null || l.Cond is BoolLit { V: true }) && !HasStop(l.Body),
        TimeStmt t => AlwaysReturns(t.Body),
        _ => false,
    };

    static bool HasStop(Stmt s) => s switch
    {
        StopStmt => true,
        Block b => b.Stmts.Any(HasStop),
        IfStmt i => HasStop(i.Then) || (i.Else != null && HasStop(i.Else)),
        TimeStmt t => HasStop(t.Body),
        _ => false, // a stop inside a nested loop belongs to that loop
    };

    Local Declare(Node at, string name, Ty type, bool mutable)
    {
        if (Find(name) is Local old && !name.StartsWith(' '))
            throw Err(at, old.Mutable
                ? $"'{name}' already exists; to change it write '{name} = ...' without '~'"
                : $"'{name}' already exists as a constant in this function");
        var sym = new Local { Name = name, Type = type, Mutable = mutable, Disp = -8 * (++slots), Index = cur.Params.Count + slots - 1 };
        scopes[^1][name] = sym;
        return sym;
    }

    Local Hidden(Ty type) => new() { Name = " tmp", Type = type, Mutable = true, Disp = -8 * (++slots), Index = cur.Params.Count + slots - 1 };

    Local Find(string name)
    {
        for (int i = scopes.Count - 1; i >= 0; i--)
            if (scopes[i].TryGetValue(name, out var s)) return s;
        return null;
    }

    Local Lookup(Node at, string name) => Find(name) ?? throw Err(at, $"unknown variable '{name}'");

    void CheckBlock(Block b)
    {
        scopes.Add(new());
        foreach (var s in b.Stmts) CheckStmt(s);
        scopes.RemoveAt(scopes.Count - 1);
    }

    void Expect(Expr e, Ty want, string what)
    {
        var got = CheckExpr(e);
        if (got != want) throw Err(e, $"{what} must be {Name(want)}, but this is {Name(got)}");
    }

    Ty Value(Expr e)
    {
        var t = CheckExpr(e);
        if (t == Ty.Void) throw Err(e, "this expression has no value");
        return t;
    }

    void CheckStmt(Stmt s)
    {
        switch (s)
        {
            case DeclStmt d:
                d.Sym = Declare(d, d.Name, Value(d.Init), d.Mutable);
                break;
            case AssignStmt a:
            {
                var sym = Find(a.Name);
                if (sym == null && a.Op == T.Assign)
                {
                    a.Declares = true;
                    a.Sym = Declare(a, a.Name, Value(a.Value), mutable: false);
                    break;
                }
                if (sym == null) throw Err(a, $"unknown variable '{a.Name}'");
                if (!sym.Mutable) throw Err(a, $"'{a.Name}' is a constant; declare it with '{a.Name} ~ ...' to make it changeable");
                if (a.Op != T.Assign && sym.Type != Ty.Int) throw Err(a, $"'{a.Name}' is {Name(sym.Type)}; '{a.Op}' needs int");
                a.Sym = sym;
                Expect(a.Value, sym.Type, $"value assigned to '{a.Name}'");
                break;
            }
            case IfStmt i:
                Expect(i.Cond, Ty.Bool, "condition before '?'");
                CheckBlock(i.Then);
                if (i.Else != null) CheckBlock(i.Else);
                break;
            case LoopStmt l:
                if (l.Cond != null) Expect(l.Cond, Ty.Bool, "loop condition");
                loopDepth++;
                CheckBlock(l.Body);
                loopDepth--;
                break;
            case RangeLoop r:
                Expect(r.From, Ty.Int, "range start");
                Expect(r.To, Ty.Int, "range end");
                scopes.Add(new());
                r.EndSym = Hidden(Ty.Int);
                r.Sym = Declare(r, r.Var, Ty.Int, false);
                loopDepth++;
                CheckBlock(r.Body);
                loopDepth--;
                scopes.RemoveAt(scopes.Count - 1);
                break;
            case ReturnStmt r:
                if (r.Value == null)
                {
                    if (cur.Ret != Ty.Void) throw Err(r, $"'{cur.Name}' must return a {Name(cur.Ret)}");
                }
                else
                {
                    if (cur.Ret == Ty.Void) throw Err(r, $"'{cur.Name}' has no return type; write '@ {cur.Name}(...) int {{' to return a value");
                    Expect(r.Value, cur.Ret, "return value");
                }
                break;
            case StopStmt:
                if (loopDepth == 0) throw Err(s, "'stop' outside of a loop");
                break;
            case NextStmt:
                if (loopDepth == 0) throw Err(s, "'next' outside of a loop");
                break;
            case OutStmt o:
                foreach (var v in o.Values) Value(v);
                break;
            case CheckStmt c:
                Expect(c.Cond, Ty.Bool, "'!!' condition");
                break;
            case TimeStmt t:
                t.Start = Hidden(Ty.Int);
                CheckBlock(t.Body);
                break;
            case ExprStmt e:
                CheckExpr(e.E);
                break;
            case Block b:
                CheckBlock(b);
                break;
        }
    }

    Ty CheckExpr(Expr e)
    {
        e.Type = e switch
        {
            IntLit => Ty.Int,
            BoolLit => Ty.Bool,
            StrLit => Ty.Str,
            VarRef v => (v.Sym = Lookup(v, v.Name)).Type,
            Unary u => CheckUnary(u),
            Binary b => CheckBinary(b),
            Ternary t => CheckTernary(t),
            Call c => CheckCall(c),
            _ => throw Err(e, "unknown expression"),
        };
        return e.Type;
    }

    Ty CheckTernary(Ternary t)
    {
        Expect(t.C, Ty.Bool, "condition before '?'");
        var a = Value(t.A);
        var b = Value(t.B);
        if (a != b) throw Err(t, $"both sides of ':' must have the same type ({Name(a)} vs {Name(b)})");
        return a;
    }

    Ty CheckUnary(Unary u)
    {
        if (u.Op == T.Minus) { Expect(u.E, Ty.Int, "operand of '-'"); return Ty.Int; }
        Expect(u.E, Ty.Bool, "operand of 'not'");
        return Ty.Bool;
    }

    static string OpText(T op) => op switch
    {
        T.Plus => "+", T.Minus => "-", T.Star => "*", T.Slash => "/", T.Percent => "%",
        T.EqEq => "==", T.NotEq => "!=", T.Lt => "<", T.Le => "<=", T.Gt => ">", T.Ge => ">=",
        T.And => "and", T.Or => "or", _ => "?",
    };

    Ty CheckBinary(Binary b)
    {
        string op = OpText(b.Op);
        switch (b.Op)
        {
            case T.And or T.Or:
                Expect(b.L, Ty.Bool, $"left side of '{op}'");
                Expect(b.R, Ty.Bool, $"right side of '{op}'");
                return Ty.Bool;
            case T.EqEq or T.NotEq:
            {
                var l = Value(b.L);
                var r = Value(b.R);
                if (l != r) throw Err(b, $"cannot compare {Name(l)} with {Name(r)}");
                if (l == Ty.Str) throw Err(b, $"'{op}' on strings is not supported yet");
                return Ty.Bool;
            }
            case T.Lt or T.Le or T.Gt or T.Ge:
                Expect(b.L, Ty.Int, $"left side of '{op}'");
                Expect(b.R, Ty.Int, $"right side of '{op}'");
                return Ty.Bool;
            default:
                Expect(b.L, Ty.Int, $"left side of '{op}'");
                Expect(b.R, Ty.Int, $"right side of '{op}'");
                return Ty.Int;
        }
    }

    Ty CheckCall(Call c)
    {
        if (!fns.TryGetValue(c.Name, out var f)) throw Err(c, $"unknown function '{c.Name}'");
        if (c.Args.Count != f.Params.Count)
            throw Err(c, $"'{f.Name}' takes {f.Params.Count} argument(s), but {c.Args.Count} were given");
        for (int i = 0; i < c.Args.Count; i++)
            Expect(c.Args[i], f.Params[i].Type, $"argument '{f.Params[i].Name}' of '{f.Name}'");
        c.Target = f;
        return f.Ret;
    }
}
