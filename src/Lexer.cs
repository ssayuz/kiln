using System.Text;

namespace Kiln;

enum T
{
    Ident, Int, Str,
    At, Loop, Stop, Next, Time, True, False, And, Or, Not,
    Plus, Minus, Star, Slash, Percent,
    EqEq, NotEq, Lt, Le, Gt, Ge,
    Assign, Tilde, PlusEq, MinusEq, StarEq, SlashEq, PercentEq,
    Question, Colon, Arrow, Out, Check,
    LParen, RParen, LBrace, RBrace, Comma, DotDot, Semi,
    Newline, Eof,
}

record Token(T Kind, string Text, long Value, int Line, int Col);

class CompileError : Exception
{
    public int Line, Col;
    public CompileError(int line, int col, string msg) : base(msg) { Line = line; Col = col; }
}

static class Lexer
{
    static readonly Dictionary<string, T> Keywords = new()
    {
        ["loop"] = T.Loop, ["stop"] = T.Stop, ["next"] = T.Next, ["time"] = T.Time,
        ["true"] = T.True, ["false"] = T.False, ["and"] = T.And, ["or"] = T.Or, ["not"] = T.Not,
    };

    // A newline right after one of these does not end the statement.
    static bool Continues(T k) => k is T.Plus or T.Minus or T.Star or T.Slash or T.Percent
        or T.EqEq or T.NotEq or T.Lt or T.Le or T.Gt or T.Ge
        or T.Assign or T.Tilde or T.PlusEq or T.MinusEq or T.StarEq or T.SlashEq or T.PercentEq
        or T.And or T.Or or T.Not or T.Comma or T.DotDot or T.LParen or T.Question or T.Colon
        or T.Newline;

    public static List<Token> Lex(string src)
    {
        var toks = new List<Token>(src.Length / 3);
        int i = 0, line = 1, lineStart = 0, depth = 0;
        while (i < src.Length)
        {
            char c = src[i];
            int col = i - lineStart + 1;
            if (c == '\n')
            {
                if (depth == 0 && toks.Count > 0 && !Continues(toks[^1].Kind))
                    toks.Add(new(T.Newline, "newline", 0, line, col));
                i++; line++; lineStart = i;
                continue;
            }
            if (c == ' ' || c == '\t' || c == '\r') { i++; continue; }
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                while (i < src.Length && src[i] != '\n') i++;
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                while (i < src.Length && (char.IsAsciiDigit(src[i]) || src[i] == '_')) i++;
                string text = src[s..i];
                if (!long.TryParse(text.Replace("_", ""), out long v))
                    throw new CompileError(line, col, $"integer literal '{text}' is too large");
                toks.Add(new(T.Int, text, v, line, col));
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                int s = i;
                while (i < src.Length && (char.IsAsciiLetterOrDigit(src[i]) || src[i] == '_')) i++;
                string w = src[s..i];
                toks.Add(new(Keywords.TryGetValue(w, out var kw) ? kw : T.Ident, w, 0, line, col));
                continue;
            }
            if (c == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (true)
                {
                    if (i >= src.Length || src[i] == '\n')
                        throw new CompileError(line, col, "unterminated string literal");
                    char d = src[i++];
                    if (d == '"') break;
                    if (d == '\\')
                    {
                        if (i >= src.Length) throw new CompileError(line, col, "unterminated string literal");
                        char e = src[i++];
                        sb.Append(e switch
                        {
                            'n' => '\n', 't' => '\t', 'r' => '\r', '0' => '\0', '\\' => '\\', '"' => '"',
                            _ => throw new CompileError(line, i - lineStart, $"unknown escape '\\{e}'"),
                        });
                    }
                    else sb.Append(d);
                }
                if (sb.Length > 60000) throw new CompileError(line, col, "string literal is too long");
                toks.Add(new(T.Str, sb.ToString(), 0, line, col));
                continue;
            }

            string two = i + 1 < src.Length ? src.Substring(i, 2) : "";
            T? k2 = two switch
            {
                "==" => T.EqEq, "!=" => T.NotEq, "<=" => T.Le, ">=" => T.Ge,
                "<-" => T.Arrow, ">>" => T.Out, "!!" => T.Check, ".." => T.DotDot,
                "+=" => T.PlusEq, "-=" => T.MinusEq, "*=" => T.StarEq, "/=" => T.SlashEq, "%=" => T.PercentEq,
                "&&" => T.And, "||" => T.Or,
                _ => null,
            };
            if (k2 is T kk)
            {
                toks.Add(new(kk, two, 0, line, col));
                i += 2;
                continue;
            }
            T k1 = c switch
            {
                '@' => T.At, '+' => T.Plus, '-' => T.Minus, '*' => T.Star, '/' => T.Slash, '%' => T.Percent,
                '<' => T.Lt, '>' => T.Gt, '=' => T.Assign, '~' => T.Tilde, '!' => T.Not,
                '?' => T.Question, ':' => T.Colon,
                '(' => T.LParen, ')' => T.RParen, '{' => T.LBrace, '}' => T.RBrace,
                ',' => T.Comma, ';' => T.Semi,
                _ => throw new CompileError(line, col, $"unexpected character '{c}'"),
            };
            if (k1 == T.LParen) depth++;
            if (k1 == T.RParen && depth > 0) depth--;
            toks.Add(new(k1, c.ToString(), 0, line, col));
            i++;
        }
        toks.Add(new(T.Eof, "end of file", 0, line, i - lineStart + 1));
        return toks;
    }
}
