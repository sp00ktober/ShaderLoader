using System.Globalization;
using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using USCSandbox.Processor;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;

namespace ShaderLoader.Decompile;

// One HLSL statement per instruction.
public partial class DxbcToHlsl
{
    private void Line(string text)
    {
        _body.Append(new string(' ', _indent * 4)).AppendLine(text);
    }

    internal enum Shape { Bin, Call, Cmp }

    // The instructions that apply one HLSL operator or function to their operands, component by component. Cmp gives masks.
    internal sealed class Simple
    {
        public readonly Shape Shape;
        public readonly T Type;
        public readonly string Hlsl;
        public readonly T? Result;

        public Simple(Shape shape, T type, string hlsl, T? result)
        {
            Shape = shape;
            Type = type;
            Hlsl = hlsl;
            Result = result;
        }

        // The type of the stored result.
        public T Stored => Shape == Shape.Cmp ? T.U : Result ?? Type;
    }

    internal static readonly Dictionary<Opcode, Simple> Simples = new Dictionary<Opcode, Simple>
    {
        [Opcode.add] = new Simple(Shape.Bin, T.F, "+", null),
        [Opcode.mul] = new Simple(Shape.Bin, T.F, "*", null),
        [Opcode.div] = new Simple(Shape.Bin, T.F, "/", null),
        [Opcode.min] = new Simple(Shape.Call, T.F, "min", null),
        [Opcode.max] = new Simple(Shape.Call, T.F, "max", null),
        [Opcode.sqrt] = new Simple(Shape.Call, T.F, "sqrt", null),
        [Opcode.rsq] = new Simple(Shape.Call, T.F, "rsqrt", null),
        [Opcode.rcp] = new Simple(Shape.Call, T.F, "rcp", null),
        [Opcode.log] = new Simple(Shape.Call, T.F, "log2", null),
        [Opcode.exp] = new Simple(Shape.Call, T.F, "exp2", null),
        [Opcode.frc] = new Simple(Shape.Call, T.F, "frac", null),
        [Opcode.round_ne] = new Simple(Shape.Call, T.F, "round", null),
        [Opcode.round_ni] = new Simple(Shape.Call, T.F, "floor", null),
        [Opcode.round_pi] = new Simple(Shape.Call, T.F, "ceil", null),
        [Opcode.round_z] = new Simple(Shape.Call, T.F, "trunc", null),
        [Opcode.deriv_rtx] = new Simple(Shape.Call, T.F, "ddx", null),
        [Opcode.deriv_rty] = new Simple(Shape.Call, T.F, "ddy", null),
        [Opcode.deriv_rtx_coarse] = new Simple(Shape.Call, T.F, "ddx_coarse", null),
        [Opcode.deriv_rty_coarse] = new Simple(Shape.Call, T.F, "ddy_coarse", null),
        [Opcode.deriv_rtx_fine] = new Simple(Shape.Call, T.F, "ddx_fine", null),
        [Opcode.deriv_rty_fine] = new Simple(Shape.Call, T.F, "ddy_fine", null),
        [Opcode.eq] = new Simple(Shape.Cmp, T.F, "==", null),
        [Opcode.ne] = new Simple(Shape.Cmp, T.F, "!=", null),
        [Opcode.lt] = new Simple(Shape.Cmp, T.F, "<", null),
        [Opcode.ge] = new Simple(Shape.Cmp, T.F, ">=", null),
        [Opcode.ieq] = new Simple(Shape.Cmp, T.I, "==", null),
        [Opcode.ine] = new Simple(Shape.Cmp, T.I, "!=", null),
        [Opcode.ilt] = new Simple(Shape.Cmp, T.I, "<", null),
        [Opcode.ige] = new Simple(Shape.Cmp, T.I, ">=", null),
        [Opcode.ult] = new Simple(Shape.Cmp, T.U, "<", null),
        [Opcode.uge] = new Simple(Shape.Cmp, T.U, ">=", null),
        [Opcode.iadd] = new Simple(Shape.Bin, T.I, "+", null),
        [Opcode.imin] = new Simple(Shape.Call, T.I, "min", null),
        [Opcode.imax] = new Simple(Shape.Call, T.I, "max", null),
        [Opcode.umin] = new Simple(Shape.Call, T.U, "min", null),
        [Opcode.umax] = new Simple(Shape.Call, T.U, "max", null),
        [Opcode.and] = new Simple(Shape.Bin, T.U, "&", null),
        [Opcode.or] = new Simple(Shape.Bin, T.U, "|", null),
        [Opcode.xor] = new Simple(Shape.Bin, T.U, "^", null),
        [Opcode.countbits] = new Simple(Shape.Call, T.U, "countbits", null),
        [Opcode.bfrev] = new Simple(Shape.Call, T.U, "reversebits", null),
        [Opcode.firstbit_hi] = new Simple(Shape.Call, T.U, "firstbithigh", null),
        [Opcode.firstbit_lo] = new Simple(Shape.Call, T.U, "firstbitlow", null),
        [Opcode.f32tof16] = new Simple(Shape.Call, T.F, "f32tof16", T.U),
    };

