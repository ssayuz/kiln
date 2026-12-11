namespace Kiln;

/// Compile-time evaluation: constant arithmetic is folded, constants are propagated, and calls whose
/// arguments are all constant are run inside the compiler. If the call finishes without side effects
/// (no >>, time, failing !!) within a step budget, the call is replaced by its result.
class Folder
{
    const long StepBudget = 400_000;
    const int MaxDepth = 2_000;

    public int FoldedCalls;
    readonly Dictionary<Local, Expr> constants = new();
    const long TotalBudget = 4_000_000; // across the whole program, keeps compiles fast
    long steps, totalSteps;
    int depth;
    readonly Dictionary<string, long?> memo = new(); // call key -> result (null = not foldable)

    sealed class Abort : Exception { }

    public void Fold(List<FnDecl> program)
    {
        foreach (var f in program) FoldBlock(f.Body);
    }

    // ---------------- tree rewriting ----------------

    void FoldBlock(Block b)
    {
        foreach (var s in b.Stmts) FoldStmt(s);
    }

    void FoldStmt(Stmt s)
    {
        switch (s)
        {
            case DeclStmt d: d.Init = F(d.Init); break;
            case AssignStmt a:
                a.Value = F(a.Value);
                if (a.Declares && a.Value is IntLit or BoolLit) constants[a.Sym] = a.Value;
                break;
            case IfStmt i: i.Cond = F(i.Cond); FoldBlock(i.Then); if (i.Else != null) FoldBlock(i.Else); break;
            case LoopStmt l: if (l.Cond != null) l.Cond = F(l.Cond); FoldBlock(l.Body); break;
            case RangeLoop r: r.From = F(r.From); r.To = F(r.To); FoldBlock(r.Body); break;
            case ReturnStmt r: if (r.Value != null) r.Value = F(r.Value); break;
            case OutStmt o: for (int i = 0; i < o.Values.Count; i++) o.Values[i] = F(o.Values[i]); break;
            case CheckStmt c: c.Cond = F(c.Cond); break;
            case TimeStmt t: FoldBlock(t.Body); break;
            case ExprStmt e: e.E = F(e.E); break;
            case Block b: FoldBlock(b); break;
        }
    }

    static Expr Lit(Expr at, long v, Ty t) => t == Ty.Bool
        ? new BoolLit { V = v != 0, Type = Ty.Bool, Line = at.Line, Col = at.Col }
        : new IntLit { V = v, Type = Ty.Int, Line = at.Line, Col = at.Col };

    static bool IsConst(Expr e) => e is IntLit or BoolLit;
    static long Val(Expr e) => e is IntLit i ? i.V : ((BoolLit)e).V ? 1 : 0;

    Expr F(Expr e)
    {
        switch (e)
        {
            case VarRef v when constants.TryGetValue(v.Sym, out var c):
                return Lit(v, Val(c), c.Type);
            case Unary u:
                u.E = F(u.E);
                if (IsConst(u.E)) return Lit(u, u.Op == T.Minus ? -Val(u.E) : Val(u.E) ^ 1, u.Type);
                return u;
            case Binary b:
                b.L = F(b.L);
                b.R = F(b.R);
                if (IsConst(b.L) && IsConst(b.R) && TryBin(b.Op, Val(b.L), Val(b.R), out long r)) return Lit(b, r, b.Type);
                if (b.Op == T.And && IsConst(b.L)) return Val(b.L) != 0 ? b.R : b.L;
                if (b.Op == T.Or && IsConst(b.L)) return Val(b.L) != 0 ? b.L : b.R;
                return b;
            case Ternary t:
                t.C = F(t.C); t.A = F(t.A); t.B = F(t.B);
                if (IsConst(t.C)) return Val(t.C) != 0 ? t.A : t.B;
                return t;
            case Call c:
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = F(c.Args[i]);
                if (c.Type != Ty.Void && c.Type != Ty.Str && c.Args.All(IsConst) && totalSteps < TotalBudget)
                {
                    var args = c.Args.Select(Val).ToArray();
                    string key = c.Name + "(" + string.Join(",", args) + ")";
                    if (!memo.TryGetValue(key, out var res))
                    {
                        steps = 0; depth = 0;
                        try { res = Invoke(c.Target, args); }
                        catch (Abort) { res = null; }
                        totalSteps += steps;
                        memo[key] = res;
                    }
                    if (res is long v) { FoldedCalls++; return Lit(c, v, c.Type); }
                }
                return c;
        }
        return e;
    }

