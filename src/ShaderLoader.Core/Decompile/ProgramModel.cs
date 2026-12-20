using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Decompile;

// What the printer and the graph know of a program's constant buffers, resources and signatures.
internal sealed class CBufferMember
{
    public string Name = "";
    public ScalarType Type;
    public bool Matrix;
    public int Rows, Columns, ArraySize, Start; // Start in bytes
    public bool RawRows; // indexed by a register: declared as float4 rows

    public int ComponentCount => Rows * Columns;
    public int Registers => Matrix ? Columns : 1; // per element
    public int Count => ArraySize == 0 ? 1 : ArraySize;
    public int End => Start + 16 * Registers * (Count - 1) + (Matrix ? 16 * Columns : 4 * ComponentCount);
}

internal sealed class CBuffer
{
    public int Slot, Size;
    public string Name = "";
    public List<CBufferMember> Members = new List<CBufferMember>();
    public bool Raw; // no Unity parameters: cb<slot>[size]
}

internal sealed class BoundResource
{
    public int Slot;
    public string Name = "";
    public ResourceDimension Dimension;
    public ScalarType ReturnType = ScalarType.Float;
    public int Stride; // structured
    public int Samples;
}

internal sealed class SignatureElement
{
    public string Semantic = "";
    public string Variable = "";
    public int SysValue, Register, Mask, Format; // Format: 1 uint, 2 int, 3 float
    public string Interpolation = "";
    public int[] Components => Enumerable.Range(0, 4).Where(HasComponent).ToArray();
    public int FirstComponent => Mask == 0 ? 0 : Components[0];
    public int Width => Components.Length;
    public string ComponentText => Swizzle(Components);
    public bool IsFrontFace => SysValue == 9;
    public ScalarType Type => IsFrontFace || Format == 1 ? ScalarType.UInt : Format == 2 ? ScalarType.Int : ScalarType.Float;

    public bool HasComponent(int component) => (Mask >> component & 1) == 1;
}

// Where one component of a constant buffer read lives: the member and its component, or a gap (Member null).
internal struct CBufferComponent
{
    public CBufferMember Member;
    public string Base, Swizzle; // the member (or its element or row) and the swizzle text of this component
    public ScalarType Type;
    public int MemberComponent; // the component's position in the member in dwords, -1 when the row is relative
}
