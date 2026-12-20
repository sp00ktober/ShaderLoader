using System.Globalization;
using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Decompile;

// Operands as typed HLSL expressions and destinations.
public partial class DxbcToHlsl
{
    // The source component each destination component reads.
    internal static int[] SourceComponents(SHDRInstructionOperand op, int[] comps)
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

    private string OperandText(SHDRInstructionOperand op, int[] comps, ScalarType t)
    {
        int index = _hooks == null ? -1 : _instruction.operands.IndexOf(op);
        if (index >= 0 && _hooks.Touches(_instructionIndex, index, -1))
        {
            return EditedText(op, index, comps, t);
        }
        return WithModifiers(op, UnmodifiedText(op, comps, t));
    }

    // The operand with replaced source components: read into a variable of bits, like registers (so the compiler folds as
    // it does for them), which the replacements change component by component, so the rest of the instruction keeps its
    // own form. One variable per operand and components.
    private string EditedText(SHDRInstructionOperand op, int index, int[] comps, ScalarType t)
    {
        string key = $"{index}:{string.Join(",", comps)}";
        if (!_editedOperandTexts.TryGetValue(key, out string text))
        {
            (bool abs, bool neg) = Modifiers(op);
            int n = comps.Length;
            string v = $"s{_instructionIndex}_{index}";
            string Part(int k) => n == 1 ? v : $"{v}.{ComponentNames[k]}";
            void ReplaceInner(int slot)
            {
                for (int k = 0; k < n; k++)
                {
                    string fix = _hooks.Read(_instructionIndex, index, comps[k], slot, Cast(Part(k), ScalarType.UInt, ScalarType.Float));
                    if (fix != null)
                    {
                        WriteLine($"{Part(k)} = {Cast(fix, ScalarType.Float, ScalarType.UInt)};");
                    }
                }
            }
            WriteLine($"{TypeName(ScalarType.UInt, n)} {v} = {UnmodifiedText(op, comps, ScalarType.UInt)};");
            ReplaceInner(0);
            bool absDone = false, negDone = false;
            if (abs && (_hooks.Touches(_instructionIndex, index, 1) || _hooks.Touches(_instructionIndex, index, 2)))
            {
                WriteLine($"{v} = asuint(abs(asfloat({v})));");
                ReplaceInner(1);
                absDone = true;
            }
            if (neg && _hooks.Touches(_instructionIndex, index, 2))
            {
                WriteLine($"{v} = asuint(-asfloat({v}));");
                ReplaceInner(2);
                negDone = true;
            }
            text = Cast(v, ScalarType.UInt, ScalarType.Float);
            if (abs && !absDone)
            {
                text = $"abs({text})";
            }
            if (neg && !negDone)
            {
                text = $"-{Paren(text)}";
            }
            _editedOperandTexts[key] = text;
        }
        return Cast(text, ScalarType.Float, t);
    }

    internal static (bool Abs, bool Neg) Modifiers(SHDRInstructionOperand op)
    {
        int mod = op.extended && (op.extendedData & 0x3f) == 1 ? (op.extendedData >> 6) & 3 : 0;
        return ((mod & 2) != 0, (mod & 1) != 0);
    }

    private static string WithModifiers(SHDRInstructionOperand op, string expr)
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

    private string UnmodifiedText(SHDRInstructionOperand op, int[] comps, ScalarType t)
    {
        int[] sel = SourceComponents(op, comps);
        return op.operand switch
        {
            Operand.Immediate32 => Immediate(op, comps, t),
            Operand.ConstantBuffer => CBufferRead(op, sel, t),
            Operand.ImmediateConstantBuffer => Cast($"icb[{IndexText(op, 0)}].{Swizzle(sel)}", ScalarType.UInt, t),
            Operand.Temp => Cast($"r{op.arraySizes[0]}.{Swizzle(sel)}", ScalarType.UInt, t),
            Operand.IndexableTemp => Cast($"x{op.arraySizes[0]}[{IndexText(op, 1)}].{Swizzle(sel)}", ScalarType.UInt, t),
            Operand.Input => Cast(InputRegister(op) + "." + Swizzle(sel), ScalarType.Float, t),
            Operand.Output => Cast($"o{op.arraySizes[0]}.{Swizzle(sel)}", ScalarType.UInt, t),
            Operand.InputPrimitiveID => Cast(Broadcast("in_SV_PrimitiveID", sel.Length), ScalarType.UInt, t),
            Operand.InputCoverageMask => Cast(Broadcast("in_SV_Coverage", sel.Length), ScalarType.UInt, t),
            _ => throw new NotSupportedException($"source operand {op.operand}"),
        };
    }

