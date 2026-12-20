using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;

namespace ShaderLoader.Decompile;

// What the graph and the edits read of the decompiler: the instructions and the names the printer gives their operands.
public partial class DxbcToHlsl
{
    internal IReadOnlyList<SHDRInstruction> Instructions => _code.shaderInstructions;

    internal IReadOnlyList<SignatureElement> Outputs => _outputs;

    internal IReadOnlyDictionary<int, (int Count, int Components)> IndexableTemps => _indexableTemps;

    internal uint[] ImmediateConstants => _immediateConstants;

    // The stage input element that holds a component of an input register; null when none does.
    internal SignatureElement InputAt(int register, int component) => _inputs.FirstOrDefault(e => e.Register == register && e.HasComponent(component));

    // The stage input element of this semantic (case ignored); null when the program has none.
    internal SignatureElement InputOf(string semantic) => _inputs.FirstOrDefault(e => e.Register >= 0 && string.Equals(e.Semantic, semantic, StringComparison.OrdinalIgnoreCase));

    // The register of an input operand.
    internal static int InputRegisterOf(SHDRInstructionOperand operand)
    {
        if (operand.subOperands.Length > 0 && operand.subOperands[operand.indexDims - 1] != null)
        {
            throw new NotSupportedException("relative input register");
        }
        return operand.arraySizes[operand.indexDims - 1];
    }

    internal BoundResource ResourceAt(SHDRInstructionOperand operand) => _resources[operand.arraySizes[0]];

    // The first free slot for a constant buffer (b) or a texture (t), counting those the program has and those taken
    // already.
    internal int FreeCBuffer() => FirstFree(_cbuffers.Keys);

    internal int FreeTexture(IEnumerable<int> taken) => FirstFree(_resources.Keys.Concat(taken));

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
    internal bool HasMember(string name) => _cbuffers.Values.Any(c => c.Members.Any(m => m.Name == name));

    internal bool HasResource(string name) => _resources.Values.Any(r => r.Name == name);

    internal bool HasBuffer(string name) => _resources.Values.Any(r => r.Name == name
        && (r.Dimension == ResourceDimension.structured_buffer || r.Dimension == ResourceDimension.raw_buffer));

    // A leaf operand's float read at a position, as the printer writes it (with the active hooks).
    internal string ReadText(SHDRInstructionOperand operand, int position) => UnmodifiedText(operand, new[] { position }, ScalarType.Float);
}
