using System.Text;

namespace Kiln;

class Label { public int Pos = -1; public readonly List<int> Refs = new(); }

/// Tiny x64 byte emitter: raw bytes, rel32 labels and RIP-relative data references.
class Asm
{
    public readonly List<byte> Code = new();
    readonly List<Label> labels = new();
    // (position of disp32 in code, bytes of instruction after the disp32, data symbol)
    public readonly List<(int Pos, int Extra, DataSym Sym)> DataFixups = new();

    public int Pos => Code.Count;

    public void B(params byte[] bs) => Code.AddRange(bs);

    public void I32(int v) => B((byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24));

    public void I64(long v) { I32((int)v); I32((int)(v >> 32)); }

    public Label NewLabel() { var l = new Label(); labels.Add(l); return l; }

    public void Bind(Label l) => l.Pos = Pos;

    void Rel32(Label l) { l.Refs.Add(Pos); I32(0); }

    public void Jmp(Label l) { B(0xE9); Rel32(l); }
    public void Jcc(byte cc, Label l) { B(0x0F, cc); Rel32(l); }
    public void Call(Label l) { B(0xE8); Rel32(l); }

    /// Emits a disp32 that will point (RIP-relative) at a data symbol.
    public void Rip(DataSym sym, int extra = 0) { DataFixups.Add((Pos, extra, sym)); I32(0); }

    public void PatchI32(int at, int v)
    {
        Code[at] = (byte)v; Code[at + 1] = (byte)(v >> 8); Code[at + 2] = (byte)(v >> 16); Code[at + 3] = (byte)(v >> 24);
    }

    public void ResolveLabels()
    {
        foreach (var l in labels)
        {
            if (l.Refs.Count > 0 && l.Pos < 0) throw new InvalidOperationException("unbound label");
            foreach (var r in l.Refs) PatchI32(r, l.Pos - (r + 4));
        }
    }
}

class DataSym { public int Offset = -1; }

/// The writable data section: import address table, runtime state, string literals.
class DataSection
{
    public readonly List<byte> Bytes = new();
    readonly Dictionary<string, DataSym> strings = new();

    public DataSym Here() => new() { Offset = Bytes.Count };

    public DataSym Reserve(int size, int align = 8)
    {
        while (Bytes.Count % align != 0) Bytes.Add(0);
        var s = Here();
        for (int i = 0; i < size; i++) Bytes.Add(0);
        return s;
    }

    /// String layout: [length: i64][utf-8 bytes]
    public DataSym Str(string v)
    {
        if (strings.TryGetValue(v, out var s)) return s;
        var utf8 = Encoding.UTF8.GetBytes(v);
        s = Reserve(8);
        long n = utf8.Length;
        for (int i = 0; i < 8; i++) Bytes[s.Offset + i] = (byte)(n >> (8 * i));
        Bytes.AddRange(utf8);
        strings[v] = s;
        return s;
    }
}
