namespace Kiln;

/// Generates x64 machine code directly.
///
/// Calling convention for Kiln functions: arguments are pushed right-to-left, the caller pops them,
/// the result comes back in rax. Expressions are evaluated into rax; rcx and rdx are scratch.
/// Runtime helpers that call Windows align the stack themselves.
class CodeGen
{
    readonly Asm a = new();
    readonly DataSection d = new();
    readonly Dictionary<FnDecl, Label> fnLabel = new();
    readonly Stack<(Label stop, Label next)> loops = new();
    Label retLabel;

    // imports (IAT slots at the start of the data section)
    public static readonly string[] Imports =
        { "GetStdHandle", "WriteFile", "ExitProcess", "QueryPerformanceCounter", "QueryPerformanceFrequency" };
    readonly DataSym[] iat = new DataSym[Imports.Length];
    DataSym bufLen, written, freq, nowTmp;
    public readonly DataSym Buf = new(); // placed after the data, in zero-filled memory
    public const int BufSize = 1 << 16;

    Label rtFlush, rtAppend, rtWriteStr, rtWriteInt, rtNow, rtFail;

    void CallImport(string name) { a.B(0xFF, 0x15); a.Rip(iat[Array.IndexOf(Imports, name)]); }

    public (Asm code, DataSection data, int entry) Generate(List<FnDecl> program, FnDecl main)
    {
        for (int i = 0; i < Imports.Length; i++) iat[i] = d.Reserve(8);
        d.Reserve(8); // IAT terminator
        bufLen = d.Reserve(8);
        written = d.Reserve(8);
        freq = d.Reserve(8);
        nowTmp = d.Reserve(8);

        foreach (var f in program) fnLabel[f] = a.NewLabel();
        rtFlush = a.NewLabel(); rtAppend = a.NewLabel(); rtWriteStr = a.NewLabel();
        rtWriteInt = a.NewLabel(); rtNow = a.NewLabel(); rtFail = a.NewLabel();

        // ---- entry point ----
        int entry = a.Pos;
        a.B(0x48, 0x83, 0xEC, 0x28);              // sub rsp, 40        (align + shadow space)
        a.B(0x48, 0x8D, 0x0D); a.Rip(freq);       // lea rcx, [freq]
        CallImport("QueryPerformanceFrequency");
        a.Call(fnLabel[main]);
        a.B(0x48, 0x89, 0xC3);                    // mov rbx, rax       (exit code)
        a.Call(rtFlush);
        a.B(0x48, 0x89, 0xD9);                    // mov rcx, rbx
        CallImport("ExitProcess");
        a.B(0xCC);

        EmitRuntime();
        foreach (var f in program) EmitFn(f);
        a.ResolveLabels();
        return (a, d, entry);
    }

    // ---------------- runtime ----------------

    void Prologue() { a.B(0x55); a.B(0x48, 0x89, 0xE5); }          // push rbp; mov rbp, rsp
    void Epilogue() { a.B(0x48, 0x89, 0xEC); a.B(0x5D); a.B(0xC3); } // mov rsp, rbp; pop rbp; ret
    void AlignForWin() { a.B(0x48, 0x83, 0xE4, 0xF0); a.B(0x48, 0x83, 0xEC, 0x30); } // and rsp,-16; sub rsp,48

    void EmitRuntime()
    {
        // flush: write the output buffer to stdout
        a.Bind(rtFlush);
        Prologue(); AlignForWin();
        a.B(0x48, 0xC7, 0xC1, 0xF5, 0xFF, 0xFF, 0xFF);     // mov rcx, -11 (STD_OUTPUT_HANDLE)
        CallImport("GetStdHandle");
        a.B(0x48, 0x89, 0xC1);                              // mov rcx, rax
        a.B(0x48, 0x8D, 0x15); a.Rip(Buf);                  // lea rdx, [buf]
        a.B(0x4C, 0x8B, 0x05); a.Rip(bufLen);               // mov r8, [buf_len]
        a.B(0x4C, 0x8D, 0x0D); a.Rip(written);              // lea r9, [written]
        a.B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0);      // mov qword [rsp+32], 0
        CallImport("WriteFile");
        a.B(0x48, 0xC7, 0x05); a.Rip(bufLen, 4); a.I32(0); // mov qword [buf_len], 0
        Epilogue();

