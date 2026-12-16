using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using LZ4ps;
using USCSandbox.Processor;

namespace ShaderLoader;

// One D3D11 vertex or pixel program of a shader: its blob entry and where the shader uses it.
public sealed class ShaderProgram
{
    public int Index;          // the blob entry
    public int SubShader, Pass;
    public string PassName, LightMode, Stage; // Stage: vs or ps
    public string[] Keywords;
    public byte[] Dxbc;
    public int ParamBlob = -1; // the entry with this program's parameters, if its tier lists one
    public List<int> Tiers = new List<int>(); // the graphics tiers that use the program
    public SerializedProgramInfo Info; // the pass's stage program: its bindings and names
    public string Target => Bytecode.Target(Dxbc);
    public bool Strict => Bytecode.Strict(Dxbc);
    public string Hash => Bytecode.Hash(Dxbc);
}

// A shader's D3D11 programs in its LZ4 blob (Unity 2022.3 layout): read them, replace their DXBC, write the blob back.
public sealed class ShaderBlob
{
    private const int D3D11 = 4;
    private readonly AssetTypeValueField _shader;
    private readonly int _platform;
    private readonly List<byte[]> _segments = new List<byte[]>();
    private readonly List<int[]> _entries = new List<int[]>(); // offset, length, segment
    private readonly Dictionary<int, byte[]> _replaced = new Dictionary<int, byte[]>();

    public ShaderBlob(AssetTypeValueField shader)
    {
        _shader = shader;
        _platform = shader["platforms.Array"].Children.Select(c => c.AsInt).ToList().IndexOf(D3D11);
        if (_platform < 0)
            throw new InvalidOperationException("no D3D11 programs");
        byte[] blob = shader["compressedBlob.Array"].AsByteArray;
        uint[] offsets = Values("offsets"), packed = Values("compressedLengths"), unpacked = Values("decompressedLengths");
        for (int s = 0; s < offsets.Length; s++)
            _segments.Add(LZ4Codec.Decode64(blob, (int)offsets[s], (int)packed[s], (int)unpacked[s]));
        var r = new BinaryReader(new MemoryStream(_segments[0]));
        int count = r.ReadInt32();
        for (int i = 0; i < count; i++)
            _entries.Add(new[] { r.ReadInt32(), r.ReadInt32(), r.ReadInt32() });
    }

    private uint[] Values(string name) => Field(name).Children.Select(c => c.AsUInt).ToArray();

    private AssetTypeValueField Field(string name) => _shader[name + ".Array"][_platform]["Array"];

    public int Count => _entries.Count;

    public byte[] Entry(int index)
    {
        var e = _entries[index];
        var bytes = new byte[e[1]];
        Array.Copy(_segments[e[2]], e[0], bytes, 0, e[1]);
        return bytes;
    }