    private void Lines(IEnumerable<string> lines)
    {
        if (lines == null)
        {
            return;
        }
        foreach (string line in lines)
        {
            Line(line);
        }
    }

    // Stores value (typed type) in the destination. A computed value the edits replace is built per component: the
    // others stay in the instruction's own form. compScalar gives one component's expression when the instruction's own
    // form is not value([c]) (mad); scalar: one result for all components (dot, sample_c), asked as component -1.
    private void Assign(SHDRInstructionOperand dst, Func<int[], string> value, T type, bool sat, StageRole role = StageRole.Pre,
        bool scalar = false, Func<int, string> compScalar = null)
    {
        var d = Dst(dst);
        if (d == null)
        {
            return;
        }
        int[] comps = d.Value.Comps;
        string expr = null;
        if (_hooks != null)
        {
            expr = scalar ? EditedScalar(-1, role, value, compScalar, comps) : EditedParts(comps, type, role, value, compScalar);
        }
        expr = expr ?? value(comps);
        if (sat)
        {
            expr = $"saturate({expr})";
        }
        Line($"{d.Value.Lhs} = {Convert(expr, type, d.Value.Storage)};");
    }

    private string EditedScalar(int comp, StageRole role, Func<int[], string> value, Func<int, string> compScalar, int[] comps)
    {
        if (!_hooks.Touched(_cur, comp))
        {
            return null;
        }
        string text = compScalar != null ? compScalar(comp) : value(comps);
        return _hooks.Stage(_cur, comp, role, text) ?? text;
    }

    private string EditedParts(int[] comps, T type, StageRole role, Func<int[], string> value, Func<int, string> compScalar)
    {
        if (!comps.Any(c => _hooks.Touched(_cur, c)))
        {
            return null;
        }
        var parts = new List<string>();
        var run = new List<int>();
        foreach (int c in comps)
        {
            if (!_hooks.Touched(_cur, c))
            {
                run.Add(c);
                continue;
            }
            if (run.Count > 0)
            {
                parts.Add(value(run.ToArray()));
                run.Clear();
            }
            string text = compScalar != null ? compScalar(c) : value(new[] { c });
            parts.Add(_hooks.Stage(_cur, c, role, text) ?? text);
        }
        if (run.Count > 0)
        {
            parts.Add(value(run.ToArray()));
        }
        return parts.Count == 1 ? parts[0] : $"{TypeOf(type, comps.Length)}({string.Join(", ", parts)})";
    }

    internal static bool Test(SHDRInstruction inst) => ((inst.tokens[0] >> 18) & 1) == 1; // _nz

    private string Cond(SHDRInstruction inst, SHDRInstructionOperand op) =>
        $"{Src(op, new[] { 0 }, T.U)} {(Test(inst) ? "!=" : "==")} 0u";

