using AssetsTools.NET;
using AssetsTools.NET.Extra;
using LZ4ps;
using USCSandbox.Processor;

namespace ShaderLoader;

// A shader's D3D11 programs in its LZ4 blob (Unity 2022.3 layout): read them, replace their DXBC, write the blob back.
public sealed class ShaderBlob
{
    private const int D3D11 = 4;
    private const int FirstD3D11Type = 15; // DX11VertexSM40
    private const int LastD3D11Type = 18;  // DX11PixelSM50
    private const int HeaderInts = 6;      // a sub-program entry starts with: version, type, four stats
    private static readonly string[] Stages = { "vs", "ps" };

    private readonly struct EntryPlace
    {
        public readonly int Offset, Length, Segment;

        public EntryPlace(int offset, int length, int segment)
        {
            Offset = offset;
            Length = length;
            Segment = segment;
        }
    }

    // A sub-program slot of a stage program: its tier, its position in the tier, its fields and its parameter entry.
    private readonly struct Slot
    {
        public readonly int Tier, Position, ParamBlob;
        public readonly AssetTypeValueField SubProgram;

        public Slot(int tier, int position, AssetTypeValueField subProgram, int paramBlob)
        {
            Tier = tier;
            Position = position;
            SubProgram = subProgram;
            ParamBlob = paramBlob;
        }

        public int BlobIndex => (int)SubProgram["m_BlobIndex"].AsUInt;
    }

    private readonly AssetTypeValueField _shader;
    private readonly int _platform;
    private readonly List<byte[]> _segments = new List<byte[]>();
    private readonly List<EntryPlace> _entries = new List<EntryPlace>();
    private readonly Dictionary<int, byte[]> _replaced = new Dictionary<int, byte[]>();
    // Entries that a program of one pass and stage now lists instead of the one it was read with.
    private readonly Dictionary<(int SubShader, int Pass, string Stage, int Index), int> _copiedTo = new Dictionary<(int, int, string, int), int>();

    public ShaderBlob(AssetTypeValueField shader)
    {
        _shader = shader;
        _platform = shader["platforms.Array"].Children.Select(c => c.AsInt).ToList().IndexOf(D3D11);
        if (_platform < 0)
            throw new InvalidOperationException("no D3D11 programs");
        byte[] blob = shader["compressedBlob.Array"].AsByteArray;
        uint[] offsets = SegmentValues("offsets"), packed = SegmentValues("compressedLengths"), unpacked = SegmentValues("decompressedLengths");
        for (int segment = 0; segment < offsets.Length; segment++)
            _segments.Add(LZ4Codec.Decode64(blob, (int)offsets[segment], (int)packed[segment], (int)unpacked[segment]));
        var reader = new BinaryReader(new MemoryStream(_segments[0]));
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
            _entries.Add(new EntryPlace(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()));
    }

    public int Count => _entries.Count;

