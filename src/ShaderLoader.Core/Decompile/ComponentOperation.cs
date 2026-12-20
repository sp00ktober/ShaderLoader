using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using static ShaderLoader.Decompile.HlslText;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Decompile;

// An instruction that computes each destination component from the same component of its sources. The printer and
// the graph builder both read this table, so they cannot disagree on operand types and results.
internal sealed class ComponentOperation
{
    private ComponentOperation(int destinationOperand, ScalarType[] sources, ScalarType result, Func<string[], int, string> text)
    {
        DestinationOperand = destinationOperand;
        Sources = sources;
        Result = result;
        Text = text;
    }

    // The operand that is stored to; the sources follow it. imul and umul put their unused high result before it.
    public int DestinationOperand { get; }

    public ScalarType[] Sources { get; }

    public ScalarType Result { get; }

    // The HLSL of the result from the texts of the sources and the number of components.
    public Func<string[], int, string> Text { get; }

    // Only a float result saturates.
    public bool Saturates(SHDRInstruction instruction) => instruction.saturated && Result == Float;

    public static readonly IReadOnlyDictionary<Opcode, ComponentOperation> All = new Dictionary<Opcode, ComponentOperation>
    {
        [Opcode.add] = Infix(Float, "+"),
        [Opcode.mul] = Infix(Float, "*"),
        [Opcode.div] = Infix(Float, "/"),
        [Opcode.iadd] = Infix(Int, "+"),
        [Opcode.and] = Infix(UInt, "&"),
        [Opcode.or] = Infix(UInt, "|"),
        [Opcode.xor] = Infix(UInt, "^"),
        [Opcode.min] = Function("min", Float, Float, Float),
        [Opcode.max] = Function("max", Float, Float, Float),
        [Opcode.imin] = Function("min", Int, Int, Int),
        [Opcode.imax] = Function("max", Int, Int, Int),
        [Opcode.umin] = Function("min", UInt, UInt, UInt),
        [Opcode.umax] = Function("max", UInt, UInt, UInt),
        [Opcode.sqrt] = Function("sqrt", Float, Float),
        [Opcode.rsq] = Function("rsqrt", Float, Float),
        [Opcode.rcp] = Function("rcp", Float, Float),
        [Opcode.log] = Function("log2", Float, Float),
        [Opcode.exp] = Function("exp2", Float, Float),
        [Opcode.frc] = Function("frac", Float, Float),
        [Opcode.round_ne] = Function("round", Float, Float),
        [Opcode.round_ni] = Function("floor", Float, Float),
        [Opcode.round_pi] = Function("ceil", Float, Float),
        [Opcode.round_z] = Function("trunc", Float, Float),
        [Opcode.deriv_rtx] = Function("ddx", Float, Float),
        [Opcode.deriv_rty] = Function("ddy", Float, Float),
        [Opcode.deriv_rtx_coarse] = Function("ddx_coarse", Float, Float),
        [Opcode.deriv_rty_coarse] = Function("ddy_coarse", Float, Float),
        [Opcode.deriv_rtx_fine] = Function("ddx_fine", Float, Float),
        [Opcode.deriv_rty_fine] = Function("ddy_fine", Float, Float),
        [Opcode.countbits] = Function("countbits", UInt, UInt),
        [Opcode.bfrev] = Function("reversebits", UInt, UInt),
        [Opcode.firstbit_hi] = Function("firstbithigh", UInt, UInt),
        [Opcode.firstbit_lo] = Function("firstbitlow", UInt, UInt),
        [Opcode.firstbit_shi] = Function("firstbithigh", UInt, Int),
        [Opcode.f32tof16] = Function("f32tof16", UInt, Float),
        [Opcode.f16tof32] = Function("f16tof32", Float, UInt),
        [Opcode.eq] = Comparison(Float, "=="),
        [Opcode.ne] = Comparison(Float, "!="),
        [Opcode.lt] = Comparison(Float, "<"),
        [Opcode.ge] = Comparison(Float, ">="),
        [Opcode.ieq] = Comparison(Int, "=="),
        [Opcode.ine] = Comparison(Int, "!="),
        [Opcode.ilt] = Comparison(Int, "<"),
        [Opcode.ige] = Comparison(Int, ">="),
        [Opcode.ult] = Comparison(UInt, "<"),
        [Opcode.uge] = Comparison(UInt, ">="),
        [Opcode.itof] = Constructor(Float, Int),
        [Opcode.utof] = Constructor(Float, UInt),
        [Opcode.ftoi] = Constructor(Int, Float),
        [Opcode.ftou] = Constructor(UInt, Float),
        [Opcode.imad] = new ComponentOperation(0, new[] { Int, Int, Int }, Int, (s, n) => $"{Paren(s[0])} * {Paren(s[1])} + {Paren(s[2])}"),
        [Opcode.umad] = new ComponentOperation(0, new[] { UInt, UInt, UInt }, UInt, (s, n) => $"{Paren(s[0])} * {Paren(s[1])} + {Paren(s[2])}"),
        [Opcode.imul] = new ComponentOperation(1, new[] { Int, Int }, Int, (s, n) => $"{Paren(s[0])} * {Paren(s[1])}"),
        [Opcode.umul] = new ComponentOperation(1, new[] { UInt, UInt }, UInt, (s, n) => $"{Paren(s[0])} * {Paren(s[1])}"),
        [Opcode.ineg] = new ComponentOperation(0, new[] { Int }, Int, (s, n) => $"-{Paren(s[0])}"),
        [Opcode.not] = new ComponentOperation(0, new[] { UInt }, UInt, (s, n) => $"~{Paren(s[0])}"),
        [Opcode.ishl] = new ComponentOperation(0, new[] { Int, UInt }, Int, (s, n) => $"{Paren(s[0])} << {Paren(s[1])}"),
        [Opcode.ishr] = new ComponentOperation(0, new[] { Int, UInt }, Int, (s, n) => $"{Paren(s[0])} >> {Paren(s[1])}"),
        [Opcode.ushr] = new ComponentOperation(0, new[] { UInt, UInt }, UInt, (s, n) => $"{Paren(s[0])} >> {Paren(s[1])}"),
        [Opcode.ubfe] = new ComponentOperation(0, new[] { UInt, UInt, UInt }, UInt, (s, n) => BitExtract(s[0], s[1], s[2], n, UInt)),
        [Opcode.ibfe] = new ComponentOperation(0, new[] { UInt, UInt, Int }, Int, (s, n) => BitExtract(s[0], s[1], s[2], n, Int)),
        [Opcode.bfi] = new ComponentOperation(0, new[] { UInt, UInt, UInt, UInt }, UInt, (s, n) => BitInsert(s[0], s[1], s[2], s[3], n)),
    };