    internal static bool HasModifier(SHDRInstructionOperand op) => op.extended && (op.extendedData & 0x3f) == 1 && ((op.extendedData >> 6) & 3) != 0;

    private string InputRegister(SHDRInstructionOperand op)
    {
        if (op.subOperands.Length > 0 && op.subOperands[op.indexDims - 1] != null)
        {
            throw new NotSupportedException("relative input register");
        }
        return $"v{op.arraySizes[op.indexDims - 1]}";
    }

    // The index of dimension dim: an immediate, or a register plus an immediate.
    private string IndexText(SHDRInstructionOperand op, int dim)
    {
        SHDRInstructionOperand? rel = dim < op.subOperands.Length ? op.subOperands[dim] : null;
        if (rel == null)
        {
            return op.arraySizes[dim].ToString(CultureInfo.InvariantCulture);
        }
        string r = OperandText(rel, new[] { 0 }, ScalarType.Int);
        return op.registerNumber == 0 ? r : $"{r} + {op.registerNumber}";
    }

    private static string Immediate(SHDRInstructionOperand op, int[] comps, ScalarType t)
    {
        var parts = new List<string>();
        foreach (int c in comps)
        {
            uint bits = op.immBits.Length == 1 ? op.immBits[0] : op.immBits[c];
            parts.Add(Literal(bits, t));
        }
        return Vector(t, parts);
    }

    private CBufferComponent LocateComponent(CBuffer cb, int row, string relExpr, int c)
    {
        int addr = row * 16 + c * 4;
        CBufferMember m = cb.Members.FirstOrDefault(x => addr >= x.Start && addr < x.End);
        var slot = new CBufferComponent { Member = m, Type = m?.Type ?? ScalarType.Float, MemberComponent = relExpr == null && m != null ? (addr - m.Start) / 4 : -1 };
        if (m == null)
        {
            slot.Base = "0";
            slot.Swizzle = "";
        }
        else if (m.RawRows)
        {
            int r = (addr - m.Start) / 16;
            string idx = relExpr == null ? $"{r}" : (r == 0 ? relExpr : $"{relExpr} + {r}");
            slot.Base = $"{MemberText(m)}[{idx}]";
            slot.Swizzle = ComponentNames[c];
            slot.Type = ScalarType.Float;
        }
        else if (m.Matrix)
        {
            int perElement = 16 * m.Columns;
            int e = (addr - m.Start) / perElement;
            int within = (addr - m.Start) % perElement;
            int column = within / 16, rowIndex = within % 16 / 4;
            slot.Base = m.ArraySize > 0 ? $"{MemberText(m)}[{e}]" : MemberText(m);
            slot.Swizzle = $"_m{rowIndex}{column}";
        }
        else if (m.ArraySize > 0)
        {
            int e = (addr - m.Start) / 16;
            int k = (addr - m.Start) % 16 / 4;
            slot.Base = $"{MemberText(m)}[{e}]";
            slot.Swizzle = m.ComponentCount == 1 ? "x" : ComponentNames[k];
        }
        else
        {
            slot.Base = MemberText(m);
            slot.Swizzle = ComponentNames[(addr - m.Start) / 4];
        }
        if (m != null && _hooks != null && _hooks.ZeroMember(m.Name))
        {
            slot.Base = "0";
            slot.Swizzle = "";
            slot.Member = null;
        }
        return slot;
    }

