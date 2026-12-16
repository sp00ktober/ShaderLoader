using System.Globalization;
using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using USCSandbox.Processor;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;

namespace ShaderLoader.Decompile;

// Operands as typed HLSL expressions and destinations.
public partial class DxbcToHlsl
{
    // The source component each destination component reads.
    private static int[] Select(SHDRInstructionOperand op, int[] comps)
    {
        var sel = new int[comps.Length];
        for (int i = 0; i < comps.Length; i++)
        {
            int c = comps[i];
            if (op.components == 4)
            {
                sel[i] = op.componentMode switch
                {
                    1 => op.swizzle[c],
                    2 => op.swizzle[0],
                    _ => op.swizzle.Length > 0 ? op.swizzle[Math.Min(i, op.swizzle.Length - 1)] : c,
                };
            }
            else
            {
                sel[i] = op.components == 1 ? 0 : c;
            }
        }
        return sel;
    }

    private static int[] Range(int n) => Enumerable.Range(0, n).ToArray();

    private static string Vec(T t, IList<string> parts)
    {
        if (parts.Count == 1)
        {
            return parts[0];
        }
        string scalar = t == T.I ? "int" : t == T.U ? "uint" : "float";
        return $"{scalar}{parts.Count}({string.Join(", ", parts)})";
    }

    private static string Convert(string expr, T from, T to)
    {
        if (from == to)
        {
            return expr;
        }
        return to switch
        {
            T.F => $"asfloat({expr})",
            T.I => $"asint({expr})",
            _ => $"asuint({expr})",
        };
    }

    private string Src(SHDRInstructionOperand op, int[] comps, T t)
    {
        int[] sel = Select(op, comps);
        string expr = op.operand switch
        {
            Operand.Immediate32 => Immediate(op, comps, t),
            Operand.ConstantBuffer => CBufferRead(op, sel, t),
            Operand.ImmediateConstantBuffer => Convert($"icb[{IndexExpr(op, 0)}].{SwzText(sel)}", T.U, t),
            Operand.Temp => Convert($"r{op.arraySizes[0]}.{SwzText(sel)}", T.U, t),
            Operand.IndexableTemp => Convert($"x{op.arraySizes[0]}[{IndexExpr(op, 1)}].{SwzText(sel)}", T.U, t),
            Operand.Input => Convert(InputRegister(op) + "." + SwzText(sel), T.F, t),
            Operand.Output => Convert($"o{op.arraySizes[0]}.{SwzText(sel)}", T.U, t),
            Operand.InputPrimitiveID => Convert(Broadcast("in_SV_PrimitiveID", sel.Length), T.U, t),
            Operand.InputCoverageMask => Convert(Broadcast("in_SV_Coverage", sel.Length), T.U, t),
            _ => throw new NotSupportedException($"source operand {op.operand}"),
        };
        int mod = op.extended && (op.extendedData & 0x3f) == 1 ? (op.extendedData >> 6) & 3 : 0;
        if ((mod & 2) != 0)
        {
            expr = $"abs({expr})";
        }
        if ((mod & 1) != 0)
        {
            expr = $"-{Paren(expr)}";
        }
        return expr;
    }

    private static bool Modified(SHDRInstructionOperand op) => op.extended && (op.extendedData & 0x3f) == 1 && ((op.extendedData >> 6) & 3) != 0;

    private static string Broadcast(string scalar, int n) => n == 1 ? scalar : $"{scalar}.{new string('x', n)}";

