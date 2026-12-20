using System.Globalization;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Decompile;

// One HLSL statement per instruction.
public partial class DxbcToHlsl
{
    private void WriteLine(string text)
    {
        _body.Append(new string(' ', _indent * 4)).AppendLine(text);
    }

    internal enum Shape { Bin, Call, Cmp }

    // The instructions that apply one HLSL operator or function to their operands, component by component. Cmp gives masks.
    internal sealed class Simple
    {
        public readonly Shape Shape;
        public readonly ScalarType Type;
        public readonly string Hlsl;
        public readonly ScalarType? Result;

        public Simple(Shape shape, ScalarType type, string hlsl, ScalarType? result)
        {
            Shape = shape;
            Type = type;
            Hlsl = hlsl;
            Result = result;
        }

        // The type of the stored result.
        public ScalarType Stored => Shape == Shape.Cmp ? ScalarType.UInt : Result ?? Type;
    }

    internal static readonly Dictionary<Opcode, Simple> Simples = new Dictionary<Opcode, Simple>
    {
        [Opcode.add] = new Simple(Shape.Bin, ScalarType.Float, "+", null),
        [Opcode.mul] = new Simple(Shape.Bin, ScalarType.Float, "*", null),
        [Opcode.div] = new Simple(Shape.Bin, ScalarType.Float, "/", null),
        [Opcode.min] = new Simple(Shape.Call, ScalarType.Float, "min", null),
        [Opcode.max] = new Simple(Shape.Call, ScalarType.Float, "max", null),
        [Opcode.sqrt] = new Simple(Shape.Call, ScalarType.Float, "sqrt", null),
        [Opcode.rsq] = new Simple(Shape.Call, ScalarType.Float, "rsqrt", null),
        [Opcode.rcp] = new Simple(Shape.Call, ScalarType.Float, "rcp", null),
        [Opcode.log] = new Simple(Shape.Call, ScalarType.Float, "log2", null),
        [Opcode.exp] = new Simple(Shape.Call, ScalarType.Float, "exp2", null),
        [Opcode.frc] = new Simple(Shape.Call, ScalarType.Float, "frac", null),
        [Opcode.round_ne] = new Simple(Shape.Call, ScalarType.Float, "round", null),
        [Opcode.round_ni] = new Simple(Shape.Call, ScalarType.Float, "floor", null),
        [Opcode.round_pi] = new Simple(Shape.Call, ScalarType.Float, "ceil", null),
        [Opcode.round_z] = new Simple(Shape.Call, ScalarType.Float, "trunc", null),
        [Opcode.deriv_rtx] = new Simple(Shape.Call, ScalarType.Float, "ddx", null),
        [Opcode.deriv_rty] = new Simple(Shape.Call, ScalarType.Float, "ddy", null),
        [Opcode.deriv_rtx_coarse] = new Simple(Shape.Call, ScalarType.Float, "ddx_coarse", null),
        [Opcode.deriv_rty_coarse] = new Simple(Shape.Call, ScalarType.Float, "ddy_coarse", null),
        [Opcode.deriv_rtx_fine] = new Simple(Shape.Call, ScalarType.Float, "ddx_fine", null),
        [Opcode.deriv_rty_fine] = new Simple(Shape.Call, ScalarType.Float, "ddy_fine", null),
        [Opcode.eq] = new Simple(Shape.Cmp, ScalarType.Float, "==", null),
        [Opcode.ne] = new Simple(Shape.Cmp, ScalarType.Float, "!=", null),
        [Opcode.lt] = new Simple(Shape.Cmp, ScalarType.Float, "<", null),
        [Opcode.ge] = new Simple(Shape.Cmp, ScalarType.Float, ">=", null),
        [Opcode.ieq] = new Simple(Shape.Cmp, ScalarType.Int, "==", null),
        [Opcode.ine] = new Simple(Shape.Cmp, ScalarType.Int, "!=", null),
        [Opcode.ilt] = new Simple(Shape.Cmp, ScalarType.Int, "<", null),
        [Opcode.ige] = new Simple(Shape.Cmp, ScalarType.Int, ">=", null),
        [Opcode.ult] = new Simple(Shape.Cmp, ScalarType.UInt, "<", null),
        [Opcode.uge] = new Simple(Shape.Cmp, ScalarType.UInt, ">=", null),
        [Opcode.iadd] = new Simple(Shape.Bin, ScalarType.Int, "+", null),
        [Opcode.imin] = new Simple(Shape.Call, ScalarType.Int, "min", null),
        [Opcode.imax] = new Simple(Shape.Call, ScalarType.Int, "max", null),
        [Opcode.umin] = new Simple(Shape.Call, ScalarType.UInt, "min", null),
        [Opcode.umax] = new Simple(Shape.Call, ScalarType.UInt, "max", null),
        [Opcode.and] = new Simple(Shape.Bin, ScalarType.UInt, "&", null),
        [Opcode.or] = new Simple(Shape.Bin, ScalarType.UInt, "|", null),
        [Opcode.xor] = new Simple(Shape.Bin, ScalarType.UInt, "^", null),
        [Opcode.countbits] = new Simple(Shape.Call, ScalarType.UInt, "countbits", null),
        [Opcode.bfrev] = new Simple(Shape.Call, ScalarType.UInt, "reversebits", null),
        [Opcode.firstbit_hi] = new Simple(Shape.Call, ScalarType.UInt, "firstbithigh", null),
        [Opcode.firstbit_lo] = new Simple(Shape.Call, ScalarType.UInt, "firstbitlow", null),
        [Opcode.f32tof16] = new Simple(Shape.Call, ScalarType.Float, "f32tof16", ScalarType.UInt),
    };