    static bool TryBin(T op, long a, long b, out long r)
    {
        r = 0;
        switch (op)
        {
            case T.Plus: r = a + b; return true;
            case T.Minus: r = a - b; return true;
            case T.Star: r = a * b; return true;
            case T.Slash: if (b == 0 || (a == long.MinValue && b == -1)) return false; r = a / b; return true;
            case T.Percent: if (b == 0 || (a == long.MinValue && b == -1)) return false; r = a % b; return true;
            case T.EqEq: r = a == b ? 1 : 0; return true;
            case T.NotEq: r = a != b ? 1 : 0; return true;
            case T.Lt: r = a < b ? 1 : 0; return true;
            case T.Le: r = a <= b ? 1 : 0; return true;
            case T.Gt: r = a > b ? 1 : 0; return true;
            case T.Ge: r = a >= b ? 1 : 0; return true;
            case T.And: r = a & b; return true;
            case T.Or: r = a | b; return true;
        }
        return false;
    }

    // ---------------- interpreter ----------------

    enum Flow { Normal, Stop, Next, Return }

    sealed class Frame
    {
        public long[] Vars;
        public long Ret;
    }

    long Invoke(FnDecl f, long[] args)
    {
        if (++depth > MaxDepth) throw new Abort();
        var fr = new Frame { Vars = new long[f.Params.Count + f.LocalCount] };
        args.CopyTo(fr.Vars, 0);
        Exec(f.Body, fr);
        depth--;
        return fr.Ret;
    }

    Flow Exec(Stmt s, Frame fr)
    {
        if (++steps > StepBudget) throw new Abort();
        switch (s)
        {
            case Block b:
                foreach (var x in b.Stmts)
                {
                    var fl = Exec(x, fr);
                    if (fl != Flow.Normal) return fl;
                }
                return Flow.Normal;
            case DeclStmt d: fr.Vars[d.Sym.Index] = Eval(d.Init, fr); return Flow.Normal;
            case AssignStmt a:
            {
                long v = Eval(a.Value, fr);
                if (a.Op != T.Assign)
                {
                    long old = fr.Vars[a.Sym.Index];
                    var op = a.Op switch { T.PlusEq => T.Plus, T.MinusEq => T.Minus, T.StarEq => T.Star, T.SlashEq => T.Slash, _ => T.Percent };
                    if (!TryBin(op, old, v, out v)) throw new Abort();
                }
                fr.Vars[a.Sym.Index] = v;
                return Flow.Normal;
            }
            case IfStmt i:
                if (Eval(i.Cond, fr) != 0) return Exec(i.Then, fr);
                return i.Else != null ? Exec(i.Else, fr) : Flow.Normal;
            case LoopStmt l:
                while (l.Cond == null || Eval(l.Cond, fr) != 0)
                {
                    var fl = Exec(l.Body, fr);
                    if (fl == Flow.Stop) break;
                    if (fl == Flow.Return) return fl;
                }
                return Flow.Normal;
            case RangeLoop r:
            {
                long end = Eval(r.To, fr);
                for (long i = Eval(r.From, fr); i < end; i++)
                {
                    fr.Vars[r.Sym.Index] = i;
                    var fl = Exec(r.Body, fr);
                    if (fl == Flow.Stop) break;
                    if (fl == Flow.Return) return fl;
                }
                return Flow.Normal;
            }
            case ReturnStmt r:
                if (r.Value != null) fr.Ret = Eval(r.Value, fr);
                return Flow.Return;
            case StopStmt: return Flow.Stop;
            case NextStmt: return Flow.Next;
            case CheckStmt c:
                if (Eval(c.Cond, fr) == 0) throw new Abort();
                return Flow.Normal;
            case ExprStmt e: Eval(e.E, fr); return Flow.Normal;
        }
        throw new Abort(); // >>, time: side effects, leave it for runtime
    }

    long Eval(Expr e, Frame fr)
    {
        if (++steps > StepBudget) throw new Abort();
        switch (e)
        {
            case IntLit i: return i.V;
            case BoolLit b: return b.V ? 1 : 0;
            case VarRef v: return fr.Vars[v.Sym.Index];
            case Unary u: return u.Op == T.Minus ? -Eval(u.E, fr) : Eval(u.E, fr) ^ 1;
            case Binary b:
                if (b.Op == T.And) return Eval(b.L, fr) != 0 ? Eval(b.R, fr) : 0;
                if (b.Op == T.Or) return Eval(b.L, fr) != 0 ? 1 : Eval(b.R, fr);
                if (!TryBin(b.Op, Eval(b.L, fr), Eval(b.R, fr), out long r)) throw new Abort();
                return r;
            case Ternary t: return Eval(t.C, fr) != 0 ? Eval(t.A, fr) : Eval(t.B, fr);
            case Call c:
            {
                var args = new long[c.Args.Count];
                for (int i = 0; i < args.Length; i++) args[i] = Eval(c.Args[i], fr);
                return Invoke(c.Target, args);
            }
        }
        throw new Abort(); // strings
    }
}
