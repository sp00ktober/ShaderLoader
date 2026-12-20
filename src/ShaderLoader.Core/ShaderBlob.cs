using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using LZ4ps;
using USCSandbox.Processor;

namespace ShaderLoader;

// One place a program is listed: a sub-program slot of a pass's stage in one graphics tier.
public sealed class ProgramUse
{
    public int SubShader, Pass, Tier, Position;
    public string Stage;                // vs or ps
    public int ParamBlob = -1;          // the slot's parameter entry, -1 if the tier lists none
    public SerializedProgramInfo Info;  // the pass's stage program: its common parameters and names
}

// One D3D11 vertex or pixel program of a shader: its blob entry and where the shader uses it. Identical programs of
// different passes share an entry; the fields below are those of the first place that lists it, Uses has them all.
public sealed class ShaderProgram
{
    public int Index;          // the blob entry
    public int SubShader, Pass;
    public string PassName, LightMode, Stage; // Stage: vs or ps
    public string[] Keywords;
    public byte[] Dxbc;
    public int ParamBlob = -1; // the entry with this program's parameters, if its tier lists one
    public List<int> Tiers = new List<int>(); // the graphics tiers that use the program
    public List<ProgramUse> Uses = new List<ProgramUse>();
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
    // Entries that a program of one pass and stage now lists instead of the one it was read with.
    private readonly Dictionary<(int SubShader, int Pass, string Stage, int Index), int> _moved = new Dictionary<(int, int, string, int), int>();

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

    // The entry as it is now: replaced and added entries as they were set.
    public byte[] Entry(int index)
    {
        if (_replaced.TryGetValue(index, out var current))
            return (byte[])current.Clone();
        var e = _entries[index];
        var bytes = new byte[e[1]];
        Array.Copy(_segments[e[2]], e[0], bytes, 0, e[1]);
        return bytes;
    }

    // Each D3D11 vertex and pixel program once per entry, in pass order. Programs of different passes that are the same
    // entry (Unity stores equal code once) come as the first place that lists it, with the uses of all.
    public List<ShaderProgram> Programs()
    {
        var byIndex = new Dictionary<int, ShaderProgram>();
        var list = new List<ShaderProgram>();
        foreach (var program in PassPrograms())
        {
            if (!byIndex.TryGetValue(program.Index, out var first))
            {
                list.Add(byIndex[program.Index] = program);
                continue;
            }
            first.Tiers.AddRange(program.Tiers);
            first.Uses.AddRange(program.Uses);
        }
        return list;
    }