    private void WriteLines(IEnumerable<string> lines)
    {
        if (lines == null)
        {
            return;
        }
        foreach (string line in lines)
        {
            WriteLine(line);
        }
    }

    // Stores value (typed type) in the destination. role: the value of the instruction before saturation; scalar: it is one
    // result for all components (dot, sample_c), asked as component -1.
    private void WriteAssignment(SHDRInstructionOperand dst, Func<int[], string> value, ScalarType type, bool sat, StageRole role = StageRole.Pre, bool scalar = false)
    {
        var d = TargetOf(dst);
        if (d == null)
        {
            return;
        }
        string expr = value(d.Value.Comps);
        if (_hooks != null)
        {
            expr = ReplaceInner(expr, d.Value.Comps, type, role, scalar);
        }
        if (sat)
        {
            expr = $"saturate({expr})";
        }
        WriteLine($"{d.Value.Lhs} = {Cast(expr, type, d.Value.Storage)};");
    }

    // The value expr of the instruction's components, and the replacements of role: expr is held in a variable of bits, like
    // a register, which is changed component by component, so the rest of the instruction keeps its own form.
    private string ReplaceInner(string expr, int[] comps, ScalarType type, StageRole role, bool scalar)
    {
        int[] at = scalar ? new[] { -1 } : comps;
        if (!at.Any(c => _hooks.Touched(_instructionIndex, c, role)))
        {
            return expr;
        }
        string v = $"{role.ToString().ToLowerInvariant()}_{_instructionIndex}";
        WriteLine($"{TypeName(ScalarType.UInt, scalar ? 1 : comps.Length)} {v} = {Cast(expr, type, ScalarType.UInt)};");
        for (int k = 0; k < at.Length; k++)
        {
            if (_hooks.Touched(_instructionIndex, at[k], role))
            {
                string part = scalar || at.Length == 1 ? v : $"{v}.{ComponentNames[k]}";
                WriteLine($"{part} = {Cast(_hooks.Stage(_instructionIndex, at[k], role, Cast(part, ScalarType.UInt, ScalarType.Float)), ScalarType.Float, ScalarType.UInt)};");
            }
        }
        return Cast(v, ScalarType.UInt, type);
    }

    internal static bool TestsNonZero(SHDRInstruction inst) => ((inst.tokens[0] >> 18) & 1) == 1; // _nz

    private string ConditionText(SHDRInstruction inst, SHDRInstructionOperand op) =>
        $"{OperandText(op, new[] { 0 }, ScalarType.UInt)} {(TestsNonZero(inst) ? "!=" : "==")} 0u";