    private static string Paren(string expr)
    {
        foreach (char c in expr)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.'))
            {
                return $"({expr})";
            }
        }
        return expr;
    }

    private static string SwzText(int[] sel)
    {
        var sb = new StringBuilder();
        foreach (int s in sel)
        {
            sb.Append(Swz[s]);
        }
        return sb.ToString();
    }

    private string InputRegister(SHDRInstructionOperand op)
    {
        if (op.subOperands.Length > 0 && op.subOperands[op.indexDims - 1] != null)
        {
            throw new NotSupportedException("relative input register");
        }
        return $"v{op.arraySizes[op.indexDims - 1]}";
    }

    // The index of dimension dim: an immediate, or a register plus an immediate.
    private string IndexExpr(SHDRInstructionOperand op, int dim)
    {
        SHDRInstructionOperand? rel = dim < op.subOperands.Length ? op.subOperands[dim] : null;
        if (rel == null)
        {
            return op.arraySizes[dim].ToString(CultureInfo.InvariantCulture);
        }
        string r = Src(rel, new[] { 0 }, T.I);
        return op.registerNumber == 0 ? r : $"{r} + {op.registerNumber}";
    }

    private static string Immediate(SHDRInstructionOperand op, int[] comps, T t)
    {
        var parts = new List<string>();
        foreach (int c in comps)
        {
            uint bits = op.immBits.Length == 1 ? op.immBits[0] : op.immBits[c];
            parts.Add(Literal(bits, t));
        }
        return Vec(t, parts);
    }

    private static string Literal(uint bits, T t)
    {
        switch (t)
        {
            case T.I:
                return bits == 0x80000000u ? "asint(0x80000000u)" : ((int)bits < 0 ? $"({(int)bits})" : $"{(int)bits}");
            case T.U:
                return bits < 0x10000u ? $"{bits}u" : $"0x{bits:x8}u";
            default:
                return FloatLiteral(bits);
        }
    }

    private static string FloatLiteral(uint bits)
    {
        float f = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
        bool denormal = (bits & 0x7f800000u) == 0 && (bits & 0x007fffffu) != 0;
        if (float.IsNaN(f) || float.IsInfinity(f) || denormal || bits == 0x80000000u)
        {
            return $"asfloat(0x{bits:x8}u)";
        }
        foreach (string format in new[] { "R", "G9" })
        {
            string text = f.ToString(format, CultureInfo.InvariantCulture).Replace("E", "e");
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float back)
                && BitConverter.ToUInt32(BitConverter.GetBytes(back), 0) == bits)
            {
                if (text.IndexOf('.') < 0 && text.IndexOf('e') < 0)
                {
                    text += ".0";
                }
                return f < 0 ? $"({text})" : text;
            }
        }
        return $"asfloat(0x{bits:x8}u)";
    }

    // A constant buffer read: each component from the member that holds it, as the member's type.
    private string CBufferRead(SHDRInstructionOperand op, int[] sel, T t)
    {
        int slot = op.arraySizes[0];
        CBuffer cb = _cbs[slot];
        bool relative = op.subOperands.Length > 1 && op.subOperands[1] != null;
        int row = relative ? op.registerNumber : op.arraySizes[1];
        string? relExpr = relative ? Src(op.subOperands[1], new[] { 0 }, T.I) : null;
        if (cb.Raw)
        {
            string idx = relExpr == null ? $"{row}" : (row == 0 ? relExpr : $"{relExpr} + {row}");
            return Convert($"cb{slot}[{idx}].{SwzText(sel)}", T.F, t);
        }

        // Runs of components from the same base (member, element) merge into one swizzle.
        var groups = new List<(string Base, T Type, StringBuilder Swizzle, bool MatrixSwz)>();
        foreach (int c in sel)
        {
            int addr = row * 16 + c * 4;
            Member? m = cb.Members.FirstOrDefault(x => addr >= x.Start && addr < x.End);
            string baseExpr;
            string comp;
            bool matrixSwz = false;
            T type = m?.Type ?? T.F;
            if (m == null)
            {
                baseExpr = "0";
                comp = "";
                type = t;
            }
            else if (m.RawRows)
            {
                int r = (addr - m.Start) / 16;
                string idx = relExpr == null ? $"{r}" : (r == 0 ? relExpr : $"{relExpr} + {r}");
                baseExpr = $"{m.Name}[{idx}]";
                comp = Swz[c];
                type = T.F;
            }
            else if (m.Matrix)
            {
                int perElement = 16 * m.Columns;
                int e = (addr - m.Start) / perElement;
                int within = (addr - m.Start) % perElement;
                int column = within / 16, rowIndex = within % 16 / 4;
                baseExpr = m.ArraySize > 0 ? $"{m.Name}[{e}]" : m.Name;
                comp = $"_m{rowIndex}{column}";
                matrixSwz = true;
            }
            else if (m.ArraySize > 0)
            {
                int e = (addr - m.Start) / 16;
                int k = (addr - m.Start) % 16 / 4;
                baseExpr = $"{m.Name}[{e}]";
                comp = m.Dim == 1 ? "x" : Swz[k];
            }
            else
            {
                int k = (addr - m.Start) / 4;
                baseExpr = m.Name;
                comp = Swz[k];
            }
            var last = groups.Count > 0 ? groups[groups.Count - 1] : default;
            if (groups.Count > 0 && last.Base == baseExpr && baseExpr != "0")
            {
                last.Swizzle.Append(comp);
            }
            else
            {
                groups.Add((baseExpr, type, new StringBuilder(comp), matrixSwz));
            }
        }
        var parts = new List<string>();
        foreach (var g in groups)
        {
            string text = g.Base == "0" ? Literal(0, t) : $"{g.Base}.{g.Swizzle}";
            parts.Add(g.Base == "0" ? text : Convert(text, g.Type, t));
        }
        if (parts.Count == 1)
        {
            return parts[0];
        }
        // Mixed groups: each part's width is its swizzle's.
        return $"{(t == T.I ? "int" : t == T.U ? "uint" : "float")}{sel.Length}({string.Join(", ", parts)})";
    }

    // Temps and outputs hold bits (uint4), so fxc can't fold integer bit patterns as float denormals to 0; oDepth is float.
    private (string Lhs, int[] Comps, T Storage)? Dst(SHDRInstructionOperand op)
    {
        switch (op.operand)
        {
            case Operand.Null:
                return null;
            case Operand.OutputDepth:
            case Operand.OutputDepthGreaterEqual:
            case Operand.OutputDepthLessEqual:
                return ("oDepth", new[] { 0 }, T.F);
        }
        int[] comps = op.components == 4 && op.componentMode == 0 ? op.swizzle : new[] { 0 };
        string mask = "." + SwzText(comps);
        string reg = op.operand switch
        {
            Operand.Temp => $"r{op.arraySizes[0]}",
            Operand.Output => $"o{op.arraySizes[0]}",
            Operand.IndexableTemp => $"x{op.arraySizes[0]}[{IndexExpr(op, 1)}]",
            _ => throw new NotSupportedException($"destination operand {op.operand}"),
        };
        return (reg + mask, comps, T.U);
    }
}