    // Each D3D11 vertex and pixel program once per pass and stage, in pass order, with the tiers that list it there.
    public List<ShaderProgram> PassPrograms()
    {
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
                    var byIndex = new Dictionary<int, ShaderProgram>();
                    for (int t = 0; t < tiers.Children.Count; t++)
                    {
                        var subs = tiers[t]["Array"];
                        for (int i = 0; i < subs.Children.Count; i++)
                        {
                            int type = subs[i]["m_GpuProgramType"].AsSByte;
                            int index = (int)subs[i]["m_BlobIndex"].AsUInt;
                            if (type < 15 || type > 18) // DX11VertexSM40 .. DX11PixelSM50
                                continue;
                            int paramBlob = t < paramTiers.Children.Count && i < paramTiers[t]["Array"].Children.Count
                                ? (int)paramTiers[t]["Array"][i].AsUInt : -1;
                            if (!byIndex.TryGetValue(index, out var program))
                            {
                                var entry = Entry(index);
                                int start = ProgramStart(entry, out var keywords);
                                list.Add(byIndex[index] = program = new ShaderProgram
                                {
                                    Index = index,
                                    SubShader = s,
                                    Pass = p,
                                    PassName = pass["m_State"]["m_Name"].AsString,
                                    LightMode = lightMode,
                                    Stage = stage,
                                    Keywords = keywords,
                                    Info = info,
                                    Dxbc = Bytecode.FromProgramData(entry, start + 4, BitConverter.ToInt32(entry, start)),
                                    ParamBlob = paramBlob,
                                });
                            }
                            program.Tiers.Add(t);
                            program.Uses.Add(new ProgramUse { SubShader = s, Pass = p, Tier = t, Position = i, Stage = stage, Info = info, ParamBlob = paramBlob });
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

    // Puts dxbc in place of the entry's DXBC, after Unity's header, for every program that lists the entry.
    public void Replace(int index, byte[] dxbc) => _replaced[index] = WithDxbc(Entry(index), dxbc);

    // The entry the source's pass and stage list for it now.
    private int Current(ShaderProgram source) =>
        _moved.TryGetValue((source.SubShader, source.Pass, source.Stage, source.Index), out int moved) ? moved : source.Index;

    private AssetTypeValueField Slots(ShaderProgram source, string field) => StageProgram(source.SubShader, source.Pass, source.Stage)[field];

    // Where the source's pass and stage list its program now, one use per tier that has it.
    public List<ProgramUse> UsesOf(ShaderProgram source)
    {
        var uses = new List<ProgramUse>();
        var tiers = Slots(source, "m_PlayerSubPrograms.Array");
        var paramTiers = Slots(source, "m_ParameterBlobIndices.Array");
        int index = Current(source);
        for (int t = 0; t < tiers.Children.Count; t++)
        {
            var subs = tiers[t]["Array"];
            for (int i = 0; i < subs.Children.Count; i++)
            {
                if ((int)subs[i]["m_BlobIndex"].AsUInt == index)
                {
                    uses.Add(new ProgramUse
                    {
                        SubShader = source.SubShader,
                        Pass = source.Pass,
                        Stage = source.Stage,
                        Tier = t,
                        Position = i,
                        Info = source.Info,
                        ParamBlob = t < paramTiers.Children.Count && i < paramTiers[t]["Array"].Children.Count ? (int)paramTiers[t]["Array"][i].AsUInt : -1,
                    });
                }
            }
        }
        return uses;
    }

    // Puts dxbc in place of the source program's DXBC, for this pass and stage only: in its entry when no other pass or stage
    // lists it, else in a copy that this pass and stage list from then on. Returns the entry.
    public int Replace(ShaderProgram source, byte[] dxbc)
    {
        int index = Current(source);
        if (!SharedElsewhere(source, index))
        {
            Replace(index, dxbc);
            return index;
        }
        int copy = AddEntry(WithDxbc(Entry(index), dxbc), index);
        foreach (var use in UsesOf(source))
            Slot(use)["m_BlobIndex"].AsUInt = (uint)copy;
        _moved[(source.SubShader, source.Pass, source.Stage, source.Index)] = copy;
        return copy;
    }

    private bool SharedElsewhere(ShaderProgram source, int index)
    {
        var subshaders = _shader["m_ParsedForm"]["m_SubShaders.Array"];
        for (int s = 0; s < subshaders.Children.Count; s++)
        {
            var passes = subshaders[s]["m_Passes.Array"];
            for (int p = 0; p < passes.Children.Count; p++)
            {
                foreach (var stage in new[] { "vs", "ps" })
                {
                    if (s == source.SubShader && p == source.Pass && stage == source.Stage)
                        continue;
                    foreach (var tier in StageProgram(s, p, stage)["m_PlayerSubPrograms.Array"].Children)
                    {
                        if (tier["Array"].Children.Any(c => (int)c["m_BlobIndex"].AsUInt == index))
                            return true;
                    }
                }
            }
        }
        return false;
    }

    private AssetTypeValueField Slot(ProgramUse use) =>
        StageProgram(use.SubShader, use.Pass, use.Stage)["m_PlayerSubPrograms.Array"][use.Tier]["Array"][use.Position];

    private static byte[] WithDxbc(byte[] entry, byte[] dxbc)
    {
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
        return w.ToArray();
    }

    // The entry with another keyword list in its header.
    private static byte[] WithKeywords(byte[] entry, string[] keywords)
    {
        int start = ProgramStart(entry, out _);
        var w = new BinaryWriter(new MemoryStream());
        w.Write(entry, 0, 6 * 4);
        w.Write(keywords.Length);
        foreach (var k in keywords)
        {
            var bytes = Encoding.UTF8.GetBytes(k);
            w.Write(bytes.Length);
            w.Write(bytes);
            w.Write(new byte[(4 - bytes.Length % 4) % 4]);
        }
        w.Write(entry, start, entry.Length - start);
        return ((MemoryStream)w.BaseStream).ToArray();
    }

    // A new entry in the segment of entry like; returns its index.
    public int AddEntry(byte[] bytes, int like)
    {
        int segment = _entries[like][2];
        int offset = _entries.Where(e => e[2] == segment).Max(e => e[0] + e[1]);
        _entries.Add(new[] { offset, bytes.Length, segment });
        _replaced[_entries.Count - 1] = bytes;
        return _entries.Count - 1;
    }

    private AssetTypeValueField StageProgram(int subShader, int pass, string stage) =>
        _shader["m_ParsedForm"]["m_SubShaders.Array"][subShader]["m_Passes.Array"][pass][stage == "vs" ? "progVertex" : "progFragment"];

    // Makes the use list parameter entry index.
    // Sets a tag of every sub shader, adding it where missing. Unity stores Queue and IgnoreProjector upper case and the
    // others as written; an existing tag is found whatever its case, and keeps its name.
    public void SetTag(string name, string value)
    {
        string stored = name.Equals("Queue", StringComparison.OrdinalIgnoreCase) || name.Equals("IgnoreProjector", StringComparison.OrdinalIgnoreCase)
            ? name.ToUpperInvariant() : name;
        foreach (var sub in _shader["m_ParsedForm"]["m_SubShaders.Array"].Children)
        {
            var tags = sub["m_Tags"]["tags.Array"];
            var tag = tags.Children.FirstOrDefault(t => t["first"].AsString.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (tag == null)
            {
                tag = ValueBuilder.DefaultValueFieldFromArrayTemplate(tags);
                tag["first"].AsString = stored;
                // A map: sorted by name.
                int at = tags.Children.FindIndex(t => string.CompareOrdinal(t["first"].AsString, stored) > 0);
                tags.Children.Insert(at < 0 ? tags.Children.Count : at, tag);
                tags.AsArray = new AssetTypeArrayInfo(tags.Children.Count);
            }
            tag["second"].AsString = value;
        }
    }

    public void SetParams(ProgramUse use, int index) =>
        StageProgram(use.SubShader, use.Pass, use.Stage)["m_ParameterBlobIndices.Array"][use.Tier]["Array"][use.Position].AsUInt = (uint)index;

    // A new program for the source's keywords plus added: the entry holds dxbc, and every tier of the source's pass and stage
    // that lists the source lists it too, with the parameter entry paramFor gives for that place. The shader's keyword table
    // gets the added keywords it lacks, and the stage's keyword state mask the indices of all of them. Returns the entry.
    public int AddVariant(ShaderProgram source, string[] added, byte[] dxbc, Func<ProgramUse, int> paramFor)
    {
        var form = _shader["m_ParsedForm"];
        var names = form["m_KeywordNames.Array"];
        var flags = form["m_KeywordFlags.Array"];
        var indices = new List<ushort>();
        foreach (var keyword in added)
        {
            int at = names.Children.FindIndex(c => c.AsString == keyword);
            if (at < 0)
            {
                var name = ValueBuilder.DefaultValueFieldFromArrayTemplate(names);
                name.AsString = keyword;
                names.Children.Add(name);
                names.AsArray = new AssetTypeArrayInfo(names.Children.Count);
                flags.AsByteArray = flags.AsByteArray.Concat(new byte[] { 0 }).ToArray();
                at = names.Children.Count - 1;
            }
            indices.Add((ushort)at);
        }
        var keywords = source.Keywords.Concat(added).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToArray();
        if (keywords.Length != source.Keywords.Length + added.Length)
            throw new InvalidOperationException($"program {source.Index} has {string.Join(" ", added.Intersect(source.Keywords))} already");
        int current = Current(source);
        int index = AddEntry(WithDxbc(WithKeywords(Entry(current), keywords), dxbc), current);

        var stage = StageProgram(source.SubShader, source.Pass, source.Stage);
        var tiers = stage["m_PlayerSubPrograms.Array"];
        var paramTiers = stage["m_ParameterBlobIndices.Array"];
        foreach (var use in UsesOf(source).OrderByDescending(u => u.Tier).ThenByDescending(u => u.Position))
        {
            var subs = tiers[use.Tier]["Array"];
            var sub = subs[use.Position].Clone();
            var slotKeywords = sub["m_KeywordIndices.Array"].Children.Select(c => c.AsUShort).Concat(indices).OrderBy(k => k).ToList();
            if (subs.Children.Any(c => c["m_KeywordIndices.Array"].Children.Select(k => k.AsUShort).SequenceEqual(slotKeywords)))
                throw new InvalidOperationException($"tier {use.Tier} lists a program for these keywords already");
            sub["m_BlobIndex"].AsUInt = (uint)index;
            var slot = sub["m_KeywordIndices.Array"];
            slot.Children.Clear();
            foreach (var k in slotKeywords)
            {
                var child = ValueBuilder.DefaultValueFieldFromArrayTemplate(slot);
                child.AsUShort = k;
                slot.Children.Add(child);
            }
            slot.AsArray = new AssetTypeArrayInfo(slot.Children.Count);
            subs.Children.Insert(use.Position + 1, sub);
            subs.AsArray = new AssetTypeArrayInfo(subs.Children.Count);
            if (use.Tier < paramTiers.Children.Count && use.ParamBlob >= 0)
            {
                var ps = paramTiers[use.Tier]["Array"];
                var p = ps[use.Position].Clone();
                p.AsUInt = (uint)paramFor(use);
                ps.Children.Insert(use.Position + 1, p);
                ps.AsArray = new AssetTypeArrayInfo(ps.Children.Count);
            }
        }

        var mask = stage["m_SerializedKeywordStateMask.Array"];
        foreach (var k in indices.Where(k => !mask.Children.Any(c => c.AsUShort == k)))
        {
            var child = ValueBuilder.DefaultValueFieldFromArrayTemplate(mask);
            child.AsUShort = k;
            mask.Children.Add(child);
        }
        mask.Children.Sort((a, b) => a.AsUShort.CompareTo(b.AsUShort));
        mask.AsArray = new AssetTypeArrayInfo(mask.Children.Count);
        return index;
    }

    // Lays the entries out again in their segments' order and stores the platform's segments compressed.
    public void Write()
    {
        var parts = Enumerable.Range(0, _segments.Count).Select(_ => new MemoryStream()).ToArray();
        parts[0].Write(new byte[4 + 12 * _entries.Count], 0, 4 + 12 * _entries.Count);
        var placed = new int[_entries.Count][];
        foreach (int i in Enumerable.Range(0, _entries.Count).OrderBy(i => _entries[i][2]).ThenBy(i => _entries[i][0]))
        {
            var bytes = Entry(i);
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