    private void WriteInstruction(SHDRInstruction inst)
    {
        var ops = inst.operands;
        bool sat = inst.saturated;
        if (Simples.TryGetValue(inst.opcode, out Simple simple))
        {
            switch (simple.Shape)
            {
                case Shape.Bin:
                    Bin(inst, simple.Type, simple.Hlsl);
                    break;
                case Shape.Call:
                    Call(inst, simple.Type, simple.Hlsl, simple.Result);
                    break;
                default:
                    Cmp(inst, simple.Type, simple.Hlsl);
                    break;
            }
            return;
        }
        switch (inst.opcode)
        {
            // Moves copy bits: as uint, float only for saturate and source modifiers.
            case Opcode.mov:
            {
                ScalarType t = sat || HasModifier(ops[1]) ? ScalarType.Float : ScalarType.UInt;
                WriteAssignment(ops[0], c => OperandText(ops[1], c, t), t, sat);
                break;
            }
            case Opcode.movc:
            {
                ScalarType t = sat || HasModifier(ops[2]) || HasModifier(ops[3]) ? ScalarType.Float : ScalarType.UInt;
                WriteAssignment(ops[0], c => $"{Paren(OperandText(ops[1], c, ScalarType.UInt))} != 0u ? {OperandText(ops[2], c, t)} : {OperandText(ops[3], c, t)}", t, sat);
                break;
            }
            case Opcode.mad:
                WriteAssignment(ops[0], c =>
                {
                    string product = $"{Paren(OperandText(ops[1], c, ScalarType.Float))} * {Paren(OperandText(ops[2], c, ScalarType.Float))}";
                    product = _hooks == null ? product : ReplaceInner(product, c, ScalarType.Float, StageRole.Mul, false);
                    return $"{product} + {Paren(OperandText(ops[3], c, ScalarType.Float))}";
                }, ScalarType.Float, sat);
                break;
            case Opcode.dp2: Dot(inst, 2); break;
            case Opcode.dp3: Dot(inst, 3); break;
            case Opcode.dp4: Dot(inst, 4); break;
            case Opcode.sincos:
            {
                WriteLine("{");
                _indent++;
                WriteLine($"float4 sc = {OperandText(ops[2], Range(4), ScalarType.Float)};");
                foreach (var (dst, fn, role) in new[] { (ops[0], "sin", StageRole.Pre), (ops[1], "cos", StageRole.Pre2) })
                {
                    WriteAssignment(dst, c => $"{fn}(sc.{Swizzle(c)})", ScalarType.Float, sat, role);
                }
                _indent--;
                WriteLine("}");
                break;
            }
            case Opcode.imad:
            case Opcode.umad:
            {
                ScalarType t = inst.opcode == Opcode.imad ? ScalarType.Int : ScalarType.UInt;
                WriteAssignment(ops[0], c => $"{Paren(OperandText(ops[1], c, t))} * {Paren(OperandText(ops[2], c, t))} + {Paren(OperandText(ops[3], c, t))}", t, false);
                break;
            }
            case Opcode.imul:
            case Opcode.umul:
            {
                ScalarType t = inst.opcode == Opcode.imul ? ScalarType.Int : ScalarType.UInt;
                if (ops[0].operand != Operand.Null)
                {
                    throw new NotSupportedException($"{inst.opcode} high result");
                }
                WriteAssignment(ops[1], c => $"{Paren(OperandText(ops[2], c, t))} * {Paren(OperandText(ops[3], c, t))}", t, false);
                break;
            }
            case Opcode.udiv:
                WriteAssignment(ops[0], c => $"{Paren(OperandText(ops[2], c, ScalarType.UInt))} / {Paren(OperandText(ops[3], c, ScalarType.UInt))}", ScalarType.UInt, false);
                WriteAssignment(ops[1], c => $"{Paren(OperandText(ops[2], c, ScalarType.UInt))} % {Paren(OperandText(ops[3], c, ScalarType.UInt))}", ScalarType.UInt, false);
                break;
            case Opcode.ineg:
                WriteAssignment(ops[0], c => $"-{Paren(OperandText(ops[1], c, ScalarType.Int))}", ScalarType.Int, false);
                break;
            case Opcode.not:
                WriteAssignment(ops[0], c => $"~{Paren(OperandText(ops[1], c, ScalarType.UInt))}", ScalarType.UInt, false);
                break;
            case Opcode.ishl:
                WriteAssignment(ops[0], c => $"{Paren(OperandText(ops[1], c, ScalarType.Int))} << {Paren(OperandText(ops[2], c, ScalarType.UInt))}", ScalarType.Int, false);
                break;
            case Opcode.ishr:
                WriteAssignment(ops[0], c => $"{Paren(OperandText(ops[1], c, ScalarType.Int))} >> {Paren(OperandText(ops[2], c, ScalarType.UInt))}", ScalarType.Int, false);
                break;
            case Opcode.ushr:
                WriteAssignment(ops[0], c => $"{Paren(OperandText(ops[1], c, ScalarType.UInt))} >> {Paren(OperandText(ops[2], c, ScalarType.UInt))}", ScalarType.UInt, false);
                break;
            case Opcode.firstbit_shi:
                WriteAssignment(ops[0], c => $"firstbithigh({OperandText(ops[1], c, ScalarType.Int)})", ScalarType.UInt, false);
                break;
            case Opcode.ubfe:
            case Opcode.ibfe:
            {
                // width, offset, value; widths and offsets are taken mod 32 and a zero width gives 0.
                ScalarType t = inst.opcode == Opcode.ubfe ? ScalarType.UInt : ScalarType.Int;
                WriteAssignment(ops[0], c => BitExtract(OperandText(ops[1], c, ScalarType.UInt), OperandText(ops[2], c, ScalarType.UInt), OperandText(ops[3], c, t), c.Length, t), t, false);
                break;
            }
            case Opcode.bfi:
                WriteAssignment(ops[0], c => BitInsert(OperandText(ops[1], c, ScalarType.UInt), OperandText(ops[2], c, ScalarType.UInt), OperandText(ops[3], c, ScalarType.UInt), OperandText(ops[4], c, ScalarType.UInt), c.Length), ScalarType.UInt, false);
                break;
            case Opcode.itof:
                WriteAssignment(ops[0], c => $"{TypeName(ScalarType.Float, c.Length)}({OperandText(ops[1], c, ScalarType.Int)})", ScalarType.Float, sat);
                break;
            case Opcode.utof:
                WriteAssignment(ops[0], c => $"{TypeName(ScalarType.Float, c.Length)}({OperandText(ops[1], c, ScalarType.UInt)})", ScalarType.Float, sat);
                break;
            case Opcode.ftoi:
                WriteAssignment(ops[0], c => $"{TypeName(ScalarType.Int, c.Length)}({OperandText(ops[1], c, ScalarType.Float)})", ScalarType.Int, false);
                break;
            case Opcode.ftou:
                WriteAssignment(ops[0], c => $"{TypeName(ScalarType.UInt, c.Length)}({OperandText(ops[1], c, ScalarType.Float)})", ScalarType.UInt, false);
                break;
            case Opcode.f16tof32:
                WriteAssignment(ops[0], c => $"f16tof32({OperandText(ops[1], c, ScalarType.UInt)})", ScalarType.Float, sat);
                break;
            case Opcode.sample:
            case Opcode.sample_l:
            case Opcode.sample_b:
            case Opcode.sample_d:
            case Opcode.sample_c:
            case Opcode.sample_c_lz:
            case Opcode.gather4:
                Sample(inst);
                break;
            case Opcode.ld:
            case Opcode.ldms:
                Load(inst);
                break;
            case Opcode.ld_structured:
                LoadStructured(inst);
                break;
            case Opcode.ld_raw:
            {
                BoundResource r = _resources[ops[2].arraySizes[0]];
                int[] swz = SourceComponents(ops[2], Range(4));
                WriteAssignment(ops[0], c => $"{r.Name}.Load4({OperandText(ops[1], new[] { 0 }, ScalarType.UInt)}).{Swizzle(c.Select(k => swz[k]).ToArray())}", ScalarType.UInt, false);
                break;
            }
            case Opcode.resinfo:
                ResourceInfo(inst);
                break;
            case Opcode.discard:
                // clip, not "if (c) discard;": fxc fails some shaders with that ("argument pulled into unrelated predicate")
                WriteLine($"clip(({ConditionText(inst, ops[0])}) ? -1.0 : 1.0);");
                break;
            case Opcode.@if:
                WriteLine($"if ({ConditionText(inst, ops[0])})");
                WriteLine("{");
                _indent++;
                break;
            case Opcode.@else:
                _indent--;
                WriteLine("}");
                WriteLine("else");
                WriteLine("{");
                _indent++;
                break;
            case Opcode.endif:
            case Opcode.endloop:
            case Opcode.endswitch:
                _indent--;
                WriteLine("}");
                break;
            case Opcode.loop:
                WriteLine("[loop] while (true)");
                WriteLine("{");
                _indent++;
                break;
            case Opcode.@break:
                WriteLine("break;");
                break;
            case Opcode.breakc:
                WriteLine($"if ({ConditionText(inst, ops[0])}) break;");
                break;
            case Opcode.@continue:
                WriteLine("continue;");
                break;
            case Opcode.continuec:
                WriteLine($"if ({ConditionText(inst, ops[0])}) continue;");
                break;
            case Opcode.@switch:
                WriteLine($"switch ({OperandText(ops[0], new[] { 0 }, ScalarType.Int)})");
                WriteLine("{");
                _indent++;
                break;
            case Opcode.@case:
                WriteLine($"case {OperandText(ops[0], new[] { 0 }, ScalarType.Int)}:");
                break;
            case Opcode.@default:
                WriteLine("default:");
                break;
            case Opcode.ret:
                WriteLine("return;");
                break;
            case Opcode.retc:
                WriteLine($"if ({ConditionText(inst, ops[0])}) return;");
                break;
            case Opcode.nop:
                break;
            default:
                throw new NotSupportedException($"instruction {inst.opcode}");
        }
    }