    // a + b: both sides of the type of the result.
    private static ComponentOperation Infix(ScalarType type, string symbol) =>
        new ComponentOperation(0, new[] { type, type }, type, (s, n) => $"{Paren(s[0])} {symbol} {Paren(s[1])}");

    private static ComponentOperation Function(string name, ScalarType result, params ScalarType[] sources) =>
        new ComponentOperation(0, sources, result, (s, n) => $"{name}({string.Join(", ", s)})");

    // msk(a < b): the mask the game's code expects.
    private static ComponentOperation Comparison(ScalarType type, string symbol) =>
        new ComponentOperation(0, new[] { type, type }, UInt, (s, n) => $"msk({Paren(s[0])} {symbol} {Paren(s[1])})");

    // float3(x), int2(x) ...
    private static ComponentOperation Constructor(ScalarType result, ScalarType source) =>
        new ComponentOperation(0, new[] { source }, result, (s, n) => $"{TypeName(result, n)}({s[0]})");

    // Width and offset are taken mod 32 and a zero width gives 0.
    private static string BitExtract(string width, string offset, string value, int count, ScalarType type)
    {
        string uintType = TypeName(UInt, count);
        string widthBits = $"({uintType}({width}) & 31u)";
        string offsetBits = $"({uintType}({offset}) & 31u)";
        if (type == UInt)
        {
            return $"({widthBits} == 0u ? 0u : ((({uintType}){value} << (32u - {widthBits} - {offsetBits})) >> (32u - {widthBits})))";
        }
        string intType = TypeName(Int, count);
        return $"({widthBits} == 0u ? 0 : ((({intType}){value} << (32u - {widthBits} - {offsetBits})) >> (32u - {widthBits})))";
    }

    private static string BitInsert(string width, string offset, string insert, string baseValue, int count)
    {
        string uintType = TypeName(UInt, count);
        string widthBits = $"({uintType}({width}) & 31u)";
        string offsetBits = $"({uintType}({offset}) & 31u)";
        string mask = $"(((1u << {widthBits}) - 1u) << {offsetBits})";
        return $"((({insert}) << {offsetBits}) & {mask}) | (({baseValue}) & ~{mask})";
    }
}
