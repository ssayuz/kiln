using System.Diagnostics;

namespace Kiln;

static class Program
{
    const string Version = "0.1.2";

    static int Main(string[] args)
    {
        int code = 0;
        // The compile-time interpreter recurses; give it a large stack.
        var th = new Thread(() => code = Run(args), 256 * 1024 * 1024);
        th.Start();
        th.Join();
        return code;
    }

    static void Usage()
    {
        Console.WriteLine($"""
            kiln {Version}

            usage:
              kiln                            paste mode: paste code, it runs
              kiln run <file.kn>              compile and run
              kiln build <file.kn> [-o out]   compile to an .exe
              kiln version
            """);
    }

    static int Run(string[] args)
    {
        if (args.Length == 0) return PasteMode();
        switch (args[0])
        {
            case "help" or "--help" or "-h":
                Usage();
                return 0;
            case "version" or "--version" or "-v":
                Console.WriteLine($"kiln {Version}");
                return 0;
            case "build" when args.Length >= 2:
            {
                string outPath = Path.ChangeExtension(args[1], ".exe");
                for (int i = 2; i < args.Length - 1; i++) if (args[i] == "-o") outPath = args[i + 1];
                var r = Compile(args[1], outPath, quiet: false);
                return r ? 0 : 1;
            }
            case "run" when args.Length >= 2:
            {
                string dir = Path.Combine(Path.GetTempPath(), "kiln");
                Directory.CreateDirectory(dir);
                string exe = Path.Combine(dir, Path.GetFileNameWithoutExtension(args[1]) + ".exe");
                if (!Compile(args[1], exe, quiet: true)) return 1;
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                foreach (var a in args.Skip(2)) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                p.WaitForExit();
                return p.ExitCode;
            }
            default:
                if (args[0].EndsWith(".kn") && File.Exists(args[0])) return Run(["run", .. args]);
                Usage();
                return 1;
        }
    }

    /// `kiln` with no arguments: paste code, it runs as soon as it is complete.
    static int PasteMode()
    {
        if (Console.IsInputRedirected)
        {
            string file = WritePasted(Console.In.ReadToEnd());
            return Run(["run", file]);
        }
        Console.WriteLine($"kiln {Version}: paste Kiln code (it runs once '@ main' is complete). Ctrl+C to quit, 'kiln help' for commands.");
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            if (sb.Length == 0) Console.Write("kiln> ");
            string line = Console.ReadLine();
            if (line == null) return 0;
            if (sb.Length == 0 && line.Trim() is "exit" or "quit") return 0;
            if (sb.Length == 0 && line.Trim().Length == 0) continue;
            sb.Append(line).Append('\n');
            string src = sb.ToString();
            int open = src.Count(c => c == '{'), close = src.Count(c => c == '}');
            if (open == 0 || open > close || !System.Text.RegularExpressions.Regex.IsMatch(src, @"@\s*main\b")) continue;
            Thread.Sleep(30);              // a paste arrives all at once; wait for the rest of it
            if (Console.KeyAvailable) continue;
            Run(["run", WritePasted(src)]);
            sb.Clear();
            Console.WriteLine();
        }
    }

    static string WritePasted(string src)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kiln");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "pasted.kn");
        File.WriteAllText(file, src);
        return file;
    }

    static bool Compile(string path, string outPath, bool quiet)
    {
        if (!File.Exists(path)) { Error($"file not found: {path}"); return false; }
        string src = File.ReadAllText(path);
        var sw = Stopwatch.StartNew();
        try
        {
            var toks = Lexer.Lex(src);
            var program = new Parser(toks).ParseProgram();
            var main = new Checker().Check(program);
            var folder = new Folder();
            folder.Fold(program);
            var gen = new CodeGen();
            var (asm, data, entry) = gen.Generate(program, main);
            var exe = Pe.Build(asm, data, entry, gen.Buf, CodeGen.BufSize, CodeGen.Imports);
            string outDir = Path.GetDirectoryName(Path.GetFullPath(outPath));
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(outPath, exe);
            sw.Stop();
            if (!quiet)
            {
                string folded = folder.FoldedCalls > 0 ? $", {folder.FoldedCalls} call(s) computed at compile time" : "";
                Console.WriteLine($"built {outPath} ({exe.Length:N0} bytes) in {sw.Elapsed.TotalMilliseconds:F1} ms{folded}");
            }
            return true;
        }
        catch (CompileError e)
        {
            var lines = src.Split('\n');
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.Write($"{path}:{e.Line}:{e.Col}: error: ");
            Console.ResetColor();
            Console.Error.WriteLine(e.Message);
            if (e.Line >= 1 && e.Line <= lines.Length)
            {
                string l = lines[e.Line - 1].TrimEnd('\r').Replace('\t', ' ');
                Console.Error.WriteLine($"  {e.Line,4} | {l}");
                Console.Error.WriteLine($"       | {new string(' ', Math.Max(0, e.Col - 1))}^");
            }
            return false;
        }
    }

    static void Error(string msg)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.Write("error: ");
        Console.ResetColor();
        Console.Error.WriteLine(msg);
    }
}