    private void Bin(SHDRInstruction inst, ScalarType t, string op)
    {
        var ops = inst.operands;
        WriteAssignment(ops[0], c => $"{Paren(OperandText(ops[1], c, t))} {op} {Paren(OperandText(ops[2], c, t))}", t, inst.saturated && t == ScalarType.Float);
    }

    private void Call(SHDRInstruction inst, ScalarType t, string fn, ScalarType? result = null)
    {
        var ops = inst.operands;
        string args(int[] c) => string.Join(", ", ops.Skip(1).Select(o => OperandText(o, c, t)));
        WriteAssignment(ops[0], c => $"{fn}({args(c)})", result ?? t, inst.saturated && (result ?? t) == ScalarType.Float);
    }

    private void Cmp(SHDRInstruction inst, ScalarType t, string op)
    {
        var ops = inst.operands;
        WriteAssignment(ops[0], c => $"msk({Paren(OperandText(ops[1], c, t))} {op} {Paren(OperandText(ops[2], c, t))})", ScalarType.UInt, false);
    }

    private void Dot(SHDRInstruction inst, int n)
    {
        var ops = inst.operands;
        WriteAssignment(ops[0], c =>
        {
            string game = $"dot({OperandText(ops[1], Range(n), ScalarType.Float)}, {OperandText(ops[2], Range(n), ScalarType.Float)})";
            return _hooks == null ? game : ReplaceInner(game, c, ScalarType.Float, StageRole.Dot, true);
        }, ScalarType.Float, inst.saturated, scalar: true);
    }