    // The entry as it is now: replaced and added entries as they were set.
    public byte[] ReadEntry(int index)
    {
        if (_replaced.TryGetValue(index, out var current))
            return (byte[])current.Clone();
        var place = _entries[index];
        var bytes = new byte[place.Length];
        Array.Copy(_segments[place.Segment], place.Offset, bytes, 0, place.Length);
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
        foreach (var (subShader, passIndex, pass) in Passes())
        {
            if (pass["m_UseName"].AsString.Length > 0 || pass["m_Type"].AsInt == 2) // UsePass, GrabPass
                continue;
            var nameTable = pass["m_NameIndices.Array"].Children.ToDictionary(ni => ni["second"].AsInt, ni => ni["first"].AsString);
            string lightMode = pass["m_State"]["m_Tags"]["tags.Array"].Children
                .Where(t => t["first"].AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(t => t["second"].AsString).FirstOrDefault() ?? "";
            foreach (string stage in Stages)
            {
                var stageProgram = pass[StageField(stage)];
                var info = new SerializedProgramInfo(stageProgram, nameTable);
                var byIndex = new Dictionary<int, ShaderProgram>();
                foreach (var slot in Slots(stageProgram))
                {
                    int type = slot.SubProgram["m_GpuProgramType"].AsSByte;
                    if (type < FirstD3D11Type || type > LastD3D11Type)
                        continue;
                    if (!byIndex.TryGetValue(slot.BlobIndex, out var program))
                    {
                        program = ReadProgram(slot, subShader, passIndex, pass, stage, lightMode, info);
                        list.Add(byIndex[slot.BlobIndex] = program);
                    }
                    program.Tiers.Add(slot.Tier);
                    program.Uses.Add(new ProgramUse
                    {
                        SubShader = subShader,
                        Pass = passIndex,
                        Tier = slot.Tier,
                        Position = slot.Position,
                        Stage = stage,
                        Info = info,
                        ParamBlob = slot.ParamBlob,
                    });
                }
            }
        }
        return list;
    }

    // Puts dxbc in place of the entry's DXBC, after Unity's header, for every program that lists the entry.
    public void Replace(int index, byte[] dxbc) => _replaced[index] = WithDxbc(ReadEntry(index), dxbc);

    // Where the source's pass and stage list its program now, one use per tier that has it.
    public List<ProgramUse> UsesOf(ShaderProgram source)
    {
        int index = CurrentEntry(source);
        return Slots(StageProgram(source.SubShader, source.Pass, source.Stage))
            .Where(slot => slot.BlobIndex == index)
            .Select(slot => new ProgramUse
            {
                SubShader = source.SubShader,
                Pass = source.Pass,
                Stage = source.Stage,
                Tier = slot.Tier,
                Position = slot.Position,
                Info = source.Info,
                ParamBlob = slot.ParamBlob,
            })
            .ToList();
    }

    // Puts dxbc in place of the source program's DXBC, for this pass and stage only: in its entry when no other pass or stage
    // lists it, else in a copy that this pass and stage list from then on. Returns the entry.
    public int Replace(ShaderProgram source, byte[] dxbc)
    {
        int index = CurrentEntry(source);
        if (!IsListedElsewhere(source, index))
        {
            Replace(index, dxbc);
            return index;
        }
        int copy = AddEntry(WithDxbc(ReadEntry(index), dxbc), index);
        foreach (var use in UsesOf(source))
            SubProgramOf(use)["m_BlobIndex"].AsUInt = (uint)copy;
        _copiedTo[(source.SubShader, source.Pass, source.Stage, source.Index)] = copy;
        return copy;
    }

    // A new entry in the segment of the entry neighbor; returns its index.
    public int AddEntry(byte[] bytes, int neighbor)
    {
        int segment = _entries[neighbor].Segment;
        int offset = _entries.Where(e => e.Segment == segment).Max(e => e.Offset + e.Length);
        _entries.Add(new EntryPlace(offset, bytes.Length, segment));
        _replaced[_entries.Count - 1] = bytes;
        return _entries.Count - 1;
    }

    // Sets a tag of every sub shader, adding it where missing. Unity stores Queue and IgnoreProjector upper case and the
    // others as written; an existing tag is found whatever its case, and keeps its name.
    public void SetTag(string name, string value)
    {
        string stored = name.Equals("Queue", StringComparison.OrdinalIgnoreCase) || name.Equals("IgnoreProjector", StringComparison.OrdinalIgnoreCase)
            ? name.ToUpperInvariant() : name;
        foreach (var subShader in _shader["m_ParsedForm"]["m_SubShaders.Array"].Children)
        {
            var tags = subShader["m_Tags"]["tags.Array"];
            var tag = tags.Children.FirstOrDefault(t => t["first"].AsString.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (tag == null)
            {
                tag = ValueBuilder.DefaultValueFieldFromArrayTemplate(tags);
                tag["first"].AsString = stored;
                // A map: sorted by name.
                int at = tags.Children.FindIndex(t => string.CompareOrdinal(t["first"].AsString, stored) > 0);
                Insert(tags, at < 0 ? tags.Children.Count : at, tag);
            }
            tag["second"].AsString = value;
        }
    }

    // Makes the use list parameter entry index.
    public void SetParams(ProgramUse use, int index) =>
        StageProgram(use.SubShader, use.Pass, use.Stage)["m_ParameterBlobIndices.Array"][use.Tier]["Array"][use.Position].AsUInt = (uint)index;

    // A new program for the source's keywords plus added: the entry holds dxbc, and every tier of the source's pass and stage
    // that lists the source lists it too, with the parameter entry paramFor gives for that place. The shader's keyword table
    // gets the added keywords it lacks, and the stage's keyword state mask the indices of all of them. Returns the entry.
    public int AddVariant(ShaderProgram source, string[] added, byte[] dxbc, Func<ProgramUse, int> paramFor)
    {
        var indices = KeywordIndices(added);
        var keywords = source.Keywords.Concat(added).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToArray();
        if (keywords.Length != source.Keywords.Length + added.Length)
            throw new InvalidOperationException($"program {source.Index} has {string.Join(" ", added.Intersect(source.Keywords))} already");
        int current = CurrentEntry(source);
        int index = AddEntry(WithDxbc(WithKeywords(ReadEntry(current), keywords), dxbc), current);
        var stageProgram = StageProgram(source.SubShader, source.Pass, source.Stage);
        foreach (var use in UsesOf(source).OrderByDescending(u => u.Tier).ThenByDescending(u => u.Position))
            AddSlot(stageProgram, use, index, indices, paramFor);
        ExtendKeywordMask(stageProgram, indices);
        return index;
    }

    // Lays the entries out again in their segments' order and stores the platform's segments compressed.
    public void Write()
    {
        var parts = LayOutSegments();
        // The other platforms' segments stay as they are, after this one's.
        byte[] old = _shader["compressedBlob.Array"].AsByteArray;
        var blob = new MemoryStream();
        int platformCount = _shader["offsets.Array"].Children.Count;
        for (int platform = 0; platform < platformCount; platform++)
        {
            var offsets = _shader["offsets.Array"][platform]["Array"].Children;
            var packed = _shader["compressedLengths.Array"][platform]["Array"].Children;
            var unpacked = _shader["decompressedLengths.Array"][platform]["Array"].Children;
            for (int segment = 0; segment < offsets.Count; segment++)
            {
                byte[] data;
                if (platform == _platform)
                {
                    byte[] raw = parts[segment].ToArray();
                    data = LZ4Codec.Encode64(raw, 0, raw.Length);
                    unpacked[segment].AsUInt = (uint)raw.Length;
                }
                else
                {
                    data = new byte[packed[segment].AsUInt];
                    Array.Copy(old, offsets[segment].AsUInt, data, 0, data.Length);
                }
                offsets[segment].AsUInt = (uint)blob.Length;
                packed[segment].AsUInt = (uint)data.Length;
                blob.Write(data, 0, data.Length);
            }
        }
        _shader["compressedBlob.Array"].AsByteArray = blob.ToArray();
    }

    private uint[] SegmentValues(string name) => PlatformField(name).Children.Select(c => c.AsUInt).ToArray();

    private AssetTypeValueField PlatformField(string name) => _shader[name + ".Array"][_platform]["Array"];

    // Every sub shader's pass: its sub shader index, its index and its fields.
    private IEnumerable<(int SubShader, int Pass, AssetTypeValueField Fields)> Passes()
    {
        var subShaders = _shader["m_ParsedForm"]["m_SubShaders.Array"];
        for (int subShader = 0; subShader < subShaders.Children.Count; subShader++)
        {
            var passes = subShaders[subShader]["m_Passes.Array"];
            for (int pass = 0; pass < passes.Children.Count; pass++)
                yield return (subShader, pass, passes[pass]);
        }
    }

    private static string StageField(string stage) => stage == "vs" ? "progVertex" : "progFragment";

    private AssetTypeValueField StageProgram(int subShader, int pass, string stage) =>
        _shader["m_ParsedForm"]["m_SubShaders.Array"][subShader]["m_Passes.Array"][pass][StageField(stage)];

    private static IEnumerable<Slot> Slots(AssetTypeValueField stageProgram)
    {
        var tiers = stageProgram["m_PlayerSubPrograms.Array"];
        var paramTiers = stageProgram["m_ParameterBlobIndices.Array"];
        for (int tier = 0; tier < tiers.Children.Count; tier++)
        {
            var subPrograms = tiers[tier]["Array"];
            for (int position = 0; position < subPrograms.Children.Count; position++)
            {
                int paramBlob = tier < paramTiers.Children.Count && position < paramTiers[tier]["Array"].Children.Count
                    ? (int)paramTiers[tier]["Array"][position].AsUInt : -1;
                yield return new Slot(tier, position, subPrograms[position], paramBlob);
            }
        }
    }

    private AssetTypeValueField SubProgramOf(ProgramUse use) =>
        StageProgram(use.SubShader, use.Pass, use.Stage)["m_PlayerSubPrograms.Array"][use.Tier]["Array"][use.Position];

    // The program of a slot that lists a blob index for the first time, read from its entry.
    private ShaderProgram ReadProgram(Slot slot, int subShader, int pass, AssetTypeValueField passFields, string stage, string lightMode, SerializedProgramInfo info)
    {
        byte[] entry = ReadEntry(slot.BlobIndex);
        int start = ProgramStart(entry, out var keywords);
        return new ShaderProgram
        {
            Index = slot.BlobIndex,
            SubShader = subShader,
            Pass = pass,
            PassName = passFields["m_State"]["m_Name"].AsString,
            LightMode = lightMode,
            Stage = stage,
            Keywords = keywords,
            Info = info,
            Dxbc = Bytecode.FromProgramData(entry, start + 4, BitConverter.ToInt32(entry, start)),
            ParamBlob = slot.ParamBlob,
        };
    }

    // The entry the source's pass and stage list for it now.
    private int CurrentEntry(ShaderProgram source) =>
        _copiedTo.TryGetValue((source.SubShader, source.Pass, source.Stage, source.Index), out int copy) ? copy : source.Index;

    private bool IsListedElsewhere(ShaderProgram source, int index)
    {
        foreach (var (subShader, pass, fields) in Passes())
        {
            foreach (string stage in Stages)
            {
                if (subShader == source.SubShader && pass == source.Pass && stage == source.Stage)
                    continue;
                if (Slots(fields[StageField(stage)]).Any(slot => slot.BlobIndex == index))
                    return true;
            }
        }
        return false;
    }

    // The offset of the program data's size in a sub-program entry: the header, then the keywords.
    private static int ProgramStart(byte[] entry, out string[] keywords)
    {
        var reader = new BinaryReader(new MemoryStream(entry));
        reader.BaseStream.Position = HeaderInts * sizeof(int);
        keywords = new string[reader.ReadInt32()];
        for (int i = 0; i < keywords.Length; i++)
            keywords[i] = reader.ReadAlignedString();
        return (int)reader.BaseStream.Position;
    }

    private static byte[] WithDxbc(byte[] entry, byte[] dxbc)
    {
        int start = ProgramStart(entry, out _);
        int size = BitConverter.ToInt32(entry, start);
        int header = Bytecode.DxbcOffset(entry, start + 4, size);
        int end = start + 4 + ((size + 3) & ~3);
        int padding = (4 - (header + dxbc.Length) % 4) % 4;
        var stream = new MemoryStream();
        stream.Write(entry, 0, start);
        stream.Write(BitConverter.GetBytes(header + dxbc.Length), 0, 4);
        stream.Write(entry, start + 4, header);
        stream.Write(dxbc, 0, dxbc.Length);
        stream.Write(new byte[padding], 0, padding);
        stream.Write(entry, end, entry.Length - end);
        return stream.ToArray();
    }

    // The entry with another keyword list in its header.
    private static byte[] WithKeywords(byte[] entry, string[] keywords)
    {
        int start = ProgramStart(entry, out _);
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write(entry, 0, HeaderInts * sizeof(int));
        writer.Write(keywords.Length);
        foreach (string keyword in keywords)
            writer.WriteAlignedString(keyword);
        writer.Write(entry, start, entry.Length - start);
        return stream.ToArray();
    }

    // Inserts child into the array's fields and updates the array's length.
    private static void Insert(AssetTypeValueField array, int index, AssetTypeValueField child)
    {
        array.Children.Insert(index, child);
        array.AsArray = new AssetTypeArrayInfo(array.Children.Count);
    }

    // The index of each keyword in the shader's keyword table; a keyword the table lacks is appended to it and its flags.
    private List<ushort> KeywordIndices(string[] added)
    {
        var form = _shader["m_ParsedForm"];
        var names = form["m_KeywordNames.Array"];
        var flags = form["m_KeywordFlags.Array"];
        var indices = new List<ushort>();
        foreach (string keyword in added)
        {
            int at = names.Children.FindIndex(c => c.AsString == keyword);
            if (at < 0)
            {
                var name = ValueBuilder.DefaultValueFieldFromArrayTemplate(names);
                name.AsString = keyword;
                Insert(names, names.Children.Count, name);
                flags.AsByteArray = flags.AsByteArray.Concat(new byte[] { 0 }).ToArray();
                at = names.Children.Count - 1;
            }
            indices.Add((ushort)at);
        }
        return indices;
    }

    // A copy of the use's slot, right behind it, that lists the entry and has the added keywords besides its own.
    private static void AddSlot(AssetTypeValueField stageProgram, ProgramUse use, int entry, List<ushort> indices, Func<ProgramUse, int> paramFor)
    {
        var subPrograms = stageProgram["m_PlayerSubPrograms.Array"][use.Tier]["Array"];
        var copy = subPrograms[use.Position].Clone();
        var keywordIndices = copy["m_KeywordIndices.Array"].Children.Select(c => c.AsUShort).Concat(indices).OrderBy(k => k).ToList();
        if (subPrograms.Children.Any(c => c["m_KeywordIndices.Array"].Children.Select(k => k.AsUShort).SequenceEqual(keywordIndices)))
            throw new InvalidOperationException($"tier {use.Tier} lists a program for these keywords already");
        copy["m_BlobIndex"].AsUInt = (uint)entry;
        var copiedIndices = copy["m_KeywordIndices.Array"];
        copiedIndices.Children.Clear();
        foreach (ushort keywordIndex in keywordIndices)
            Insert(copiedIndices, copiedIndices.Children.Count, UShortChild(copiedIndices, keywordIndex));
        Insert(subPrograms, use.Position + 1, copy);
        var paramTiers = stageProgram["m_ParameterBlobIndices.Array"];
        if (use.Tier < paramTiers.Children.Count && use.ParamBlob >= 0)
        {
            var paramBlobs = paramTiers[use.Tier]["Array"];
            var paramCopy = paramBlobs[use.Position].Clone();
            paramCopy.AsUInt = (uint)paramFor(use);
            Insert(paramBlobs, use.Position + 1, paramCopy);
        }
    }

    // The stage's keyword state mask lists each of the indices, in order.
    private static void ExtendKeywordMask(AssetTypeValueField stageProgram, List<ushort> indices)
    {
        var mask = stageProgram["m_SerializedKeywordStateMask.Array"];
        foreach (ushort index in indices.Where(k => !mask.Children.Any(c => c.AsUShort == k)))
            Insert(mask, mask.Children.Count, UShortChild(mask, index));
        mask.Children.Sort((a, b) => a.AsUShort.CompareTo(b.AsUShort));
    }

    private static AssetTypeValueField UShortChild(AssetTypeValueField array, ushort value)
    {
        var child = ValueBuilder.DefaultValueFieldFromArrayTemplate(array);
        child.AsUShort = value;
        return child;
    }

    // The segments with the entries laid out again, the entry table at the start of the first.
    private MemoryStream[] LayOutSegments()
    {
        var parts = Enumerable.Range(0, _segments.Count).Select(_ => new MemoryStream()).ToArray();
        int tableSize = 4 + 12 * _entries.Count;
        parts[0].Write(new byte[tableSize], 0, tableSize);
        var placed = new EntryPlace[_entries.Count];
        foreach (int i in Enumerable.Range(0, _entries.Count).OrderBy(i => _entries[i].Segment).ThenBy(i => _entries[i].Offset))
        {
            byte[] bytes = ReadEntry(i);
            var part = parts[_entries[i].Segment];
            placed[i] = new EntryPlace((int)part.Length, bytes.Length, _entries[i].Segment);
            part.Write(bytes, 0, bytes.Length);
        }
        var table = new BinaryWriter(parts[0]);
        table.Seek(0, SeekOrigin.Begin);
        table.Write(_entries.Count);
        foreach (var place in placed)
        {
            table.Write(place.Offset);
            table.Write(place.Length);
            table.Write(place.Segment);
        }
        return parts;
    }
}
