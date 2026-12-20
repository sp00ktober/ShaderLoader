using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using USCSandbox.Processor;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Decompile;

// A D3D11 program as HLSL that compiles back to the same interface: the signatures, and the constant buffers,
// textures, samplers and buffers at their registers, named from Unity's parameters. Registers hold bits, as in the
// bytecode: each instruction reads its operands as its own type (asfloat, asint, asuint) and stores bits.
public partial class DxbcToHlsl
{
    private readonly DirectXCompiledShader _shader;
    private readonly ShaderParams _parameters;
    private readonly SHDR _code;
    private readonly Dictionary<int, CBuffer> _cbuffers = new Dictionary<int, CBuffer>();
    private readonly Dictionary<int, BoundResource> _resources = new Dictionary<int, BoundResource>();
    private readonly Dictionary<int, (string Name, bool Comparison)> _samplers = new Dictionary<int, (string, bool)>();
    private readonly Dictionary<int, (int Count, int Components)> _indexableTemps = new Dictionary<int, (int, int)>();
    private readonly Dictionary<int, string> _interpolations = new Dictionary<int, string>();
    private readonly List<SignatureElement> _inputs = new List<SignatureElement>();
    private readonly List<SignatureElement> _outputs = new List<SignatureElement>();
    private uint[] _immediateConstants = Array.Empty<uint>();
    private int _tempCount;
    private int _globalFlags;
    private readonly StringBuilder _body = new StringBuilder();
    private int _indent = 1;
    private bool _prepared;
    private IWriteHooks _hooks;
    private int _instructionIndex;
    private SHDRInstruction _instruction;
    private readonly Dictionary<string, string> _editedOperandTexts = new Dictionary<string, string>();

    // The compile target, e.g. ps_5_0.
    public string Target { get; }

    // The bytecode was built without refactoringAllowed: compile with IEEE strictness.
    public bool Strict => (_globalFlags & 1) == 0;

    public DxbcToHlsl(DirectXCompiledShader dx, ShaderParams param)
    {
        _shader = dx;
        _parameters = param;
        _code = dx.Shdr;
        string stage = _code.shaderType switch
        {
            DxType.Vertex => "vs",
            DxType.Pixel => "ps",
            DxType.Geometry => "gs",
            DxType.Hull => "hs",
            DxType.Domain => "ds",
            _ => "cs",
        };
        Target = $"{stage}_{_code.majorVersion}_{_code.minorVersion}";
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
        var shdr = _code.shaderInstructions;
        for (int i = 0; i < shdr.Count; i++)
        {
            if (!SHDRInstruction.IsDeclaration(shdr[i].opcode))
            {
                _instructionIndex = i;
                _instruction = shdr[i];
                _editedOperandTexts.Clear();
                WriteInstruction(shdr[i]);
                WriteLines(hooks?.After(i));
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
        for (int i = 0; i < _tempCount; i++)
        {
            sb.AppendLine($"    uint4 r{i} = 0;");
        }
        foreach (var x in _indexableTemps.OrderBy(k => k.Key))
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