    private static string BitExtract(string width, string offset, string value, int n, ScalarType t)
    {
        string ut = TypeName(ScalarType.UInt, n);
        string w = $"({ut}({width}) & 31u)";
        string o = $"({ut}({offset}) & 31u)";
        if (t == ScalarType.UInt)
        {
            return $"({w} == 0u ? 0u : ((({ut}){value} << (32u - {w} - {o})) >> (32u - {w})))";
        }
        string it = TypeName(ScalarType.Int, n);
        return $"({w} == 0u ? 0 : ((({it}){value} << (32u - {w} - {o})) >> (32u - {w})))";
    }

    private static string BitInsert(string width, string offset, string insert, string baseValue, int n)
    {
        string ut = TypeName(ScalarType.UInt, n);
        string w = $"({ut}({width}) & 31u)";
        string o = $"({ut}({offset}) & 31u)";
        string mask = $"(((1u << {w}) - 1u) << {o})";
        return $"((({insert}) << {o}) & {mask}) | (({baseValue}) & ~{mask})";
    }

    internal static int CoordinateCount(ResourceDimension d) => d switch
    {
        ResourceDimension.buffer => 1,
        ResourceDimension.texture1d => 1,
        ResourceDimension.texture1darray => 2,
        ResourceDimension.texture2d => 2,
        ResourceDimension.texture2dms => 2,
        ResourceDimension.texture2darray => 3,
        ResourceDimension.texture2dmsarray => 3,
        ResourceDimension.texture3d => 3,
        ResourceDimension.texturecube => 3,
        ResourceDimension.texturecubearray => 4,
        _ => throw new NotSupportedException($"coordinates of {d}"),
    };

