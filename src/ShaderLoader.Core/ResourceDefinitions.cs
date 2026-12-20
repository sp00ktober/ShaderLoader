using System.Text;

namespace ShaderLoader;

// D3D_SHADER_INPUT_TYPE, the members that are used.
internal enum InputType { ConstantBuffer = 0, Texture = 2, Sampler = 3, Structured = 5, ByteAddress = 7 }

// D3D_SRV_DIMENSION, the members that are used.
internal enum ViewDimension { Buffer = 1, Texture2D = 4, Texture2DArray = 5, Texture2DMultisampled = 6, Texture3D = 8, Cube = 9, CubeArray = 10 }

// D3D_SHADER_VARIABLE_CLASS, the members that are used.
internal enum VariableClass { Scalar = 0, Vector = 1, MatrixRows = 2, MatrixColumns = 3 }

// D3D_SHADER_VARIABLE_TYPE, the members that are used.
internal enum VariableType { Int = 2, Float = 3, UInt = 19 }

// What a compiled program's RDEF chunk (resource definitions, shader model 4 and 5) says it binds: constant buffers with
// the variables the code reads, and every other resource by register. Read from the bytes, no D3DReflect.
internal sealed class ResourceDefinitions
{
    public sealed class Variable
    {
        public string Name;
        public int Offset, Size, Rows, Columns, Elements; // Elements: 0 for no array
        public VariableClass Class;
        public VariableType Type;
    }

    public sealed class ConstantBuffer
    {
        public string Name;
        public int Size, BindPoint;
        public List<Variable> Variables = new List<Variable>();
    }

    public sealed class Resource
    {
        public string Name;
        public int BindPoint, BindCount;
        public InputType Type;
        public ViewDimension Dimension;
    }

    public readonly List<ConstantBuffer> Buffers = new List<ConstantBuffer>();
    public readonly List<Resource> Resources = new List<Resource>();

    public static ResourceDefinitions Read(byte[] dxbc)
    {
        int start = Bytecode.Chunk(dxbc, "RDEF").Offset;
        if (start < 0)
            throw new InvalidOperationException("no RDEF chunk");
        var chunk = new ChunkReader(dxbc, start);
        var definitions = new ResourceDefinitions();
        int resourceCount = chunk.Int32At(8), resourcesAt = chunk.Int32At(12);
        for (int i = 0; i < resourceCount; i++)
            definitions.Resources.Add(ReadResource(chunk, resourcesAt + 32 * i));
        int bufferCount = chunk.Int32At(0), buffersAt = chunk.Int32At(4);
        int variableSize = dxbc[start + 17] >= 5 ? 40 : 24; // the major version of the chunk
        for (int i = 0; i < bufferCount; i++)
        {
            int bufferAt = buffersAt + 24 * i;
            if (chunk.Int32At(bufferAt + 20) != 0) // D3D_CT_CBUFFER; structured buffers are listed too, as a buffer of their element
                continue;
            definitions.Buffers.Add(ReadBuffer(chunk, bufferAt, variableSize, definitions.Resources));
        }
        return definitions;
    }

    private static Resource ReadResource(ChunkReader chunk, int at) => new Resource
    {
        Name = chunk.TextAt(chunk.Int32At(at)),
        Type = (InputType)chunk.Int32At(at + 4),
        Dimension = (ViewDimension)chunk.Int32At(at + 12),
        BindPoint = chunk.Int32At(at + 20),
        BindCount = chunk.Int32At(at + 24),
    };

    private static ConstantBuffer ReadBuffer(ChunkReader chunk, int at, int variableSize, List<Resource> resources)
    {
        var buffer = new ConstantBuffer { Name = chunk.TextAt(chunk.Int32At(at)), Size = chunk.Int32At(at + 12) };
        foreach (var resource in resources)
        {
            if (resource.Type == InputType.ConstantBuffer && resource.Name == buffer.Name)
                buffer.BindPoint = resource.BindPoint;
        }
        int variableCount = chunk.Int32At(at + 4), firstVariableAt = chunk.Int32At(at + 8);
        for (int i = 0; i < variableCount; i++)
        {
            int variableAt = firstVariableAt + variableSize * i;
            int typeAt = chunk.Int32At(variableAt + 16);
            buffer.Variables.Add(new Variable
            {
                Name = chunk.TextAt(chunk.Int32At(variableAt)),
                Offset = chunk.Int32At(variableAt + 4),
                Size = chunk.Int32At(variableAt + 8),
                Class = (VariableClass)chunk.UInt16At(typeAt),
                Type = (VariableType)chunk.UInt16At(typeAt + 2),
                Rows = chunk.UInt16At(typeAt + 4),
                Columns = chunk.UInt16At(typeAt + 6),
                Elements = chunk.UInt16At(typeAt + 8),
            });
        }
        return buffer;
    }

    // Reads at offsets from the start of the chunk's data.
    private readonly struct ChunkReader
    {
        private readonly byte[] _dxbc;
        private readonly int _start;

        public ChunkReader(byte[] dxbc, int start)
        {
            _dxbc = dxbc;
            _start = start;
        }

        public int Int32At(int at) => BitConverter.ToInt32(_dxbc, _start + at);

        public int UInt16At(int at) => BitConverter.ToUInt16(_dxbc, _start + at);

        public string TextAt(int at)
        {
            int begin = _start + at, end = begin;
            while (_dxbc[end] != 0)
                end++;
            return Encoding.UTF8.GetString(_dxbc, begin, end - begin);
        }
    }
}