    // An edit's text is cast to the member's type: asuint of an integer literal is not the float's bits.
    private string MemberText(CBufferMember m)
    {
        if (!(_hooks?.ReadMember(m.Name) is string text))
        {
            return m.Name;
        }
        return m.Matrix || m.RawRows || m.ArraySize > 0 ? $"({text})" : $"(({TypeName(m.Type, m.ComponentCount)})({text}))";
    }

    // The row of a constant buffer operand and whether it is relative (a register plus the row).
    internal static int CBufferRow(SHDRInstructionOperand op, out bool relative)
    {
        relative = op.subOperands.Length > 1 && op.subOperands[1] != null;
        return relative ? op.registerNumber : op.arraySizes[1];
    }

    // The slot of source component c of a constant buffer operand; the buffer must have named members.
    internal CBufferComponent CBufferComponentOf(SHDRInstructionOperand op, int c)
    {
        CBuffer cb = _cbuffers[op.arraySizes[0]];
        int row = CBufferRow(op, out bool relative);
        return LocateComponent(cb, row, relative ? "" : null, c);
    }

    internal bool IsRawCBuffer(SHDRInstructionOperand op) => _cbuffers[op.arraySizes[0]].Raw;

    // A constant buffer read: each component from the member that holds it, as the member's type.
    private string CBufferRead(SHDRInstructionOperand op, int[] sel, ScalarType t)
    {
        int slot = op.arraySizes[0];
        CBuffer cb = _cbuffers[slot];
        int row = CBufferRow(op, out bool relative);
        string relExpr = relative ? OperandText(op.subOperands[1], new[] { 0 }, ScalarType.Int) : null;
        if (cb.Raw)
        {
            string idx = relExpr == null ? $"{row}" : (row == 0 ? relExpr : $"{relExpr} + {row}");
            return Cast($"cb{slot}[{idx}].{Swizzle(sel)}", ScalarType.Float, t);
        }

        // Runs of components from the same base (member, element) merge into one swizzle.
        var groups = new List<(string Base, ScalarType Type, StringBuilder Swizzle)>();
        foreach (int c in sel)
        {
            CBufferComponent at = LocateComponent(cb, row, relExpr, c);
            ScalarType type = at.Member == null ? t : at.Type;
            var last = groups.Count > 0 ? groups[groups.Count - 1] : default;
            if (groups.Count > 0 && last.Base == at.Base && at.Base != "0")
            {
                last.Swizzle.Append(at.Swizzle);
            }
            else
            {
                groups.Add((at.Base, type, new StringBuilder(at.Swizzle)));
            }
        }
        var parts = new List<string>();
        foreach (var g in groups)
        {
            string text = g.Base == "0" ? Literal(0, t) : $"{g.Base}.{g.Swizzle}";
            parts.Add(g.Base == "0" ? text : Cast(text, g.Type, t));
        }
        if (parts.Count == 1)
        {
            return parts[0];
        }
        // Mixed groups: each part's width is its swizzle's.
        return $"{(t == ScalarType.Int ? "int" : t == ScalarType.UInt ? "uint" : "float")}{sel.Length}({string.Join(", ", parts)})";
    }

    // Temps and outputs hold bits (uint4), so fxc can't fold integer bit patterns as float denormals to 0; oDepth is float.
    private (string Lhs, int[] Comps, ScalarType Storage)? TargetOf(SHDRInstructionOperand op)
    {
        switch (op.operand)
        {
            case Operand.Null:
                return null;
            case Operand.OutputDepth:
            case Operand.OutputDepthGreaterEqual:
            case Operand.OutputDepthLessEqual:
                return ("oDepth", new[] { 0 }, ScalarType.Float);
        }
        int[] comps = op.components == 4 && op.componentMode == 0 ? op.swizzle : new[] { 0 };
        string mask = "." + Swizzle(comps);
        string reg = op.operand switch
        {
            Operand.Temp => $"r{op.arraySizes[0]}",
            Operand.Output => $"o{op.arraySizes[0]}",
            Operand.IndexableTemp => $"x{op.arraySizes[0]}[{IndexText(op, 1)}]",
            _ => throw new NotSupportedException($"destination operand {op.operand}"),
        };
        return (reg + mask, comps, ScalarType.UInt);
    }
}