    private string TexelOffsetText(SHDRInstruction inst, ResourceDimension d)
    {
        if (inst.addrOffsetIU == 0 && inst.addrOffsetIV == 0 && inst.addrOffsetIW == 0)
        {
            return "";
        }
        static int S4(int v) => (v & 8) != 0 ? v - 16 : v;
        int n = d == ResourceDimension.texture3d ? 3 : d == ResourceDimension.texture1d || d == ResourceDimension.texture1darray ? 1 : 2;
        var parts = new[] { S4(inst.addrOffsetIU), S4(inst.addrOffsetIV), S4(inst.addrOffsetIW) }.Take(n).Select(v => v.ToString(CultureInfo.InvariantCulture));
        return n == 1 ? $", {parts.First()}" : $", int{n}({string.Join(", ", parts)})";
    }

    private void Sample(SHDRInstruction inst)
    {
        var ops = inst.operands;
        BoundResource r = _resources[ops[2].arraySizes[0]];
        string s = _samplers[ops[3].arraySizes[0]].Name;
        string uv = OperandText(ops[1], Range(CoordinateCount(r.Dimension)), ScalarType.Float);
        string off = TexelOffsetText(inst, r.Dimension);
        string call = inst.opcode switch
        {
            Opcode.sample => $"{r.Name}.Sample({s}, {uv}{off})",
            Opcode.sample_l => $"{r.Name}.SampleLevel({s}, {uv}, {OperandText(ops[4], new[] { 0 }, ScalarType.Float)}{off})",
            Opcode.sample_b => $"{r.Name}.SampleBias({s}, {uv}, {OperandText(ops[4], new[] { 0 }, ScalarType.Float)}{off})",
            Opcode.sample_d => $"{r.Name}.SampleGrad({s}, {uv}, {OperandText(ops[4], Range(DerivativeCount(r.Dimension)), ScalarType.Float)}, {OperandText(ops[5], Range(DerivativeCount(r.Dimension)), ScalarType.Float)}{off})",
            Opcode.sample_c => $"{r.Name}.SampleCmp({s}, {uv}, {OperandText(ops[4], new[] { 0 }, ScalarType.Float)}{off})",
            Opcode.sample_c_lz => $"{r.Name}.SampleCmpLevelZero({s}, {uv}, {OperandText(ops[4], new[] { 0 }, ScalarType.Float)}{off})",
            _ => $"{r.Name}.Gather({s}, {uv}{off})",
        };
        bool scalar = inst.opcode == Opcode.sample_c || inst.opcode == Opcode.sample_c_lz;
        call = UnlessZeroed(r, call, scalar);
        int[] swz = SourceComponents(ops[2], Range(4));
        WriteAssignment(ops[0], c => scalar ? call : $"{call}.{Swizzle(c.Select(k => swz[k]).ToArray())}", r.ReturnType, inst.saturated && r.ReturnType == ScalarType.Float, scalar: scalar);
    }

    // A texture the edits zero reads as zeros.
    private string UnlessZeroed(BoundResource r, string call, bool scalar)
    {
        if (_hooks == null || !_hooks.ZeroTexture(r.Name))
        {
            return call;
        }
        return scalar ? Literal(0, r.ReturnType) : Vector(r.ReturnType, new[] { Literal(0, r.ReturnType), Literal(0, r.ReturnType), Literal(0, r.ReturnType), Literal(0, r.ReturnType) });
    }

    internal static int DerivativeCount(ResourceDimension d) => d switch
    {
        ResourceDimension.texture1d or ResourceDimension.texture1darray => 1,
        ResourceDimension.texture3d or ResourceDimension.texturecube or ResourceDimension.texturecubearray => 3,
        _ => 2,
    };