    private void Emit(SHDRInstruction inst)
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
                T t = sat || Modified(ops[1]) ? T.F : T.U;
                Assign(ops[0], c => Src(ops[1], c, t), t, sat);
                break;
            }
            case Opcode.movc:
            {
                T t = sat || Modified(ops[2]) || Modified(ops[3]) ? T.F : T.U;
                Assign(ops[0], c => $"{Paren(Src(ops[1], c, T.U))} != 0u ? {Src(ops[2], c, t)} : {Src(ops[3], c, t)}", t, sat);
                break;
            }
            case Opcode.mad:
                Assign(ops[0], c => $"{Paren(Src(ops[1], c, T.F))} * {Paren(Src(ops[2], c, T.F))} + {Paren(Src(ops[3], c, T.F))}", T.F, sat,
                    compScalar: c =>
                    {
                        var one = new[] { c };
                        string product = $"{Paren(Src(ops[1], one, T.F))} * {Paren(Src(ops[2], one, T.F))}";
                        return $"{Paren(_hooks.Stage(_cur, c, StageRole.Mul, product) ?? product)} + {Paren(Src(ops[3], one, T.F))}";
                    });
                break;
            case Opcode.dp2: Dot(inst, 2); break;
            case Opcode.dp3: Dot(inst, 3); break;
            case Opcode.dp4: Dot(inst, 4); break;
            case Opcode.sincos:
            {
                Line("{");
                _indent++;
                Line($"float4 sc = {Src(ops[2], Range(4), T.F)};");
                foreach (var (dst, fn, role) in new[] { (ops[0], "sin", StageRole.Pre), (ops[1], "cos", StageRole.Pre2) })
                {
                    Assign(dst, c => $"{fn}(sc.{SwzText(c)})", T.F, sat, role);
                }
                _indent--;
                Line("}");
                break;
            }
            case Opcode.imad:
            case Opcode.umad:
            {
                T t = inst.opcode == Opcode.imad ? T.I : T.U;
                Assign(ops[0], c => $"{Paren(Src(ops[1], c, t))} * {Paren(Src(ops[2], c, t))} + {Paren(Src(ops[3], c, t))}", t, false);
                break;
            }
            case Opcode.imul:
            case Opcode.umul:
            {
                T t = inst.opcode == Opcode.imul ? T.I : T.U;
                if (ops[0].operand != Operand.Null)
                {
                    throw new NotSupportedException($"{inst.opcode} high result");
                }
                Assign(ops[1], c => $"{Paren(Src(ops[2], c, t))} * {Paren(Src(ops[3], c, t))}", t, false);
                break;
            }
            case Opcode.udiv:
                Assign(ops[0], c => $"{Paren(Src(ops[2], c, T.U))} / {Paren(Src(ops[3], c, T.U))}", T.U, false);
                Assign(ops[1], c => $"{Paren(Src(ops[2], c, T.U))} % {Paren(Src(ops[3], c, T.U))}", T.U, false);
                break;
            case Opcode.ineg:
                Assign(ops[0], c => $"-{Paren(Src(ops[1], c, T.I))}", T.I, false);
                break;
            case Opcode.not:
                Assign(ops[0], c => $"~{Paren(Src(ops[1], c, T.U))}", T.U, false);
                break;
            case Opcode.ishl:
                Assign(ops[0], c => $"{Paren(Src(ops[1], c, T.I))} << {Paren(Src(ops[2], c, T.U))}", T.I, false);
                break;
            case Opcode.ishr:
                Assign(ops[0], c => $"{Paren(Src(ops[1], c, T.I))} >> {Paren(Src(ops[2], c, T.U))}", T.I, false);
                break;
            case Opcode.ushr:
                Assign(ops[0], c => $"{Paren(Src(ops[1], c, T.U))} >> {Paren(Src(ops[2], c, T.U))}", T.U, false);
                break;
            case Opcode.firstbit_shi:
                Assign(ops[0], c => $"firstbithigh({Src(ops[1], c, T.I)})", T.U, false);
                break;
            case Opcode.ubfe:
            case Opcode.ibfe:
            {
                // width, offset, value; widths and offsets are taken mod 32 and a zero width gives 0.
                T t = inst.opcode == Opcode.ubfe ? T.U : T.I;
                Assign(ops[0], c => BitExtract(Src(ops[1], c, T.U), Src(ops[2], c, T.U), Src(ops[3], c, t), c.Length, t), t, false);
                break;
            }
            case Opcode.bfi:
                Assign(ops[0], c => BitInsert(Src(ops[1], c, T.U), Src(ops[2], c, T.U), Src(ops[3], c, T.U), Src(ops[4], c, T.U), c.Length), T.U, false);
                break;
            case Opcode.itof:
                Assign(ops[0], c => $"{FloatOf(c.Length)}({Src(ops[1], c, T.I)})", T.F, sat);
                break;
            case Opcode.utof:
                Assign(ops[0], c => $"{FloatOf(c.Length)}({Src(ops[1], c, T.U)})", T.F, sat);
                break;
            case Opcode.ftoi:
                Assign(ops[0], c => $"{TypeOf(T.I, c.Length)}({Src(ops[1], c, T.F)})", T.I, false);
                break;
            case Opcode.ftou:
                Assign(ops[0], c => $"{TypeOf(T.U, c.Length)}({Src(ops[1], c, T.F)})", T.U, false);
                break;
            case Opcode.f16tof32:
                Assign(ops[0], c => $"f16tof32({Src(ops[1], c, T.U)})", T.F, sat);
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
                Resource r = _res[ops[2].arraySizes[0]];
                int[] swz = Select(ops[2], Range(4));
                Assign(ops[0], c => $"{r.Name}.Load4({Src(ops[1], new[] { 0 }, T.U)}).{SwzText(c.Select(k => swz[k]).ToArray())}", T.U, false);
                break;
            }
            case Opcode.resinfo:
                ResInfo(inst);
                break;
            case Opcode.discard:
                // clip, not "if (c) discard;": fxc fails some shaders with that ("argument pulled into unrelated predicate")
                Line($"clip(({Cond(inst, ops[0])}) ? -1.0 : 1.0);");
                break;
            case Opcode.@if:
                Line($"if ({Cond(inst, ops[0])})");
                Line("{");
                _indent++;
                break;
            case Opcode.@else:
                _indent--;
                Line("}");
                Line("else");
                Line("{");
                _indent++;
                break;
            case Opcode.endif:
            case Opcode.endloop:
            case Opcode.endswitch:
                _indent--;
                Line("}");
                break;
            case Opcode.loop:
                Line("[loop] while (true)");
                Line("{");
                _indent++;
                break;
            case Opcode.@break:
                Line("break;");
                break;
            case Opcode.breakc:
                Line($"if ({Cond(inst, ops[0])}) break;");
                break;
            case Opcode.@continue:
                Line("continue;");
                break;
            case Opcode.continuec:
                Line($"if ({Cond(inst, ops[0])}) continue;");
                break;
            case Opcode.@switch:
                Line($"switch ({Src(ops[0], new[] { 0 }, T.I)})");
                Line("{");
                _indent++;
                break;
            case Opcode.@case:
                Line($"case {Src(ops[0], new[] { 0 }, T.I)}:");
                break;
            case Opcode.@default:
                Line("default:");
                break;
            case Opcode.ret:
                Line("return;");
                break;
            case Opcode.retc:
                Line($"if ({Cond(inst, ops[0])}) return;");
                break;
            case Opcode.nop:
                break;
            default:
                throw new NotSupportedException($"instruction {inst.opcode}");
        }
    }

    internal static string TypeOf(T t, int n)
    {
        string s = t == T.I ? "int" : t == T.U ? "uint" : "float";
        return n == 1 ? s : $"{s}{n}";
    }

    private static string FloatOf(int n) => TypeOf(T.F, n);

    private void Bin(SHDRInstruction inst, T t, string op)
    {
        var ops = inst.operands;
        Assign(ops[0], c => $"{Paren(Src(ops[1], c, t))} {op} {Paren(Src(ops[2], c, t))}", t, inst.saturated && t == T.F);
    }

    private void Call(SHDRInstruction inst, T t, string fn, T? result = null)
    {
        var ops = inst.operands;
        string args(int[] c) => string.Join(", ", ops.Skip(1).Select(o => Src(o, c, t)));
        Assign(ops[0], c => $"{fn}({args(c)})", result ?? t, inst.saturated && (result ?? t) == T.F);
    }

    private void Cmp(SHDRInstruction inst, T t, string op)
    {
        var ops = inst.operands;
        Assign(ops[0], c => $"msk({Paren(Src(ops[1], c, t))} {op} {Paren(Src(ops[2], c, t))})", T.U, false);
    }

    private void Dot(SHDRInstruction inst, int n)
    {
        var ops = inst.operands;
        Assign(ops[0], c => $"dot({Src(ops[1], Range(n), T.F)}, {Src(ops[2], Range(n), T.F)})", T.F, inst.saturated, scalar: true,
            compScalar: c =>
            {
                string game = $"dot({Src(ops[1], Range(n), T.F)}, {Src(ops[2], Range(n), T.F)})";
                return _hooks.Stage(_cur, c, StageRole.Dot, game) ?? game;
            });
    }

    private static string BitExtract(string width, string offset, string value, int n, T t)
    {
        string ut = TypeOf(T.U, n);
        string w = $"({ut}({width}) & 31u)";
        string o = $"({ut}({offset}) & 31u)";
        if (t == T.U)
        {
            return $"({w} == 0u ? 0u : ((({ut}){value} << (32u - {w} - {o})) >> (32u - {w})))";
        }
        string it = TypeOf(T.I, n);
        return $"({w} == 0u ? 0 : ((({it}){value} << (32u - {w} - {o})) >> (32u - {w})))";
    }

    private static string BitInsert(string width, string offset, string insert, string baseValue, int n)
    {
        string ut = TypeOf(T.U, n);
        string w = $"({ut}({width}) & 31u)";
        string o = $"({ut}({offset}) & 31u)";
        string mask = $"(((1u << {w}) - 1u) << {o})";
        return $"((({insert}) << {o}) & {mask}) | (({baseValue}) & ~{mask})";
    }

    internal static int Coords(ResourceDimension d) => d switch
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

    private string Offset(SHDRInstruction inst, ResourceDimension d)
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
        Resource r = _res[ops[2].arraySizes[0]];
        string s = _samplers[ops[3].arraySizes[0]].Name;
        string uv = Src(ops[1], Range(Coords(r.Dim)), T.F);
        string off = Offset(inst, r.Dim);
        string call = inst.opcode switch
        {
            Opcode.sample => $"{r.Name}.Sample({s}, {uv}{off})",
            Opcode.sample_l => $"{r.Name}.SampleLevel({s}, {uv}, {Src(ops[4], new[] { 0 }, T.F)}{off})",
            Opcode.sample_b => $"{r.Name}.SampleBias({s}, {uv}, {Src(ops[4], new[] { 0 }, T.F)}{off})",
            Opcode.sample_d => $"{r.Name}.SampleGrad({s}, {uv}, {Src(ops[4], Range(DerivCoords(r.Dim)), T.F)}, {Src(ops[5], Range(DerivCoords(r.Dim)), T.F)}{off})",
            Opcode.sample_c => $"{r.Name}.SampleCmp({s}, {uv}, {Src(ops[4], new[] { 0 }, T.F)}{off})",
            Opcode.sample_c_lz => $"{r.Name}.SampleCmpLevelZero({s}, {uv}, {Src(ops[4], new[] { 0 }, T.F)}{off})",
            _ => $"{r.Name}.Gather({s}, {uv}{off})",
        };
        bool scalar = inst.opcode == Opcode.sample_c || inst.opcode == Opcode.sample_c_lz;
        call = ZeroRead(r, call, scalar);
        int[] swz = Select(ops[2], Range(4));
        Assign(ops[0], c => scalar ? call : $"{call}.{SwzText(c.Select(k => swz[k]).ToArray())}", r.Return, inst.saturated && r.Return == T.F, scalar: scalar);
    }

    // A texture the edits zero reads as zeros.
    private string ZeroRead(Resource r, string call, bool scalar)
    {
        if (_hooks == null || !_hooks.ZeroTexture(r.Name))
        {
            return call;
        }
        return scalar ? Literal(0, r.Return) : Vec(r.Return, new[] { Literal(0, r.Return), Literal(0, r.Return), Literal(0, r.Return), Literal(0, r.Return) });
    }

    internal static int DerivCoords(ResourceDimension d) => d switch
    {
        ResourceDimension.texture1d or ResourceDimension.texture1darray => 1,
        ResourceDimension.texture3d or ResourceDimension.texturecube or ResourceDimension.texturecubearray => 3,
        _ => 2,
    };

    private void Load(SHDRInstruction inst)
    {
        var ops = inst.operands;
        Resource r = _res[ops[2].arraySizes[0]];
        int n = Coords(r.Dim);
        string addr;
        if (r.Dim == ResourceDimension.buffer)
        {
            addr = Src(ops[1], new[] { 0 }, T.I);
        }
        else if (inst.opcode == Opcode.ldms)
        {
            addr = $"{Src(ops[1], Range(n), T.I)}, {Src(ops[3], new[] { 0 }, T.I)}";
        }
        else
        {
            addr = $"int{n + 1}({Src(ops[1], Range(n), T.I)}, {Src(ops[1], new[] { 3 }, T.I)})";
        }
        string off = Offset(inst, r.Dim);
        int[] swz = Select(ops[2], Range(4));
        string load = ZeroRead(r, $"{r.Name}.Load({addr}{off})", false);
        Assign(ops[0], c => $"{load}.{SwzText(c.Select(k => swz[k]).ToArray())}", r.Return, false);
    }

    private void LoadStructured(SHDRInstruction inst)
    {
        var ops = inst.operands; // dest, index, byte offset, buffer
        Resource r = _res[ops[3].arraySizes[0]];
        string index = Src(ops[1], new[] { 0 }, T.U);
        int[] swz = Select(ops[3], Range(4));
        bool constOffset = ops[2].operand == Operand.Immediate32;
        int offset = constOffset ? (int)ops[2].immBits[0] / 4 : 0;
        string dynOffset = constOffset ? "" : $"({Src(ops[2], new[] { 0 }, T.U)} >> 2u) + ";
        Assign(ops[0], c =>
        {
            var parts = c.Select(k =>
            {
                if (r.Stride == 4)
                {
                    return $"{r.Name}[{index}]";
                }
                return constOffset ? $"{r.Name}[{index}].v[{offset + swz[k]}]" : $"{r.Name}[{index}].v[{dynOffset}{swz[k]}]";
            }).ToList();
            return Vec(T.U, parts);
        }, T.U, false);
    }

    private void ResInfo(SHDRInstruction inst)
    {
        var ops = inst.operands; // dest, mip, resource
        Resource r = _res[ops[2].arraySizes[0]];
        int mode = (int)((inst.tokens[0] >> 11) & 3); // 0 float, 1 rcpFloat, 2 uint
        string mip = Src(ops[1], new[] { 0 }, T.U);
        Line("{");
        _indent++;
        Line("uint4 ri = 0;");
        string call = r.Dim switch
        {
            ResourceDimension.texture1d => $"{r.Name}.GetDimensions({mip}, ri.x, ri.w);",
            ResourceDimension.texture1darray => $"{r.Name}.GetDimensions({mip}, ri.x, ri.y, ri.w);",
            ResourceDimension.texture2d or ResourceDimension.texturecube => $"{r.Name}.GetDimensions({mip}, ri.x, ri.y, ri.w);",
            ResourceDimension.texture2darray or ResourceDimension.texture3d or ResourceDimension.texturecubearray => $"{r.Name}.GetDimensions({mip}, ri.x, ri.y, ri.z, ri.w);",
            _ => throw new NotSupportedException($"resinfo of {r.Dim}"),
        };
        Line(call);
        string value = mode switch
        {
            2 => "ri",
            1 => "float4(1.0 / float3(ri.xyz), float(ri.w))",
            _ => "float4(ri)",
        };
        T type = mode == 2 ? T.U : T.F;
        int[] swz = Select(ops[2], Range(4));
        Assign(ops[0], c => $"({value}).{SwzText(c.Select(k => swz[k]).ToArray())}", type, inst.saturated && type == T.F);
        _indent--;
        Line("}");
    }
}