    // Each D3D11 vertex and pixel program once, in pass order, with the tiers that share it.
    public List<ShaderProgram> Programs()
    {
        var byIndex = new Dictionary<int, ShaderProgram>();
        var list = new List<ShaderProgram>();
        var subshaders = _shader["m_ParsedForm"]["m_SubShaders.Array"];
        for (int s = 0; s < subshaders.Children.Count; s++)
        {
            var passes = subshaders[s]["m_Passes.Array"];
            for (int p = 0; p < passes.Children.Count; p++)
            {
                var pass = passes[p];
                if (pass["m_UseName"].AsString.Length > 0 || pass["m_Type"].AsInt == 2) // UsePass, GrabPass
                    continue;
                var nameTable = pass["m_NameIndices.Array"].Children.ToDictionary(ni => ni["second"].AsInt, ni => ni["first"].AsString);
                string lightMode = pass["m_State"]["m_Tags"]["tags.Array"].Children
                    .Where(t => t["first"].AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(t => t["second"].AsString).FirstOrDefault() ?? "";
                foreach (var (field, stage) in new[] { ("progVertex", "vs"), ("progFragment", "ps") })
                {
                    var stageProgram = pass[field];
                    var info = new SerializedProgramInfo(stageProgram, nameTable);
                    var tiers = stageProgram["m_PlayerSubPrograms.Array"];
                    var paramTiers = stageProgram["m_ParameterBlobIndices.Array"];
                    for (int t = 0; t < tiers.Children.Count; t++)
                    {
                        var subs = tiers[t]["Array"];
                        for (int i = 0; i < subs.Children.Count; i++)
                        {
                            int type = subs[i]["m_GpuProgramType"].AsSByte;
                            int index = (int)subs[i]["m_BlobIndex"].AsUInt;
                            if (type < 15 || type > 18) // DX11VertexSM40 .. DX11PixelSM50
                                continue;
                            if (!byIndex.TryGetValue(index, out var program))
                            {
                                var entry = Entry(index);
                                int start = ProgramStart(entry, out var keywords);
                                list.Add(byIndex[index] = program = new ShaderProgram
                                {
                                    Index = index, SubShader = s, Pass = p, PassName = pass["m_State"]["m_Name"].AsString,
                                    LightMode = lightMode, Stage = stage, Keywords = keywords, Info = info,
                                    Dxbc = Bytecode.FromProgramData(entry, start + 4, BitConverter.ToInt32(entry, start)),
                                    ParamBlob = t < paramTiers.Children.Count && i < paramTiers[t]["Array"].Children.Count
                                        ? (int)paramTiers[t]["Array"][i].AsUInt : -1,
                                });
                            }
                            program.Tiers.Add(t);
                        }
                    }
                }
            }
        }
        return list;
    }

    // The offset of the program data's size in a sub-program entry: version, type, four stats, then the keywords.
    private static int ProgramStart(byte[] entry, out string[] keywords)
    {
        var r = new BinaryReader(new MemoryStream(entry));
        r.BaseStream.Position = 6 * 4;
        keywords = new string[r.ReadInt32()];
        for (int i = 0; i < keywords.Length; i++)
        {
            keywords[i] = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
            r.BaseStream.Position = (r.BaseStream.Position + 3) & ~3;
        }
        return (int)r.BaseStream.Position;
    }

    // Puts dxbc in place of the entry's DXBC, after Unity's header.
    public void Replace(int index, byte[] dxbc)
    {
        var entry = Entry(index);
        int start = ProgramStart(entry, out _);
        int size = BitConverter.ToInt32(entry, start);
        int header = Bytecode.DxbcOffset(entry, start + 4, size);
        int end = start + 4 + ((size + 3) & ~3);
        var w = new MemoryStream();
        w.Write(entry, 0, start);
        w.Write(BitConverter.GetBytes(header + dxbc.Length), 0, 4);
        w.Write(entry, start + 4, header);
        w.Write(dxbc, 0, dxbc.Length);
        w.Write(new byte[(4 - (header + dxbc.Length) % 4) % 4], 0, (4 - (header + dxbc.Length) % 4) % 4);
        w.Write(entry, end, entry.Length - end);
        _replaced[index] = w.ToArray();
    }

    // Lays the entries out again in their segments' order and stores the platform's segments compressed.
    public void Write()
    {
        var parts = Enumerable.Range(0, _segments.Count).Select(_ => new MemoryStream()).ToArray();
        parts[0].Write(new byte[4 + 12 * _entries.Count], 0, 4 + 12 * _entries.Count);
        var placed = new int[_entries.Count][];
        foreach (int i in Enumerable.Range(0, _entries.Count).OrderBy(i => _entries[i][2]).ThenBy(i => _entries[i][0]))
        {
            var bytes = _replaced.TryGetValue(i, out var b) ? b : Entry(i);
            var part = parts[_entries[i][2]];
            placed[i] = new[] { (int)part.Length, bytes.Length, _entries[i][2] };
            part.Write(bytes, 0, bytes.Length);
        }
        var table = new BinaryWriter(parts[0]);
        table.Seek(0, SeekOrigin.Begin);
        table.Write(_entries.Count);
        foreach (var e in placed)
        {
            table.Write(e[0]);
            table.Write(e[1]);
            table.Write(e[2]);
        }

        // The other platforms' segments stay as they are, after this one's.
        byte[] old = _shader["compressedBlob.Array"].AsByteArray;
        var blob = new MemoryStream();
        var platforms = _shader["offsets.Array"].Children.Count;
        for (int p = 0; p < platforms; p++)
        {
            var offsets = _shader["offsets.Array"][p]["Array"].Children;
            var packed = _shader["compressedLengths.Array"][p]["Array"].Children;
            var unpacked = _shader["decompressedLengths.Array"][p]["Array"].Children;
            for (int s = 0; s < offsets.Count; s++)
            {
                byte[] data;
                if (p == _platform)
                {
                    var raw = parts[s].ToArray();
                    data = LZ4Codec.Encode64(raw, 0, raw.Length);
                    unpacked[s].AsUInt = (uint)raw.Length;
                }
                else
                {
                    data = new byte[packed[s].AsUInt];
                    Array.Copy(old, offsets[s].AsUInt, data, 0, data.Length);
                }
                offsets[s].AsUInt = (uint)blob.Length;
                packed[s].AsUInt = (uint)data.Length;
                blob.Write(data, 0, data.Length);
            }
        }
        _shader["compressedBlob.Array"].AsByteArray = blob.ToArray();
    }
}
