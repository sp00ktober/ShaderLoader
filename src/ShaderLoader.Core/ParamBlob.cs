using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ShaderLoader;

// A parameter blob entry of Unity 2022.3's shader blob, read and written back byte for byte: the constant buffers a
// program uses with the members that are not in its pass's common parameters, and the bindings (textures, constant
// buffers, buffers, UAVs, samplers) by register. Docs: docs/unity-shader-format.md.
public sealed class ParamBlob
{
    public const int Texture = 0, ConstantBuffer = 1, Buffer = 2, Uav = 3, Sampler = 4;

    public sealed class Member
    {
        public string Name;
        public int Type, Rows, Columns, IsMatrix, ArraySize, Index; // Type: 0 float, 1 int or uint; Index: byte offset
    }

    public sealed class Struct
    {
        public string Name;
        public int Index, ArraySize, Size;
        public List<Member> Members = new List<Member>();
    }

    public sealed class Buf
    {
        public string Name;
        public int Size;
        public List<Member> Members = new List<Member>();
        public List<Struct> Structs = new List<Struct>();
    }

    // A, B, C by kind: texture: slot, sampler slot (-1 none), (dimension << 1 | multisampled); constant buffer and buffer:
    // slot, array size; UAV: slot, original slot; sampler: slot, state.
    public sealed class Binding
    {
        public string Name;
        public int Kind, A, B;
        public uint C;
    }

    public int Version;
    public List<Buf> Buffers = new List<Buf>(); // the first is the base buffer, empty in practice
    public List<Binding> Bindings = new List<Binding>();

    public static ParamBlob Read(byte[] data)
    {
        var r = new BinaryReader(new MemoryStream(data));
        var blob = new ParamBlob { Version = r.ReadInt32() };
        int buffers = r.ReadInt32();
        for (int i = 0; i < buffers; i++)
        {
            var b = new Buf { Name = Text(r), Size = r.ReadInt32() };
            int members = r.ReadInt32();
            for (int m = 0; m < members; m++)
                b.Members.Add(ReadMember(r));
            int structs = r.ReadInt32();
            for (int s = 0; s < structs; s++)
            {
                var st = new Struct { Name = Text(r), Index = r.ReadInt32(), ArraySize = r.ReadInt32(), Size = r.ReadInt32() };
                int n = r.ReadInt32();
                for (int m = 0; m < n; m++)
                    st.Members.Add(ReadMember(r));
                b.Structs.Add(st);
            }
            blob.Buffers.Add(b);
        }
        int bindings = r.ReadInt32();
        for (int i = 0; i < bindings; i++)
        {
            var b = new Binding { Name = Text(r), Kind = r.ReadInt32() };
            b.A = r.ReadInt32();
            b.B = r.ReadInt32();
            if (b.Kind == Texture)
                b.C = r.ReadUInt32();
            else if (b.Kind > Sampler)
                throw new NotSupportedException($"parameter binding kind {b.Kind}");
            blob.Bindings.Add(b);
        }
        if (r.BaseStream.Position != data.Length)
            throw new InvalidDataException($"{data.Length - r.BaseStream.Position} bytes after the parameter blob");
        return blob;
    }

    public byte[] Write()
    {
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        w.Write(Version);
        w.Write(Buffers.Count);
        foreach (var b in Buffers)
        {
            Text(w, b.Name);
            w.Write(b.Size);
            w.Write(b.Members.Count);
            foreach (var m in b.Members)
                WriteMember(w, m);
            w.Write(b.Structs.Count);
            foreach (var st in b.Structs)
            {
                Text(w, st.Name);
                w.Write(st.Index);
                w.Write(st.ArraySize);
                w.Write(st.Size);
                w.Write(st.Members.Count);
                foreach (var m in st.Members)
                    WriteMember(w, m);
            }
        }
        w.Write(Bindings.Count);
        foreach (var b in Bindings)
        {
            Text(w, b.Name);
            w.Write(b.Kind);
            w.Write(b.A);
            w.Write(b.B);
            if (b.Kind == Texture)
                w.Write(b.C);
        }
        return s.ToArray();
    }

    private static Member ReadMember(BinaryReader r) => new Member
    {
        Name = Text(r), Type = r.ReadInt32(), Rows = r.ReadInt32(), Columns = r.ReadInt32(), IsMatrix = r.ReadInt32(),
        ArraySize = r.ReadInt32(), Index = r.ReadInt32(),
    };

    private static void WriteMember(BinaryWriter w, Member m)
    {
        Text(w, m.Name);
        w.Write(m.Type);
        w.Write(m.Rows);
        w.Write(m.Columns);
        w.Write(m.IsMatrix);
        w.Write(m.ArraySize);
        w.Write(m.Index);
    }

    private static string Text(BinaryReader r)
    {
        var s = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
        r.BaseStream.Position = (r.BaseStream.Position + 3) & ~3;
        return s;
    }

    private static void Text(BinaryWriter w, string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        w.Write(bytes.Length);
        w.Write(bytes);
        w.Write(new byte[(4 - bytes.Length % 4) % 4]);
    }

    public ParamBlob Clone() => Read(Write());
}