    private void Load(SHDRInstruction inst)
    {
        var ops = inst.operands;
        BoundResource r = _resources[ops[2].arraySizes[0]];
        int n = CoordinateCount(r.Dimension);
        string addr;
        if (r.Dimension == ResourceDimension.buffer)
        {
            addr = OperandText(ops[1], new[] { 0 }, ScalarType.Int);
        }
        else if (inst.opcode == Opcode.ldms)
        {
            addr = $"{OperandText(ops[1], Range(n), ScalarType.Int)}, {OperandText(ops[3], new[] { 0 }, ScalarType.Int)}";
        }
        else
        {
            addr = $"int{n + 1}({OperandText(ops[1], Range(n), ScalarType.Int)}, {OperandText(ops[1], new[] { 3 }, ScalarType.Int)})";
        }
        string off = TexelOffsetText(inst, r.Dimension);
        int[] swz = SourceComponents(ops[2], Range(4));
        string load = UnlessZeroed(r, $"{r.Name}.Load({addr}{off})", false);
        WriteAssignment(ops[0], c => $"{load}.{Swizzle(c.Select(k => swz[k]).ToArray())}", r.ReturnType, false);
    }

    private void LoadStructured(SHDRInstruction inst)
    {
        var ops = inst.operands; // dest, index, byte offset, buffer
        BoundResource r = _resources[ops[3].arraySizes[0]];
        string index = OperandText(ops[1], new[] { 0 }, ScalarType.UInt);
        int[] swz = SourceComponents(ops[3], Range(4));
        bool constOffset = ops[2].operand == Operand.Immediate32;
        int offset = constOffset ? (int)ops[2].immBits[0] / 4 : 0;
        string dynOffset = constOffset ? "" : $"({OperandText(ops[2], new[] { 0 }, ScalarType.UInt)} >> 2u) + ";
        WriteAssignment(ops[0], c =>
        {
            var parts = c.Select(k =>
            {
                if (r.Stride == 4)
                {
                    return $"{r.Name}[{index}]";
                }
                return constOffset ? $"{r.Name}[{index}].v[{offset + swz[k]}]" : $"{r.Name}[{index}].v[{dynOffset}{swz[k]}]";
            }).ToList();
            return Vector(ScalarType.UInt, parts);
        }, ScalarType.UInt, false);
    }

    private void ResourceInfo(SHDRInstruction inst)
    {
        var ops = inst.operands; // dest, mip, resource
        BoundResource r = _resources[ops[2].arraySizes[0]];
        int mode = (int)((inst.tokens[0] >> 11) & 3); // 0 float, 1 rcpFloat, 2 uint
        string mip = OperandText(ops[1], new[] { 0 }, ScalarType.UInt);
        WriteLine("{");
        _indent++;
        WriteLine("uint4 ri = 0;");
        string call = r.Dimension switch
        {
            ResourceDimension.texture1d => $"{r.Name}.GetDimensions({mip}, ri.x, ri.w);",
            ResourceDimension.texture1darray => $"{r.Name}.GetDimensions({mip}, ri.x, ri.y, ri.w);",
            ResourceDimension.texture2d or ResourceDimension.texturecube => $"{r.Name}.GetDimensions({mip}, ri.x, ri.y, ri.w);",
            ResourceDimension.texture2darray or ResourceDimension.texture3d or ResourceDimension.texturecubearray => $"{r.Name}.GetDimensions({mip}, ri.x, ri.y, ri.z, ri.w);",
            _ => throw new NotSupportedException($"resinfo of {r.Dimension}"),
        };
        WriteLine(call);
        string value = mode switch
        {
            2 => "ri",
            1 => "float4(1.0 / float3(ri.xyz), float(ri.w))",
            _ => "float4(ri)",
        };
        ScalarType type = mode == 2 ? ScalarType.UInt : ScalarType.Float;
        int[] swz = SourceComponents(ops[2], Range(4));
        WriteAssignment(ops[0], c => $"({value}).{Swizzle(c.Select(k => swz[k]).ToArray())}", type, inst.saturated && type == ScalarType.Float);
        _indent--;
        WriteLine("}");
    }
}
