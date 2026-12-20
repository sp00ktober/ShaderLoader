using System.Globalization;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using static ShaderLoader.Decompile.HlslText;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Decompile;

// Operands as typed HLSL expressions, and destinations.
public partial class DxbcToHlsl
{
    // The source component each of the given destination components reads.
    internal static int[] SourceComponents(SHDRInstructionOperand operand, int[] components)
    {
        var selection = new int[components.Length];
        for (int i = 0; i < components.Length; i++)
        {
            int component = components[i];
            if (operand.components == 4)
            {
                selection[i] = operand.componentMode switch
                {
                    1 => operand.swizzle[component],
                    2 => operand.swizzle[0],
                    _ => operand.swizzle.Length > 0 ? operand.swizzle[Math.Min(i, operand.swizzle.Length - 1)] : component,
                };
            }
            else
            {
                selection[i] = operand.components == 1 ? 0 : component;
            }
        }
        return selection;
    }

    private static int[] ComponentRange(int count) => Enumerable.Range(0, count).ToArray();

    // The components an instruction stores: the destination's mask, or the one of a scalar.
    internal static int[] DestinationComponents(SHDRInstructionOperand operand) =>
        operand.components == 4 && operand.componentMode == 0 ? operand.swizzle : new[] { 0 };

    internal static bool IsDepth(SHDRInstructionOperand operand) =>
        operand.operand == Operand.OutputDepth || operand.operand == Operand.OutputDepthGreaterEqual || operand.operand == Operand.OutputDepthLessEqual;

    // An index that is a register plus an immediate, not an immediate alone.
    internal static bool IsRelative(SHDRInstructionOperand operand) => operand.subOperands.Length > 1 && operand.subOperands[1] != null;

    // The first component of the operand, as the type.
    private string OperandText(SHDRInstructionOperand operand, ScalarType type) => OperandText(operand, new[] { 0 }, type);

    private string OperandText(SHDRInstructionOperand operand, int[] components, ScalarType type)
    {
        int operandIndex = _hooks == null ? -1 : _instruction.operands.IndexOf(operand);
        if (operandIndex >= 0 && _hooks.EditsOperand(_instructionIndex, operandIndex))
        {
            return EditedText(operand, operandIndex, components, type);
        }
        return WithModifiers(operand, UnmodifiedText(operand, components, type));
    }

    // The operand with replaced source components: read into a variable of bits, like registers (so the compiler folds as
    // it does for them), which the replacements change component by component, so the rest of the instruction keeps its
    // own form. One variable per operand and components.
    private string EditedText(SHDRInstructionOperand operand, int operandIndex, int[] components, ScalarType type)
    {
        string key = $"{operandIndex}:{string.Join(",", components)}";
        if (!_editedOperandTexts.TryGetValue(key, out string text))
        {
            (bool abs, bool negate) = Modifiers(operand);
            string variable = $"s{_instructionIndex}_{operandIndex}";
            WriteLine($"{TypeName(UInt, components.Length)} {variable} = {UnmodifiedText(operand, components, UInt)};");
            ReplaceRead(operandIndex, components, variable, ReadStep.Loaded);
            bool absDone = false, negateDone = false;
            if (abs && (_hooks.EditsOperand(_instructionIndex, operandIndex, ReadStep.AfterAbs) || _hooks.EditsOperand(_instructionIndex, operandIndex, ReadStep.AfterNegation)))
            {
                WriteLine($"{variable} = asuint(abs(asfloat({variable})));");
                ReplaceRead(operandIndex, components, variable, ReadStep.AfterAbs);
                absDone = true;
            }
            if (negate && _hooks.EditsOperand(_instructionIndex, operandIndex, ReadStep.AfterNegation))
            {
                WriteLine($"{variable} = asuint(-asfloat({variable}));");
                ReplaceRead(operandIndex, components, variable, ReadStep.AfterNegation);
                negateDone = true;
            }
            text = Cast(variable, UInt, Float);
            if (abs && !absDone)
            {
                text = $"abs({text})";
            }
            if (negate && !negateDone)
            {
                text = $"-{Paren(text)}";
            }
            _editedOperandTexts[key] = text;
        }
        return Cast(text, Float, type);
    }

