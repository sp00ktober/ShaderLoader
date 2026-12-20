using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using static ShaderLoader.Decompile.HlslText;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Decompile;

// Reads of constant buffers: each component comes from the member that holds it.
public partial class DxbcToHlsl
{
    // The row of a constant buffer operand and whether it is relative (a register plus the row).
    internal static int CBufferRow(SHDRInstructionOperand operand, out bool relative)
    {
        relative = IsRelative(operand);
        return relative ? operand.registerNumber : operand.arraySizes[1];
    }

    // The member and component that source component `component` of a constant buffer operand reads; the buffer must have named members.
    internal CBufferComponent CBufferComponentOf(SHDRInstructionOperand operand, int component)
    {
        CBuffer buffer = _cbuffers[operand.arraySizes[0]];
        int row = CBufferRow(operand, out bool relative);
        return LocateComponent(buffer, row, relative ? "" : null, component);
    }

    internal bool IsRawCBuffer(SHDRInstructionOperand operand) => _cbuffers[operand.arraySizes[0]].Raw;

    // relativeText: the register of a relative row, null when the row is an immediate.
    private CBufferComponent LocateComponent(CBuffer buffer, int row, string relativeText, int component)
    {
        int byteOffset = row * 16 + component * 4;
        CBufferMember member = buffer.Members.FirstOrDefault(m => byteOffset >= m.Start && byteOffset < m.End);
        int offsetInMember = member == null ? 0 : byteOffset - member.Start;
        var located = new CBufferComponent
        {
            Member = member,
            Type = member?.Type ?? Float,
            MemberComponent = relativeText == null && member != null ? offsetInMember / 4 : -1,
        };
        if (member == null)
        {
            located.Base = "0";
            located.Swizzle = "";
        }
        else if (member.RawRows)
        {
            int rowInMember = offsetInMember / 16;
            string index = relativeText == null ? $"{rowInMember}" : (rowInMember == 0 ? relativeText : $"{relativeText} + {rowInMember}");
            located.Base = $"{MemberText(member)}[{index}]";
            located.Swizzle = ComponentNames[component];
            located.Type = Float;
        }
        else if (member.Matrix)
        {
            int bytesPerElement = 16 * member.Columns;
            int element = offsetInMember / bytesPerElement;
            int withinElement = offsetInMember % bytesPerElement;
            int column = withinElement / 16, matrixRow = withinElement % 16 / 4;
            located.Base = member.ArraySize > 0 ? $"{MemberText(member)}[{element}]" : MemberText(member);
            located.Swizzle = $"_m{matrixRow}{column}";
        }
        else if (member.ArraySize > 0)
        {
            int element = offsetInMember / 16;
            located.Base = $"{MemberText(member)}[{element}]";
            located.Swizzle = member.ComponentCount == 1 ? "x" : ComponentNames[offsetInMember % 16 / 4];
        }
        else
        {
            located.Base = MemberText(member);
            located.Swizzle = ComponentNames[offsetInMember / 4];
        }
        if (member != null && _hooks != null && _hooks.IsZeroed(member.Name))
        {
            located.Base = "0";
            located.Swizzle = "";
            located.Member = null;
        }
        return located;
    }

    // An edit's text is cast to the member's type: asuint of an integer literal is not the float's bits.
    private string MemberText(CBufferMember member)
    {
        if (!(_hooks?.InputExpression(member.Name) is string text))
        {
            return member.Name;
        }
        return member.Matrix || member.RawRows || member.ArraySize > 0 ? $"({text})" : $"(({TypeName(member.Type, member.ComponentCount)})({text}))";
    }

    // A constant buffer read: each component from the member that holds it, as the member's type.
    private string CBufferRead(SHDRInstructionOperand operand, int[] selection, ScalarType type)
    {
        int slot = operand.arraySizes[0];
        CBuffer buffer = _cbuffers[slot];
        int row = CBufferRow(operand, out bool relative);
        string relativeText = relative ? OperandText(operand.subOperands[1], Int) : null;
        if (buffer.Raw)
        {
            string index = relativeText == null ? $"{row}" : (row == 0 ? relativeText : $"{relativeText} + {row}");
            return Cast($"cb{slot}[{index}].{Swizzle(selection)}", Float, type);
        }

        // Runs of components from the same base (member, element) merge into one swizzle.
        var runs = new List<(string Base, ScalarType Type, StringBuilder Swizzle)>();
        foreach (int component in selection)
        {
            CBufferComponent located = LocateComponent(buffer, row, relativeText, component);
            if (runs.Count > 0 && runs[runs.Count - 1].Base == located.Base && located.Base != "0")
            {
                runs[runs.Count - 1].Swizzle.Append(located.Swizzle);
            }
            else
            {
                runs.Add((located.Base, located.Member == null ? type : located.Type, new StringBuilder(located.Swizzle)));
            }
        }
        var parts = new List<string>();
        foreach (var run in runs)
        {
            parts.Add(run.Base == "0" ? Literal(0, type) : Cast($"{run.Base}.{run.Swizzle}", run.Type, type));
        }
        // Mixed runs: each part's width is its swizzle's.
        return parts.Count == 1 ? parts[0] : $"{TypeName(type, selection.Length)}({string.Join(", ", parts)})";
    }
}