        // append: copy rcx bytes from rsi into the buffer (flushing first if needed)
        a.Bind(rtAppend);
        Prologue();
        a.B(0x56, 0x51);                                    // push rsi; push rcx
        a.B(0x48, 0x8B, 0x05); a.Rip(bufLen);               // mov rax, [buf_len]
        a.B(0x48, 0x01, 0xC8);                              // add rax, rcx
        a.B(0x48, 0x3D); a.I32(BufSize);                    // cmp rax, BufSize
        var fits = a.NewLabel();
        a.Jcc(0x8E, fits);                                  // jle fits
        a.Call(rtFlush);
        a.Bind(fits);
        a.B(0x59, 0x5E);                                    // pop rcx; pop rsi
        a.B(0x48, 0x8D, 0x3D); a.Rip(Buf);                  // lea rdi, [buf]
        a.B(0x48, 0x03, 0x3D); a.Rip(bufLen);               // add rdi, [buf_len]
        a.B(0x48, 0x01, 0x0D); a.Rip(bufLen);               // add [buf_len], rcx
        a.B(0xF3, 0xA4);                                    // rep movsb
        Epilogue();

        // write_str(s): append a string (no newline)
        a.Bind(rtWriteStr);
        Prologue();
        a.B(0x48, 0x8B, 0x45, 0x10);                        // mov rax, [rbp+16]
        a.B(0x48, 0x8B, 0x08);                              // mov rcx, [rax]
        a.B(0x48, 0x8D, 0x70, 0x08);                        // lea rsi, [rax+8]
        a.Call(rtAppend);
        Epilogue();

        // write_int(n): append decimal digits (no newline)
        a.Bind(rtWriteInt);
        Prologue();
        a.B(0x48, 0x83, 0xEC, 0x20);                        // sub rsp, 32
        a.B(0x48, 0x8B, 0x45, 0x10);                        // mov rax, [rbp+16]
        a.B(0x48, 0x89, 0xEF);                              // mov rdi, rbp
        a.B(0x49, 0x89, 0xC0);                              // mov r8, rax   (sign)
        a.B(0x48, 0x85, 0xC0);                              // test rax, rax
        var pos = a.NewLabel(); var loop = a.NewLabel(); var done = a.NewLabel();
        a.Jcc(0x89, pos);                                   // jns pos
        a.B(0x48, 0xF7, 0xD8);                              // neg rax
        a.Bind(pos);
        a.B(0x48, 0xC7, 0xC1, 10, 0, 0, 0);                 // mov rcx, 10
        a.Bind(loop);
        a.B(0x31, 0xD2);                                    // xor edx, edx
        a.B(0x48, 0xF7, 0xF1);                              // div rcx
        a.B(0x80, 0xC2, 0x30);                              // add dl, '0'
        a.B(0x48, 0xFF, 0xCF);                              // dec rdi
        a.B(0x88, 0x17);                                    // mov [rdi], dl
        a.B(0x48, 0x85, 0xC0);                              // test rax, rax
        a.Jcc(0x85, loop);                                  // jnz loop
        a.B(0x4D, 0x85, 0xC0);                              // test r8, r8
        a.Jcc(0x89, done);                                  // jns done
        a.B(0x48, 0xFF, 0xCF);                              // dec rdi
        a.B(0xC6, 0x07, 0x2D);                              // mov byte [rdi], '-'
        a.Bind(done);
        a.B(0x48, 0x89, 0xFE);                              // mov rsi, rdi
        a.B(0x48, 0x89, 0xE9);                              // mov rcx, rbp
        a.B(0x48, 0x29, 0xF9);                              // sub rcx, rdi
        a.Call(rtAppend);
        Epilogue();

