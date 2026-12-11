using System.Text;

namespace Kiln;

/// Writes a minimal PE32+ console executable: .text (code) and .data (IAT, imports, strings, buffer).
static class Pe
{
    const uint SectionAlign = 0x1000, FileAlign = 0x200, HeaderSize = 0x200;
    const uint CodeRva = 0x1000;

    static uint Align(uint v, uint a) => (v + a - 1) & ~(a - 1);

    public static byte[] Build(Asm asm, DataSection data, int entry, DataSym buf, int bufSize, string[] imports)
    {
        var code = asm.Code;
        uint dataRva = CodeRva + Align((uint)code.Count, SectionAlign);
        var d = data.Bytes;

        // ---- import tables (appended to .data) ----
        void Pad(int a) { while (d.Count % a != 0) d.Add(0); }
        void U32At(int at, uint v) { for (int i = 0; i < 4; i++) d[at + i] = (byte)(v >> (8 * i)); }
        void U64At(int at, ulong v) { for (int i = 0; i < 8; i++) d[at + i] = (byte)(v >> (8 * i)); }

        Pad(8);
        int idt = d.Count; d.AddRange(new byte[40]);              // 1 descriptor + null descriptor
        int ilt = d.Count; d.AddRange(new byte[8 * (imports.Length + 1)]);
        var hintName = new int[imports.Length];
        for (int i = 0; i < imports.Length; i++)
        {
            Pad(2);
            hintName[i] = d.Count;
            d.Add(0); d.Add(0);                                   // hint
            d.AddRange(Encoding.ASCII.GetBytes(imports[i])); d.Add(0);
        }
        int dll = d.Count; d.AddRange(Encoding.ASCII.GetBytes("KERNEL32.dll")); d.Add(0);
        for (int i = 0; i < imports.Length; i++)
        {
            U64At(ilt + 8 * i, dataRva + (uint)hintName[i]);
            U64At(8 * i, dataRva + (uint)hintName[i]);            // IAT lives at offset 0
        }
        U32At(idt + 0, dataRva + (uint)ilt);                      // OriginalFirstThunk
        U32At(idt + 12, dataRva + (uint)dll);                     // Name
        U32At(idt + 16, dataRva + 0);                             // FirstThunk (IAT)

        Pad(16);
        buf.Offset = d.Count;
        uint dataVirtual = (uint)(d.Count + bufSize);

        // ---- fixups ----
        foreach (var (pos, extra, sym) in asm.DataFixups)
        {
            long target = dataRva + sym.Offset;
            long next = CodeRva + pos + 4 + extra;
            asm.PatchI32(pos, (int)(target - next));
        }

        uint codeRaw = Align((uint)code.Count, FileAlign);
        uint dataRaw = Align((uint)d.Count, FileAlign);
        uint imageSize = dataRva + Align(dataVirtual, SectionAlign);

        var o = new MemoryStream();
        var w = new BinaryWriter(o);

        // DOS header
        w.Write((ushort)0x5A4D);
        w.Write(new byte[0x3A]);
        w.Write(0x40u);                                           // e_lfanew
        // PE signature + COFF header
        w.Write(0x00004550u);
        w.Write((ushort)0x8664);                                  // x64
        w.Write((ushort)2);                                       // sections
        w.Write(0u); w.Write(0u); w.Write(0u);
        w.Write((ushort)240);                                     // optional header size
        w.Write((ushort)0x0022);                                  // executable, large address aware
        // Optional header (PE32+)
        w.Write((ushort)0x20B);
        w.Write((byte)0); w.Write((byte)1);                       // linker version
        w.Write(codeRaw);                                         // SizeOfCode
        w.Write(dataRaw);                                         // SizeOfInitializedData
        w.Write(0u);                                              // SizeOfUninitializedData
        w.Write(CodeRva + (uint)entry);                           // AddressOfEntryPoint
        w.Write(CodeRva);                                         // BaseOfCode
        w.Write(0x140000000UL);                                   // ImageBase
        w.Write(SectionAlign); w.Write(FileAlign);
        w.Write((ushort)6); w.Write((ushort)0);                   // OS version
        w.Write((ushort)0); w.Write((ushort)1);                   // image version
        w.Write((ushort)6); w.Write((ushort)0);                   // subsystem version
        w.Write(0u);                                              // Win32VersionValue
        w.Write(imageSize);
        w.Write(HeaderSize);
        w.Write(0u);                                              // checksum
        w.Write((ushort)3);                                       // console subsystem
        w.Write((ushort)0x8120);                                  // TS aware | NX | high entropy VA
        w.Write(0x800000UL); w.Write(0x1000UL);                   // stack reserve (8 MB) / commit
        w.Write(0x100000UL); w.Write(0x1000UL);                   // heap reserve / commit
        w.Write(0u);                                              // loader flags
        w.Write(16u);                                             // data directories
        for (int i = 0; i < 16; i++)
        {
            if (i == 1) { w.Write(dataRva + (uint)idt); w.Write(40u); }                                  // import
            else if (i == 12) { w.Write(dataRva); w.Write((uint)(8 * (imports.Length + 1))); }            // IAT
            else { w.Write(0u); w.Write(0u); }
        }
        // section headers
        void Section(string name, uint vsize, uint rva, uint rawSize, uint rawPtr, uint flags)
        {
            var n = new byte[8];
            Encoding.ASCII.GetBytes(name).CopyTo(n, 0);
            w.Write(n);
            w.Write(vsize); w.Write(rva); w.Write(rawSize); w.Write(rawPtr);
            w.Write(0u); w.Write(0u); w.Write((ushort)0); w.Write((ushort)0);
            w.Write(flags);
        }
        Section(".text", (uint)code.Count, CodeRva, codeRaw, HeaderSize, 0x60000020);
        Section(".data", dataVirtual, dataRva, dataRaw, HeaderSize + codeRaw, 0xC0000040);

        w.Flush();
        o.SetLength(HeaderSize);
        o.Position = HeaderSize;
        o.Write(code.ToArray());
        o.SetLength(HeaderSize + codeRaw);
        o.Position = o.Length;
        o.Write(d.ToArray());
        o.SetLength(HeaderSize + codeRaw + dataRaw);
        return o.ToArray();
    }
}
