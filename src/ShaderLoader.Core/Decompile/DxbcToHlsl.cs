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
    // Bits of the global flags.
    private const int RefactoringAllowed = 1;
    private const int EarlyDepthStencil = 4;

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
    public bool Strict => (_globalFlags & RefactoringAllowed) == 0;

    public DxbcToHlsl(DirectXCompiledShader shader, ShaderParams parameters)
    {
        _shader = shader;
        _parameters = parameters;
        _code = shader.Shdr;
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
    internal string Write(IWriteHooks hooks)
    {
        Prepare();
        _hooks = hooks;
        try
        {
            WriteBody();
            var text = new StringBuilder();
            WriteStatics(text);
            WriteRun(text);
            WriteMain(text);
            return text.ToString();
        }
        finally
        {
            _hooks = null;
        }
    }

    // The statements of run(), with the edits' lines after each instruction.
    private void WriteBody()
    {
        _body.Clear();
        _indent = 1;
        var instructions = _code.shaderInstructions;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (!SHDRInstruction.IsDeclaration(instructions[i].opcode))
            {
                _instructionIndex = i;
                _instruction = instructions[i];
                _editedOperandTexts.Clear();
                WriteInstruction(instructions[i]);
                WriteLines(_hooks?.StatementsAfter(i));
            }
        }
    }

    // Everything before run(): helpers, resources, the edits' declarations and the register variables.
    private void WriteStatics(StringBuilder text)
    {
        text.AppendLine("uint msk(bool b) { return b ? 0xffffffffu : 0u; }");
        text.AppendLine("uint2 msk(bool2 b) { return b ? uint2(0xffffffffu, 0xffffffffu) : uint2(0u, 0u); }");
        text.AppendLine("uint3 msk(bool3 b) { return b ? uint3(0xffffffffu, 0xffffffffu, 0xffffffffu) : uint3(0u, 0u, 0u); }");
        text.AppendLine("uint4 msk(bool4 b) { return b ? uint4(0xffffffffu, 0xffffffffu, 0xffffffffu, 0xffffffffu) : uint4(0u, 0u, 0u, 0u); }");
        text.AppendLine();
        WriteResources(text);
        string header = _hooks?.Header(this);
        if (!string.IsNullOrEmpty(header))
        {
            text.AppendLine();
            text.AppendLine("void run();");
            text.AppendLine(header);
        }
        text.AppendLine();
        foreach (int register in InputRegisters())
        {
            text.AppendLine($"static float4 v{register};");
        }
        foreach (int register in OutputRegisters())
        {
            text.AppendLine($"static uint4 o{register};");
        }
        if (_outputs.Any(output => output.Register < 0))
        {
            text.AppendLine("static float oDepth;");
        }
        text.AppendLine();
    }

    private void WriteRun(StringBuilder text)
    {
        text.AppendLine("void run()");
        text.AppendLine("{");
        for (int i = 0; i < _tempCount; i++)
        {
            text.AppendLine($"    uint4 r{i} = 0;");
        }
        foreach (var temp in _indexableTemps.OrderBy(pair => pair.Key))
        {
            text.AppendLine($"    uint4 x{temp.Key}[{temp.Value.Count}];");
        }
        foreach (string local in _hooks?.Locals(this) ?? Enumerable.Empty<string>())
        {
            text.AppendLine("    " + local);
        }
        text.Append(_body);
        text.AppendLine("}");
        text.AppendLine();
    }
}
