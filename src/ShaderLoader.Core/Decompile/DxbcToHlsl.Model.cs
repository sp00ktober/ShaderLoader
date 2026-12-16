using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;

namespace ShaderLoader.Decompile;

// What the graph reads of the decompiler: the instructions and the names the printer gives their operands.
public partial class DxbcToHlsl
{
    internal static string[] Components => Swz;

    internal IReadOnlyList<SHDRInstruction> Instructions => _shdr.shaderInstructions;

    internal IReadOnlyList<Element> Outputs => _outputs;

    internal IReadOnlyDictionary<int, Resource> Resources => _res;

    internal IReadOnlyDictionary<int, CBuffer> CBuffers => _cbs;

    internal IReadOnlyDictionary<int, (int Count, int Components)> IndexableTemps => _xtemps;

    internal uint[] Icb => _icb;

    internal bool Pixel => _shdr.shaderType == DxType.Pixel;

    // The stage input element that holds component comp of input register reg; null when none does.
    internal Element InputAt(int reg, int comp) => _inputs.FirstOrDefault(e => e.Register == reg && (e.Mask >> comp & 1) == 1);

    // The stage input element of this semantic (case ignored); null when the program has none.
    internal Element InputOf(string semantic) => _inputs.FirstOrDefault(e => e.Register >= 0 && string.Equals(e.Semantic, semantic, StringComparison.OrdinalIgnoreCase));

    // The register of an input operand.
    internal int InputRegisterOf(SHDRInstructionOperand op)
    {
        if (op.subOperands.Length > 0 && op.subOperands[op.indexDims - 1] != null)
        {
            throw new NotSupportedException("relative input register");
        }
        return op.arraySizes[op.indexDims - 1];
    }

    internal Resource ResourceAt(SHDRInstructionOperand op) => _res[op.arraySizes[0]];

    internal string SamplerAt(SHDRInstructionOperand op) => _samplers[op.arraySizes[0]].Name;

    // The first free slot for a constant buffer (b) or a texture (t), counting those the program has and those taken
    // already.
    internal int FreeCBuffer(IEnumerable<int> taken) => FirstFree(_cbs.Keys.Concat(taken));

    internal int FreeTexture(IEnumerable<int> taken) => FirstFree(_res.Keys.Concat(taken));

    private static int FirstFree(IEnumerable<int> used)
    {
        var set = new HashSet<int>(used);
        int slot = 0;
        while (set.Contains(slot))
        {
            slot++;
        }
        return slot;
    }

    // Whether the program declares a constant buffer member or a resource of this (decompiled) name.
    internal bool HasMember(string name) => _cbs.Values.Any(c => c.Members.Any(m => m.Name == name));

    internal bool HasResource(string name) => _res.Values.Any(r => r.Name == name);

    internal static string Identifier(string name) => Ident(name);

    // A leaf operand's float read at a position, as the printer writes it (with the active hooks).
    internal string ReadText(SHDRInstructionOperand op, int position) => SrcBase(op, new[] { position }, T.F);

    // The literal of a constant of these bits.
    internal static string ConstantText(uint bits, T t) => Literal(bits, t);

    internal static string Cast(string expr, T from, T to) => Convert(expr, from, to);
}
