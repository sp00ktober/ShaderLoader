using System.Globalization;
using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using USCSandbox.Processor;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;

namespace ShaderLoader.Decompile;

// A D3D11 program as HLSL that compiles back to the same interface: the signatures, and the constant buffers,
// textures, samplers and buffers at their registers, named from Unity's parameters. Registers hold bits, as in the
// bytecode: each instruction reads its operands as its own type (asfloat, asint, asuint) and stores bits.
public partial class DxbcToHlsl
{
    internal enum T { F, I, U }

    internal sealed class Member
    {
        public string Name = "";
        public T Type;
        public bool Matrix;
        public int Rows, Columns, ArraySize, Start; // Start in bytes
        public bool RawRows; // indexed by a register: declared as float4 rows

        public int Dim => Rows * Columns;
        public int Registers => Matrix ? Columns : 1; // per element
        public int Count => ArraySize == 0 ? 1 : ArraySize;
        public int End => Start + 16 * Registers * (Count - 1) + (Matrix ? 16 * Columns : 4 * Dim);
    }

    internal sealed class CBuffer
    {
        public int Slot, Size;
        public string Name = "";
        public List<Member> Members = new List<Member>();
        public bool Raw; // no Unity parameters: cb<slot>[size]
    }

    internal sealed class Resource
    {
        public int Slot;
        public string Name = "";
        public ResourceDimension Dim;
        public T Return = T.F;
        public int Stride; // structured
        public int Samples;
    }

    internal sealed class Element
    {
        public string Semantic = "";
        public string Var = "";
        public int SysValue, Register, Mask, Format; // Format: 1 uint, 2 int, 3 float
        public string Interpolation = "";
        public int First => Mask == 0 ? 0 : LowBit(Mask);
        public int Width => PopCount(Mask);
    }

    private static readonly string[] Swz = { "x", "y", "z", "w" };
    private static readonly HashSet<string> Reserved = new HashSet<string>
    {
        "sample", "point", "line", "triangle", "texture", "sampler", "in", "out", "inout", "linear", "centroid",
        "precise", "shared", "static", "uniform", "vector", "matrix", "string", "pass", "technique", "compile",
        "register", "packoffset", "main", "run", "msk", "icb", "half", "double", "dword", "row_major", "column_major",
    };

    private readonly DirectXCompiledShader _dx;
    private readonly ShaderParams _params;
    private readonly SHDR _shdr;
    private readonly Dictionary<int, CBuffer> _cbs = new Dictionary<int, CBuffer>();
    private readonly Dictionary<int, Resource> _res = new Dictionary<int, Resource>();
    private readonly Dictionary<int, (string Name, bool Comparison)> _samplers = new Dictionary<int, (string, bool)>();
    private readonly Dictionary<int, (int Count, int Components)> _xtemps = new Dictionary<int, (int, int)>();
    private readonly Dictionary<int, string> _interp = new Dictionary<int, string>();
    private readonly List<Element> _inputs = new List<Element>();
    private readonly List<Element> _outputs = new List<Element>();
    private readonly HashSet<string> _used = new HashSet<string>();
    private uint[] _icb = new uint[0];
    private int _temps;
    private int _flags;
    private readonly StringBuilder _body = new StringBuilder();
    private int _indent = 1;
    private bool _prepared;
    private IWriteHooks _hooks;
    private int _cur;
    private SHDRInstruction _curInst;
    private readonly Dictionary<string, string> _operandTemps = new Dictionary<string, string>();

    // The compile target, e.g. ps_5_0.
    public string Target { get; }

    // The bytecode was built without refactoringAllowed: compile with IEEE strictness.
    public bool Strict => (_flags & 1) == 0;

    public DxbcToHlsl(DirectXCompiledShader dx, ShaderParams param)
    {
        _dx = dx;
        _params = param;
        _shdr = dx.Shdr;
        string stage = _shdr.shaderType switch
        {
            DxType.Vertex => "vs",
            DxType.Pixel => "ps",
            DxType.Geometry => "gs",
            DxType.Hull => "hs",
            DxType.Domain => "ds",
            _ => "cs",
        };
        Target = $"{stage}_{_shdr.majorVersion}_{_shdr.minorVersion}";
    }

    // Reads the declarations and signatures; the graph and Write both need them. Idempotent.
    internal void Prepare()
    {
        if (_prepared)
        {
            return;
        }
        _prepared = true;
        ReadDeclarations();
        ReadSignatures();
        MarkRawRows();
    }

    public string Write() => Write(null);

    // The HLSL; hooks (the edits of one program) change what is printed, null prints the game's code.
    public string Write(IWriteHooks hooks)
    {
        Prepare();
        _hooks = hooks;
        _body.Clear();
        _indent = 1;
        var shdr = _shdr.shaderInstructions;
        for (int i = 0; i < shdr.Count; i++)
        {
            if (!SHDRInstruction.IsDeclaration(shdr[i].opcode))
            {
                _cur = i;
                _curInst = shdr[i];
                _operandTemps.Clear();
                Emit(shdr[i]);
                Lines(hooks?.After(i));
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("uint msk(bool b) { return b ? 0xffffffffu : 0u; }");
        sb.AppendLine("uint2 msk(bool2 b) { return b ? uint2(0xffffffffu, 0xffffffffu) : uint2(0u, 0u); }");
        sb.AppendLine("uint3 msk(bool3 b) { return b ? uint3(0xffffffffu, 0xffffffffu, 0xffffffffu) : uint3(0u, 0u, 0u); }");
        sb.AppendLine("uint4 msk(bool4 b) { return b ? uint4(0xffffffffu, 0xffffffffu, 0xffffffffu, 0xffffffffu) : uint4(0u, 0u, 0u, 0u); }");
        sb.AppendLine();
        WriteResources(sb);
        string header = hooks?.Header(this);
        if (!string.IsNullOrEmpty(header))
        {
            sb.AppendLine();
            sb.AppendLine("void run();");
            sb.AppendLine(header);
        }
        sb.AppendLine();
        foreach (int reg in InputRegisters())
        {
            sb.AppendLine($"static float4 v{reg};");
        }
        foreach (int reg in OutputRegisters())
        {
            sb.AppendLine($"static uint4 o{reg};");
        }
        if (_outputs.Any(o => o.Register < 0))
        {
            sb.AppendLine("static float oDepth;");
        }
        sb.AppendLine();
        sb.AppendLine("void run()");
        sb.AppendLine("{");
        for (int i = 0; i < _temps; i++)
        {
            sb.AppendLine($"    uint4 r{i} = 0;");
        }
        foreach (var x in _xtemps.OrderBy(k => k.Key))
        {
            sb.AppendLine($"    uint4 x{x.Key}[{x.Value.Count}];");
        }
        foreach (string local in hooks?.Locals(this) ?? Enumerable.Empty<string>())
        {
            sb.AppendLine("    " + local);
        }
        sb.Append(_body);
        sb.AppendLine("}");
        sb.AppendLine();
        WriteMain(sb);
        _hooks = null;
        return sb.ToString();
    }
}