        // now(): rax = performance counter ticks
        a.Bind(rtNow);
        Prologue(); AlignForWin();
        a.B(0x48, 0x8D, 0x0D); a.Rip(nowTmp);               // lea rcx, [now_tmp]
        CallImport("QueryPerformanceCounter");
        a.B(0x48, 0x8B, 0x05); a.Rip(nowTmp);               // mov rax, [now_tmp]
        Epilogue();

        // fail(msg in rax): print message, flush, exit(1)
        a.Bind(rtFail);
        a.B(0x50);                                          // push rax
        a.Call(rtWriteStr);
        a.B(0x58);                                          // pop rax
        AppendConst("\n");
        a.Call(rtFlush);
        a.B(0x48, 0x83, 0xE4, 0xF0);                        // and rsp, -16
        a.B(0x48, 0x83, 0xEC, 0x20);                        // sub rsp, 32
        a.B(0x48, 0xC7, 0xC1, 1, 0, 0, 0);                  // mov rcx, 1
        CallImport("ExitProcess");
    }

    /// Append a constant string to the output buffer.
    void AppendConst(string s)
    {
        var sym = d.Str(s);
        a.B(0x48, 0x8D, 0x35); a.Rip(sym, 0); // lea rsi, [sym]  (fixed up below to point past the length)
        a.B(0x48, 0x83, 0xC6, 0x08);          // add rsi, 8
        a.B(0x48, 0xC7, 0xC1); a.I32(System.Text.Encoding.UTF8.GetByteCount(s)); // mov rcx, len
        a.Call(rtAppend);
    }

    // ---------------- functions ----------------

    void EmitFn(FnDecl f)
    {
        a.Bind(fnLabel[f]);
        Prologue();
        int frame = (f.LocalCount * 8 + 15) & ~15;
        if (frame > 0) { a.B(0x48, 0x81, 0xEC); a.I32(frame); } // sub rsp, frame
        retLabel = a.NewLabel();
        EmitBlock(f.Body);
        a.B(0x31, 0xC0);                                   // xor eax, eax
        a.Bind(retLabel);
        Epilogue();
    }

    void Load(Local l) { a.B(0x48, 0x8B, 0x85); a.I32(l.Disp); }    // mov rax, [rbp+disp]
    void Store(Local l) { a.B(0x48, 0x89, 0x85); a.I32(l.Disp); }   // mov [rbp+disp], rax
    void LoadRcx(Local l) { a.B(0x48, 0x8B, 0x8D); a.I32(l.Disp); } // mov rcx, [rbp+disp]

    void MovRax(long v)
    {
        if (v == 0) a.B(0x31, 0xC0);                                       // xor eax, eax
        else if (v >= int.MinValue && v <= int.MaxValue) { a.B(0x48, 0xC7, 0xC0); a.I32((int)v); }
        else { a.B(0x48, 0xB8); a.I64(v); }
    }

    void EmitBlock(Block b) { foreach (var s in b.Stmts) EmitStmt(s); }

    void EmitStmt(Stmt s)
    {
        switch (s)
        {
            case Block b: EmitBlock(b); break;
            case DeclStmt dcl: EmitExpr(dcl.Init); Store(dcl.Sym); break;
            case AssignStmt asg:
                if (asg.Op == T.Assign) { EmitExpr(asg.Value); Store(asg.Sym); break; }
                EmitOperandsInRaxRcx(new VarRef { Sym = asg.Sym, Type = Ty.Int }, asg.Value);
                EmitArith(asg.Op switch { T.PlusEq => T.Plus, T.MinusEq => T.Minus, T.StarEq => T.Star, T.SlashEq => T.Slash, _ => T.Percent });
                Store(asg.Sym);
                break;
            case IfStmt i:
            {
                var els = a.NewLabel(); var end = a.NewLabel();
                JumpIfFalse(i.Cond, els);
                EmitBlock(i.Then);
                if (i.Else != null) a.Jmp(end);
                a.Bind(els);
                if (i.Else != null) EmitBlock(i.Else);
                a.Bind(end);
                break;
            }
            case LoopStmt l:
            {
                var top = a.NewLabel(); var end = a.NewLabel();
                a.Bind(top);
                if (l.Cond != null) JumpIfFalse(l.Cond, end);
                loops.Push((end, top));
                EmitBlock(l.Body);
                loops.Pop();
                a.Jmp(top);
                a.Bind(end);
                break;
            }
            case RangeLoop r:
            {
                var top = a.NewLabel(); var step = a.NewLabel(); var end = a.NewLabel();
                EmitExpr(r.To); Store(r.EndSym);
                EmitExpr(r.From); Store(r.Sym);
                a.Bind(top);
                Load(r.Sym); LoadRcx(r.EndSym);
                a.B(0x48, 0x39, 0xC8);                     // cmp rax, rcx
                a.Jcc(0x8D, end);                          // jge end
                loops.Push((end, step));
                EmitBlock(r.Body);
                loops.Pop();
                a.Bind(step);
                Load(r.Sym);
                a.B(0x48, 0x83, 0xC0, 0x01);               // add rax, 1
                Store(r.Sym);
                a.Jmp(top);
                a.Bind(end);
                break;
            }
            case ReturnStmt r:
                if (r.Value != null) EmitExpr(r.Value); else a.B(0x31, 0xC0);
                a.Jmp(retLabel);
                break;
            case StopStmt: a.Jmp(loops.Peek().stop); break;
            case NextStmt: a.Jmp(loops.Peek().next); break;
            case OutStmt o:
                for (int i = 0; i < o.Values.Count; i++)
                {
                    if (i > 0) AppendConst(" ");
                    EmitWrite(o.Values[i]);
                }
                AppendConst("\n");
                break;
            case CheckStmt c:
            {
                var ok = a.NewLabel();
                JumpIfTrue(c.Cond, ok);
                string msg = $"check failed at line {c.Line}" + (c.Message != null ? $": {c.Message}" : "");
                a.B(0x48, 0x8D, 0x05); a.Rip(d.Str(msg));  // lea rax, [msg]
                a.Call(rtFail);
                a.Bind(ok);
                break;
            }
            case TimeStmt t:
                a.Call(rtNow); Store(t.Start);
                EmitBlock(t.Body);
                EmitTimeReport(t);
                break;
            case ExprStmt e: EmitExpr(e.E); break;
        }
    }

    void EmitWrite(Expr e)
    {
        if (e is StrLit sl) { AppendConst(sl.V); return; }
        if (e is IntLit il) { AppendConst(il.V.ToString()); return; }
        if (e is BoolLit bl) { AppendConst(bl.V ? "true" : "false"); return; }
        EmitExpr(e);
        if (e.Type == Ty.Bool)
        {
            var f = a.NewLabel(); var end = a.NewLabel();
            a.B(0x48, 0x85, 0xC0);                         // test rax, rax
            a.Jcc(0x84, f);
            AppendConst("true");
            a.Jmp(end);
            a.Bind(f);
            AppendConst("false");
            a.Bind(end);
            return;
        }
        a.B(0x50);                                         // push rax
        a.Call(e.Type == Ty.Str ? rtWriteStr : rtWriteInt);
        a.B(0x48, 0x83, 0xC4, 0x08);                       // add rsp, 8
    }

    void EmitTimeReport(TimeStmt t)
    {
        // micros = (now - start) * 1_000_000 / freq
        a.Call(rtNow);
        a.B(0x48, 0x2B, 0x85); a.I32(t.Start.Disp);        // sub rax, [rbp+start]
        a.B(0x48, 0x69, 0xC0); a.I32(1_000_000);           // imul rax, rax, 1000000
        a.B(0x48, 0x99);                                   // cqo
        a.B(0x48, 0xF7, 0x3D); a.Rip(freq);                // idiv qword [freq]
        Store(t.Start);                                    // reuse slot: micros
        AppendConst(t.Label + ": ");
        // ms part
        Load(t.Start);
        a.B(0x48, 0xC7, 0xC1, 0xE8, 0x03, 0, 0);           // mov rcx, 1000
        a.B(0x48, 0x99); a.B(0x48, 0xF7, 0xF9);            // cqo; idiv rcx
        a.B(0x52);                                         // push rdx (remainder)
        a.B(0x50);                                         // push rax
        a.Call(rtWriteInt);
        a.B(0x48, 0x83, 0xC4, 0x08);                       // add rsp, 8
        AppendConst(".");
        // three-digit fraction, zero padded
        var no1 = a.NewLabel(); var no2 = a.NewLabel();
        a.B(0x48, 0x8B, 0x04, 0x24);                       // mov rax, [rsp]
        a.B(0x48, 0x83, 0xF8, 100);                        // cmp rax, 100
        a.Jcc(0x8D, no1);                                  // jge
        AppendConst("0");
        a.Bind(no1);
        a.B(0x48, 0x8B, 0x04, 0x24);                       // mov rax, [rsp]
        a.B(0x48, 0x83, 0xF8, 10);                         // cmp rax, 10
        a.Jcc(0x8D, no2);
        AppendConst("0");
        a.Bind(no2);
        a.Call(rtWriteInt);                                // remainder is still on the stack
        a.B(0x48, 0x83, 0xC4, 0x08);                       // add rsp, 8
        AppendConst(" ms\n");
    }

    // ---------------- expressions ----------------

    static bool Simple(Expr e) => e is IntLit { V: >= int.MinValue and <= int.MaxValue } or VarRef or BoolLit;

    /// Leaves L in rax and R in rcx.
    void EmitOperandsInRaxRcx(Expr l, Expr r)
    {
        if (Simple(r))
        {
            EmitExpr(l);
            switch (r)
            {
                case IntLit i: a.B(0x48, 0xC7, 0xC1); a.I32((int)i.V); break; // mov rcx, imm32
                case BoolLit b: a.B(0x48, 0xC7, 0xC1); a.I32(b.V ? 1 : 0); break;
                case VarRef v: LoadRcx(v.Sym); break;
            }
            return;
        }
        EmitExpr(l);
        a.B(0x50);                  // push rax
        EmitExpr(r);
        a.B(0x48, 0x89, 0xC1);      // mov rcx, rax
        a.B(0x58);                  // pop rax
    }

    void EmitArith(T op)
    {
        switch (op)
        {
            case T.Plus: a.B(0x48, 0x01, 0xC8); break;                   // add rax, rcx
            case T.Minus: a.B(0x48, 0x29, 0xC8); break;                  // sub rax, rcx
            case T.Star: a.B(0x48, 0x0F, 0xAF, 0xC1); break;             // imul rax, rcx
            case T.Slash: a.B(0x48, 0x99, 0x48, 0xF7, 0xF9); break;      // cqo; idiv rcx
            case T.Percent: a.B(0x48, 0x99, 0x48, 0xF7, 0xF9, 0x48, 0x89, 0xD0); break; // ...; mov rax, rdx
        }
    }

    static byte Cc(T op) => op switch // jcc second byte; setcc = jcc + 0x10
    {
        T.EqEq => 0x84, T.NotEq => 0x85, T.Lt => 0x8C, T.Ge => 0x8D, T.Le => 0x8E, T.Gt => 0x8F,
        _ => throw new InvalidOperationException(),
    };

    static byte Invert(byte cc) => (byte)(cc ^ 1);

    static bool IsCmp(Expr e) => e is Binary { Op: T.EqEq or T.NotEq or T.Lt or T.Le or T.Gt or T.Ge };

    void JumpIfFalse(Expr c, Label target)
    {
        switch (c)
        {
            case BoolLit { V: true }: return;
            case BoolLit { V: false }: a.Jmp(target); return;
            case Binary b when IsCmp(b):
                EmitOperandsInRaxRcx(b.L, b.R);
                a.B(0x48, 0x39, 0xC8);              // cmp rax, rcx
                a.Jcc(Invert(Cc(b.Op)), target);
                return;
            case Binary { Op: T.And } b:
                JumpIfFalse(b.L, target);
                JumpIfFalse(b.R, target);
                return;
            case Binary { Op: T.Or } b:
            {
                var ok = a.NewLabel();
                JumpIfTrue(b.L, ok);
                JumpIfFalse(b.R, target);
                a.Bind(ok);
                return;
            }
            case Unary { Op: T.Not } u:
                JumpIfTrue(u.E, target);
                return;
        }
        EmitExpr(c);
        a.B(0x48, 0x85, 0xC0);                      // test rax, rax
        a.Jcc(0x84, target);                        // je
    }

    void JumpIfTrue(Expr c, Label target)
    {
        switch (c)
        {
            case BoolLit { V: true }: a.Jmp(target); return;
            case BoolLit { V: false }: return;
            case Binary b when IsCmp(b):
                EmitOperandsInRaxRcx(b.L, b.R);
                a.B(0x48, 0x39, 0xC8);
                a.Jcc(Cc(b.Op), target);
                return;
            case Binary { Op: T.Or } b:
                JumpIfTrue(b.L, target);
                JumpIfTrue(b.R, target);
                return;
            case Binary { Op: T.And } b:
            {
                var no = a.NewLabel();
                JumpIfFalse(b.L, no);
                JumpIfTrue(b.R, target);
                a.Bind(no);
                return;
            }
            case Unary { Op: T.Not } u:
                JumpIfFalse(u.E, target);
                return;
        }
        EmitExpr(c);
        a.B(0x48, 0x85, 0xC0);
        a.Jcc(0x85, target);                        // jne
    }

    void EmitExpr(Expr e)
    {
        switch (e)
        {
            case IntLit i: MovRax(i.V); break;
            case BoolLit b: MovRax(b.V ? 1 : 0); break;
            case StrLit s: a.B(0x48, 0x8D, 0x05); a.Rip(d.Str(s.V)); break; // lea rax, [str]
            case VarRef v: Load(v.Sym); break;
            case Unary { Op: T.Minus } u: EmitExpr(u.E); a.B(0x48, 0xF7, 0xD8); break;          // neg rax
            case Unary u: EmitExpr(u.E); a.B(0x48, 0x83, 0xF0, 0x01); break;                    // xor rax, 1
            case Binary b when IsCmp(b):
                EmitOperandsInRaxRcx(b.L, b.R);
                a.B(0x48, 0x39, 0xC8);                                  // cmp rax, rcx
                a.B(0x0F, (byte)(Cc(b.Op) + 0x10), 0xC0);              // setcc al
                a.B(0x48, 0x0F, 0xB6, 0xC0);                            // movzx rax, al
                break;
            case Binary { Op: T.And or T.Or } b:
            {
                var end = a.NewLabel();
                EmitExpr(b.L);
                a.B(0x48, 0x85, 0xC0);
                a.Jcc(b.Op == T.And ? (byte)0x84 : (byte)0x85, end);
                EmitExpr(b.R);
                a.Bind(end);
                break;
            }
            case Binary b:
                EmitOperandsInRaxRcx(b.L, b.R);
                EmitArith(b.Op);
                break;
            case Ternary t:
            {
                var els = a.NewLabel(); var end = a.NewLabel();
                JumpIfFalse(t.C, els);
                EmitExpr(t.A);
                a.Jmp(end);
                a.Bind(els);
                EmitExpr(t.B);
                a.Bind(end);
                break;
            }
            case Call c:
                for (int i = c.Args.Count - 1; i >= 0; i--)
                {
                    EmitExpr(c.Args[i]);
                    a.B(0x50);                                          // push rax
                }
                a.Call(fnLabel[c.Target]);
                if (c.Args.Count > 0) { a.B(0x48, 0x81, 0xC4); a.I32(8 * c.Args.Count); } // add rsp, n
                break;
        }
    }
}