    // Writes the replacements of one step of the read, component by component.
    private void ReplaceRead(int operandIndex, int[] components, string variable, ReadStep step)
    {
        for (int i = 0; i < components.Length; i++)
        {
            string part = components.Length == 1 ? variable : $"{variable}.{ComponentNames[i]}";
            string replacement = _hooks.EditedRead(_instructionIndex, operandIndex, components[i], step, Cast(part, UInt, Float));
            if (replacement != null)
            {
                WriteLine($"{part} = {Cast(replacement, Float, UInt)};");
            }
        }
    }

    internal static (bool Abs, bool Negate) Modifiers(SHDRInstructionOperand operand)
    {
        int modifiers = operand.extended && (operand.extendedData & 0x3f) == 1 ? (operand.extendedData >> 6) & 3 : 0;
        return ((modifiers & 2) != 0, (modifiers & 1) != 0);
    }

    internal static bool HasModifier(SHDRInstructionOperand operand) => Modifiers(operand) != (false, false);

    private static string WithModifiers(SHDRInstructionOperand operand, string expression)
    {
        (bool abs, bool negate) = Modifiers(operand);
        if (abs)
        {
            expression = $"abs({expression})";
        }
        if (negate)
        {
            expression = $"-{Paren(expression)}";
        }
        return expression;
    }

    private string UnmodifiedText(SHDRInstructionOperand operand, int[] components, ScalarType type)
    {
        int[] selection = SourceComponents(operand, components);
        return operand.operand switch
        {
            Operand.Immediate32 => ImmediateText(operand, components, type),
            Operand.ConstantBuffer => CBufferRead(operand, selection, type),
            Operand.ImmediateConstantBuffer => Cast($"icb[{IndexText(operand, 0)}].{Swizzle(selection)}", UInt, type),
            Operand.Temp => Cast($"r{operand.arraySizes[0]}.{Swizzle(selection)}", UInt, type),
            Operand.IndexableTemp => Cast($"x{operand.arraySizes[0]}[{IndexText(operand, 1)}].{Swizzle(selection)}", UInt, type),
            Operand.Input => Cast($"v{InputRegisterOf(operand)}.{Swizzle(selection)}", Float, type),
            Operand.Output => Cast($"o{operand.arraySizes[0]}.{Swizzle(selection)}", UInt, type),
            Operand.InputPrimitiveID => Cast(Broadcast("in_SV_PrimitiveID", selection.Length), UInt, type),
            Operand.InputCoverageMask => Cast(Broadcast("in_SV_Coverage", selection.Length), UInt, type),
            _ => throw new NotSupportedException($"source operand {operand.operand}"),
        };
    }

    // The index of a dimension: an immediate, or a register plus an immediate.
    private string IndexText(SHDRInstructionOperand operand, int dimension)
    {
        SHDRInstructionOperand? relative = dimension < operand.subOperands.Length ? operand.subOperands[dimension] : null;
        if (relative == null)
        {
            return operand.arraySizes[dimension].ToString(CultureInfo.InvariantCulture);
        }
        string register = OperandText(relative, Int);
        return operand.registerNumber == 0 ? register : $"{register} + {operand.registerNumber}";
    }

    private static string ImmediateText(SHDRInstructionOperand operand, int[] components, ScalarType type)
    {
        var parts = new List<string>();
        foreach (int component in components)
        {
            uint bits = operand.immBits.Length == 1 ? operand.immBits[0] : operand.immBits[component];
            parts.Add(Literal(bits, type));
        }
        return Vector(type, parts);
    }

    // Temps and outputs hold bits (uint4), so fxc can't fold integer bit patterns as float denormals to 0; oDepth is float.
    private (string Text, int[] Components, ScalarType Storage)? TargetOf(SHDRInstructionOperand operand)
    {
        if (operand.operand == Operand.Null)
        {
            return null;
        }
        if (IsDepth(operand))
        {
            return ("oDepth", new[] { 0 }, Float);
        }
        int[] components = DestinationComponents(operand);
        string register = operand.operand switch
        {
            Operand.Temp => $"r{operand.arraySizes[0]}",
            Operand.Output => $"o{operand.arraySizes[0]}",
            Operand.IndexableTemp => $"x{operand.arraySizes[0]}[{IndexText(operand, 1)}]",
            _ => throw new NotSupportedException($"destination operand {operand.operand}"),
        };
        return ($"{register}.{Swizzle(components)}", components, UInt);
    }
}
