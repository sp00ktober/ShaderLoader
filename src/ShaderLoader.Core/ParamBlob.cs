namespace ShaderLoader;

internal enum BindingKind { Texture, ConstantBuffer, Buffer, Uav, Sampler }

// A parameter blob entry of Unity 2022.3's shader blob, read and written back byte for byte: the constant buffers a
// program uses with the members that are not in its pass's common parameters, and the bindings (textures, constant
// buffers, buffers, UAVs, samplers) by register. Docs: docs/unity-shader-format.md.
internal sealed class ParamBlob
{
    public sealed class Member
    {
        public string Name;
        public int Type, Rows, Columns, IsMatrix, ArraySize, Offset; // Type: 0 float, 1 int or uint; Offset: in bytes
    }

    public sealed class StructRecord
    {
        public string Name;
        public int Index, ArraySize, Size;
        public List<Member> Members = new List<Member>();
    }

    public sealed class BufferRecord
    {
        public string Name;
        public int Size;
        public List<Member> Members = new List<Member>();
        public List<StructRecord> Structs = new List<StructRecord>();
    }

    // Detail: texture: sampler slot or -1; buffers: array size; UAV: original slot; sampler: state.
    // Dimension: textures only, dimension << 1 | multisampled.
    public sealed class Binding
    {
        public string Name;
        public BindingKind Kind;
        public int Slot, Detail;
        public uint Dimension;
    }

    public int Version;
    public List<BufferRecord> Buffers = new List<BufferRecord>(); // the first is the base buffer, empty in practice
    public List<Binding> Bindings = new List<Binding>();

    public static ParamBlob Read(byte[] data)
    {
        var reader = new BinaryReader(new MemoryStream(data));
        var blob = new ParamBlob { Version = reader.ReadInt32() };
        int bufferCount = reader.ReadInt32();
        for (int i = 0; i < bufferCount; i++)
            blob.Buffers.Add(ReadBuffer(reader));
        int bindingCount = reader.ReadInt32();
        for (int i = 0; i < bindingCount; i++)
            blob.Bindings.Add(ReadBinding(reader));
        if (reader.BaseStream.Position != data.Length)
            throw new InvalidDataException($"{data.Length - reader.BaseStream.Position} bytes after the parameter blob");
        return blob;
    }

    public byte[] Write()
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write(Version);
        writer.Write(Buffers.Count);
        foreach (var buffer in Buffers)
            WriteBuffer(writer, buffer);
        writer.Write(Bindings.Count);
        foreach (var binding in Bindings)
            WriteBinding(writer, binding);
        return stream.ToArray();
    }

    public ParamBlob Clone() => Read(Write());

    private static BufferRecord ReadBuffer(BinaryReader reader)
    {
        var buffer = new BufferRecord { Name = reader.ReadAlignedString(), Size = reader.ReadInt32() };
        buffer.Members.AddRange(ReadMembers(reader));
        int structCount = reader.ReadInt32();
        for (int i = 0; i < structCount; i++)
        {
            var record = new StructRecord { Name = reader.ReadAlignedString(), Index = reader.ReadInt32(), ArraySize = reader.ReadInt32(), Size = reader.ReadInt32() };
            record.Members.AddRange(ReadMembers(reader));
            buffer.Structs.Add(record);
        }
        return buffer;
    }

    private static void WriteBuffer(BinaryWriter writer, BufferRecord buffer)
    {
        writer.WriteAlignedString(buffer.Name);
        writer.Write(buffer.Size);
        WriteMembers(writer, buffer.Members);
        writer.Write(buffer.Structs.Count);
        foreach (var record in buffer.Structs)
        {
            writer.WriteAlignedString(record.Name);
            writer.Write(record.Index);
            writer.Write(record.ArraySize);
            writer.Write(record.Size);
            WriteMembers(writer, record.Members);
        }
    }

    private static Binding ReadBinding(BinaryReader reader)
    {
        var binding = new Binding { Name = reader.ReadAlignedString(), Kind = (BindingKind)reader.ReadInt32() };
        binding.Slot = reader.ReadInt32();
        binding.Detail = reader.ReadInt32();
        if (binding.Kind == BindingKind.Texture)
            binding.Dimension = reader.ReadUInt32();
        else if (binding.Kind > BindingKind.Sampler)
            throw new NotSupportedException($"parameter binding kind {(int)binding.Kind}");
        return binding;
    }

    private static void WriteBinding(BinaryWriter writer, Binding binding)
    {
        writer.WriteAlignedString(binding.Name);
        writer.Write((int)binding.Kind);
        writer.Write(binding.Slot);
        writer.Write(binding.Detail);
        if (binding.Kind == BindingKind.Texture)
            writer.Write(binding.Dimension);
    }

    private static List<Member> ReadMembers(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        var members = new List<Member>(count);
        for (int i = 0; i < count; i++)
        {
            members.Add(new Member
            {
                Name = reader.ReadAlignedString(),
                Type = reader.ReadInt32(),
                Rows = reader.ReadInt32(),
                Columns = reader.ReadInt32(),
                IsMatrix = reader.ReadInt32(),
                ArraySize = reader.ReadInt32(),
                Offset = reader.ReadInt32(),
            });
        }
        return members;
    }

    private static void WriteMembers(BinaryWriter writer, List<Member> members)
    {
        writer.Write(members.Count);
        foreach (var member in members)
        {
            writer.WriteAlignedString(member.Name);
            writer.Write(member.Type);
            writer.Write(member.Rows);
            writer.Write(member.Columns);
            writer.Write(member.IsMatrix);
            writer.Write(member.ArraySize);
            writer.Write(member.Offset);
        }
    }
}
