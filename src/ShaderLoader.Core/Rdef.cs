using System.Text;

namespace ShaderLoader;

// What a compiled program's RDEF chunk (resource definitions, shader model 4 and 5) says it binds: constant buffers with
// the variables the code reads, and every other resource by register. Read from the bytes, no D3DReflect.
public sealed class Rdef
{
    // D3D_SHADER_INPUT_TYPE
    public const int InputCBuffer = 0, InputTBuffer = 1, InputTexture = 2, InputSampler = 3, InputStructured = 5, InputByteAddress = 7;

    // D3D_SRV_DIMENSION
    public const int DimBuffer = 1, Dim2D = 4, Dim2DArray = 5, Dim2DMS = 6, Dim2DMSArray = 7, Dim3D = 8, DimCube = 9, DimCubeArray = 10;

    // D3D_SHADER_VARIABLE_CLASS and _TYPE
    public const int ClassScalar = 0, ClassVector = 1, ClassMatrixRows = 2, ClassMatrixColumns = 3, ClassObject = 4, ClassStruct = 5;
    public const int TypeBool = 1, TypeInt = 2, TypeFloat = 3, TypeUInt = 19;

    public sealed class Variable
    {
        public string Name;
        public int Offset, Size, Class, Type, Rows, Columns, Elements; // Elements: 0 for no array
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
        public int Type, Dimension, BindPoint, BindCount;
    }

    public readonly List<ConstantBuffer> Buffers = new List<ConstantBuffer>();
    public readonly List<Resource> Resources = new List<Resource>();

    public static Rdef Read(byte[] dxbc)
    {
        var (start, size) = Bytecode.Chunk(dxbc, "RDEF");
        if (start < 0)
            throw new InvalidOperationException("no RDEF chunk");
        int U32(int at) => BitConverter.ToInt32(dxbc, start + at);
        int U16(int at) => BitConverter.ToUInt16(dxbc, start + at);
        string Text(int at)
        {
            int p = start + at, e = p;
            while (dxbc[e] != 0)
                e++;
            return Encoding.UTF8.GetString(dxbc, p, e - p);
        }
        int major = dxbc[start + 17];
        int variableSize = major >= 5 ? 40 : 24;
        var rdef = new Rdef();
        int resources = U32(8), resourceAt = U32(12);
        for (int i = 0; i < resources; i++)
        {
            int at = resourceAt + 32 * i;
            rdef.Resources.Add(new Resource { Name = Text(U32(at)), Type = U32(at + 4), Dimension = U32(at + 12), BindPoint = U32(at + 20), BindCount = U32(at + 24) });
        }
        int buffers = U32(0), bufferAt = U32(4);
        for (int i = 0; i < buffers; i++)
        {
            int at = bufferAt + 24 * i;
            if (U32(at + 20) != 0) // D3D_CT_CBUFFER; structured buffers are listed too, as a buffer of their element
                continue;
            var b = new ConstantBuffer { Name = Text(U32(at)), Size = U32(at + 12) };
            foreach (var r in rdef.Resources)
            {
                if (r.Type == InputCBuffer && r.Name == b.Name)
                    b.BindPoint = r.BindPoint;
            }
            int count = U32(at + 4), first = U32(at + 8);
            for (int v = 0; v < count; v++)
            {
                int va = first + variableSize * v, type = U32(va + 16);
                b.Variables.Add(new Variable
                {
                    Name = Text(U32(va)),
                    Offset = U32(va + 4),
                    Size = U32(va + 8),
                    Class = U16(type),
                    Type = U16(type + 2),
                    Rows = U16(type + 4),
                    Columns = U16(type + 6),
                    Elements = U16(type + 8),
                });
            }
            rdef.Buffers.Add(b);
        }
        return rdef;
    }
}
