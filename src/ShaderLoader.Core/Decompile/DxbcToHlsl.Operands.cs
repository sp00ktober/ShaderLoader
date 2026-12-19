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
    internal static int[] Select(SHDRInstructionOperand op, int[] comps)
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

    internal static string Convert(string expr, T from, T to)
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
        int index = _hooks == null ? -1 : _curInst.operands.IndexOf(op);
        if (index >= 0 && _hooks.Touches(_cur, index, -1))
        {
            return SrcEdited(op, index, comps, t);
        }
        return Modify(op, SrcBase(op, comps, t));
    }

    // The operand with replaced source components: read into a variable of bits, like registers (so the compiler folds as
    // it does for them), which the replacements change component by component, so the rest of the instruction keeps its
    // own form. One variable per operand and components.
    private string SrcEdited(SHDRInstructionOperand op, int index, int[] comps, T t)
    {
        string key = $"{index}:{string.Join(",", comps)}";
        if (!_operandTemps.TryGetValue(key, out string text))
        {
            (bool abs, bool neg) = Modifiers(op);
            int n = comps.Length;
            string v = $"s{_cur}_{index}";
            string Part(int k) => n == 1 ? v : $"{v}.{Swz[k]}";
            void Fix(int slot)
            {
                for (int k = 0; k < n; k++)
                {
                    string fix = _hooks.Read(_cur, index, comps[k], slot, Convert(Part(k), T.U, T.F));
                    if (fix != null)
                    {
                        Line($"{Part(k)} = {Convert(fix, T.F, T.U)};");
                    }
                }
            }
            Line($"{TypeOf(T.U, n)} {v} = {SrcBase(op, comps, T.U)};");
            Fix(0);
            bool absDone = false, negDone = false;
            if (abs && (_hooks.Touches(_cur, index, 1) || _hooks.Touches(_cur, index, 2)))
            {
                Line($"{v} = asuint(abs(asfloat({v})));");
                Fix(1);
                absDone = true;
            }
            if (neg && _hooks.Touches(_cur, index, 2))
            {
                Line($"{v} = asuint(-asfloat({v}));");
                Fix(2);
                negDone = true;
            }
            text = Convert(v, T.U, T.F);
            if (abs && !absDone)
            {
                text = $"abs({text})";
            }
            if (neg && !negDone)
            {
                text = $"-{Paren(text)}";
            }
            _operandTemps[key] = text;
        }
        return Convert(text, T.F, t);
    }

    internal static (bool Abs, bool Neg) Modifiers(SHDRInstructionOperand op)
    {
        int mod = op.extended && (op.extendedData & 0x3f) == 1 ? (op.extendedData >> 6) & 3 : 0;
        return ((mod & 2) != 0, (mod & 1) != 0);
    }

    private static string Modify(SHDRInstructionOperand op, string expr)
    {
        (bool abs, bool neg) = Modifiers(op);
        if (abs)
        {
            expr = $"abs({expr})";
        }
        if (neg)
        {
            expr = $"-{Paren(expr)}";
        }
        return expr;
    }

    private string SrcBase(SHDRInstructionOperand op, int[] comps, T t)
    {
        int[] sel = Select(op, comps);
        return op.operand switch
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
    }

    internal static bool Modified(SHDRInstructionOperand op) => op.extended && (op.extendedData & 0x3f) == 1 && ((op.extendedData >> 6) & 3) != 0;

    private static string Broadcast(string scalar, int n) => n == 1 ? scalar : $"{scalar}.{new string('x', n)}";

    internal static string Paren(string expr)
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

    // Where one component of a constant buffer read lives: the member and its component, or a gap (Member null).
    internal struct CBufferSlot
    {
        public Member Member;
        public string Base, Comp; // the member (or its element or row) and the swizzle text of this component
        public bool Matrix;
        public T Type;
        public int Index; // the component's position in the member in dwords, -1 when the row is relative
    }

    private CBufferSlot Locate(CBuffer cb, int row, string relExpr, int c)
    {
        int addr = row * 16 + c * 4;
        Member m = cb.Members.FirstOrDefault(x => addr >= x.Start && addr < x.End);
        var slot = new CBufferSlot { Member = m, Type = m?.Type ?? T.F, Index = relExpr == null && m != null ? (addr - m.Start) / 4 : -1 };
        if (m == null)
        {
            slot.Base = "0";
            slot.Comp = "";
        }
        else if (m.RawRows)
        {
            int r = (addr - m.Start) / 16;
            string idx = relExpr == null ? $"{r}" : (r == 0 ? relExpr : $"{relExpr} + {r}");
            slot.Base = $"{MemberText(m)}[{idx}]";
            slot.Comp = Swz[c];
            slot.Type = T.F;
        }
        else if (m.Matrix)
        {
            int perElement = 16 * m.Columns;
            int e = (addr - m.Start) / perElement;
            int within = (addr - m.Start) % perElement;
            int column = within / 16, rowIndex = within % 16 / 4;
            slot.Base = m.ArraySize > 0 ? $"{MemberText(m)}[{e}]" : MemberText(m);
            slot.Comp = $"_m{rowIndex}{column}";
            slot.Matrix = true;
        }
        else if (m.ArraySize > 0)
        {
            int e = (addr - m.Start) / 16;
            int k = (addr - m.Start) % 16 / 4;
            slot.Base = $"{MemberText(m)}[{e}]";
            slot.Comp = m.Dim == 1 ? "x" : Swz[k];
        }
        else
        {
            slot.Base = MemberText(m);
            slot.Comp = Swz[(addr - m.Start) / 4];
        }
        if (m != null && _hooks != null && _hooks.ZeroMember(m.Name))
        {
            slot.Base = "0";
            slot.Comp = "";
            slot.Member = null;
        }
        return slot;
    }

    // An edit's text is cast to the member's type: asuint of an integer literal is not the float's bits.
    private string MemberText(Member m)
    {
        if (!(_hooks?.ReadMember(m.Name) is string text))
        {
            return m.Name;
        }
        return m.Matrix || m.RawRows || m.ArraySize > 0 ? $"({text})" : $"(({TypeOf(m.Type, m.Dim)})({text}))";
    }

    // The row of a constant buffer operand and whether it is relative (a register plus the row).
    internal static int CBufferRow(SHDRInstructionOperand op, out bool relative)
    {
        relative = op.subOperands.Length > 1 && op.subOperands[1] != null;
        return relative ? op.registerNumber : op.arraySizes[1];
    }

    // The slot of source component c of a constant buffer operand; the buffer must have named members.
    internal CBufferSlot CBufferSlotOf(SHDRInstructionOperand op, int c)
    {
        CBuffer cb = _cbs[op.arraySizes[0]];
        int row = CBufferRow(op, out bool relative);
        return Locate(cb, row, relative ? "" : null, c);
    }

    internal bool IsRawCBuffer(SHDRInstructionOperand op) => _cbs[op.arraySizes[0]].Raw;

    // A constant buffer read: each component from the member that holds it, as the member's type.
    private string CBufferRead(SHDRInstructionOperand op, int[] sel, T t)
    {
        int slot = op.arraySizes[0];
        CBuffer cb = _cbs[slot];
        int row = CBufferRow(op, out bool relative);
        string relExpr = relative ? Src(op.subOperands[1], new[] { 0 }, T.I) : null;
        if (cb.Raw)
        {
            string idx = relExpr == null ? $"{row}" : (row == 0 ? relExpr : $"{relExpr} + {row}");
            return Convert($"cb{slot}[{idx}].{SwzText(sel)}", T.F, t);
        }

        // Runs of components from the same base (member, element) merge into one swizzle.
        var groups = new List<(string Base, T Type, StringBuilder Swizzle, bool MatrixSwz)>();
        foreach (int c in sel)
        {
            CBufferSlot at = Locate(cb, row, relExpr, c);
            T type = at.Member == null ? t : at.Type;
            var last = groups.Count > 0 ? groups[groups.Count - 1] : default;
            if (groups.Count > 0 && last.Base == at.Base && at.Base != "0")
            {
                last.Swizzle.Append(at.Comp);
            }
            else
            {
                groups.Add((at.Base, type, new StringBuilder(at.Comp), at.Matrix));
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
