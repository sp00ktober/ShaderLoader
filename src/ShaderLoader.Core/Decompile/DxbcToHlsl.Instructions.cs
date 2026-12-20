using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using static ShaderLoader.Decompile.HlslText;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Decompile;

// One HLSL statement per instruction.
public partial class DxbcToHlsl
{
    private void WriteLine(string text)
    {
        _body.Append(' ', _indent * 4).AppendLine(text);
    }

    private void WriteLines(IEnumerable<string> lines)
    {
        foreach (string line in lines ?? Enumerable.Empty<string>())
        {
            WriteLine(line);
        }
    }

    private void OpenBlock()
    {
        WriteLine("{");
        _indent++;
    }

    private void CloseBlock()
    {
        _indent--;
        WriteLine("}");
    }

    // Stores the value, typed type, in the destination. role: which value of the instruction it is; scalar: it is one
    // result for all components (dot, sample_c), asked of the edits as component -1.
    private void WriteAssignment(SHDRInstructionOperand destination, Func<int[], string> value, ScalarType type, bool saturate,
        InnerRole role = InnerRole.Result, bool scalar = false)
    {
        var target = TargetOf(destination);
        if (target == null)
        {
            return;
        }
        string expression = value(target.Value.Components);
        if (_hooks != null)
        {
            expression = ReplaceInner(expression, target.Value.Components, type, role, scalar);
        }
        if (saturate)
        {
            expression = $"saturate({expression})";
        }
        WriteLine($"{target.Value.Text} = {Cast(expression, type, target.Value.Storage)};");
    }

    // The expression of the instruction's components, with the replacements of role: it is held in a variable of bits, like
    // a register, which is changed component by component, so the rest of the instruction keeps its own form.
    private string ReplaceInner(string expression, int[] components, ScalarType type, InnerRole role, bool scalar)
    {
        int[] replaceAt = scalar ? new[] { -1 } : components;
        if (!replaceAt.Any(component => _hooks.EditsInner(_instructionIndex, component, role)))
        {
            return expression;
        }
        string variable = $"{VariablePrefix(role)}_{_instructionIndex}";
        WriteLine($"{TypeName(UInt, scalar ? 1 : components.Length)} {variable} = {Cast(expression, type, UInt)};");
        for (int i = 0; i < replaceAt.Length; i++)
        {
            if (_hooks.EditsInner(_instructionIndex, replaceAt[i], role))
            {
                string part = scalar || replaceAt.Length == 1 ? variable : $"{variable}.{ComponentNames[i]}";
                WriteLine($"{part} = {Cast(_hooks.EditedInner(_instructionIndex, replaceAt[i], role, Cast(part, UInt, Float)), Float, UInt)};");
            }
        }
        return Cast(variable, UInt, type);
    }

    // The names of the variables that hold an inner value are part of the generated text.
    private static string VariablePrefix(InnerRole role) => role switch
    {
        InnerRole.Product => "mul",
        InnerRole.Result => "pre",
        InnerRole.Dot => "dot",
        _ => "pre2",
    };

    internal static bool TestsNonZero(SHDRInstruction instruction) => ((instruction.tokens[0] >> 18) & 1) == 1; // _nz

    private string ConditionText(SHDRInstruction instruction, SHDRInstructionOperand operand) =>
        $"{OperandText(operand, UInt)} {(TestsNonZero(instruction) ? "!=" : "==")} 0u";

    private void WriteInstruction(SHDRInstruction instruction)
    {
        if (ComponentOperation.All.TryGetValue(instruction.opcode, out ComponentOperation operation))
        {
            WriteComponentOperation(instruction, operation);
            return;
        }
        var operands = instruction.operands;
        bool saturate = instruction.saturated;
        switch (instruction.opcode)
        {
            // Moves copy bits: as uint, float only for saturate and source modifiers.
            case Opcode.mov:
            {
                ScalarType type = saturate || HasModifier(operands[1]) ? Float : UInt;
                WriteAssignment(operands[0], components => OperandText(operands[1], components, type), type, saturate);
                break;
            }
            case Opcode.movc:
            {
                ScalarType type = saturate || HasModifier(operands[2]) || HasModifier(operands[3]) ? Float : UInt;
                WriteAssignment(operands[0], components => $"{Paren(OperandText(operands[1], components, UInt))} != 0u ? "
                    + $"{OperandText(operands[2], components, type)} : {OperandText(operands[3], components, type)}", type, saturate);
                break;
            }
            case Opcode.mad:
                WriteAssignment(operands[0], components =>
                {
                    string a = OperandText(operands[1], components, Float), b = OperandText(operands[2], components, Float);
                    string product = $"{Paren(a)} * {Paren(b)}", addend = OperandText(operands[3], components, Float);
                    string edited = _hooks == null ? product : ReplaceInner(product, components, Float, InnerRole.Product, false);
                    // The compilers split a * b + c into two instructions, which rounds once more than the game's one.
                    return edited == product ? $"mad({a}, {b}, {addend})" : $"{edited} + {Paren(addend)}";
                }, Float, saturate);
                break;
            case Opcode.dp2: WriteDot(instruction, 2); break;
            case Opcode.dp3: WriteDot(instruction, 3); break;
            case Opcode.dp4: WriteDot(instruction, 4); break;
            case Opcode.sincos:
                WriteSineCosine(instruction);
                break;
            case Opcode.udiv:
                WriteUnsignedDivision(instruction);
                break;
            case Opcode.sample:
            case Opcode.sample_l:
            case Opcode.sample_b:
            case Opcode.sample_d:
            case Opcode.sample_c:
            case Opcode.sample_c_lz:
            case Opcode.gather4:
                WriteSample(instruction);
                break;
            case Opcode.ld:
            case Opcode.ldms:
                WriteLoad(instruction);
                break;
            case Opcode.ld_structured:
                WriteLoadStructured(instruction);
                break;
            case Opcode.ld_raw:
                WriteLoadRaw(instruction);
                break;
            case Opcode.resinfo:
                WriteResourceInfo(instruction);
                break;
            default:
                WriteFlow(instruction);
                break;
        }
    }

    private void WriteFlow(SHDRInstruction instruction)
    {
        var operands = instruction.operands;
        switch (instruction.opcode)
        {
            case Opcode.discard:
                // clip, not "if (c) discard;": fxc fails some shaders with that ("argument pulled into unrelated predicate")
                WriteLine($"clip(({ConditionText(instruction, operands[0])}) ? -1.0 : 1.0);");
                break;
            case Opcode.@if:
                WriteLine($"if ({ConditionText(instruction, operands[0])})");
                OpenBlock();
                break;
            case Opcode.@else:
                CloseBlock();
                WriteLine("else");
                OpenBlock();
                break;
            case Opcode.endif:
            case Opcode.endloop:
            case Opcode.endswitch:
                CloseBlock();
                break;
            case Opcode.loop:
                WriteLine("[loop] while (true)");
                OpenBlock();
                break;
            case Opcode.@break:
                WriteLine("break;");
                break;
            case Opcode.breakc:
                WriteLine($"if ({ConditionText(instruction, operands[0])}) break;");
                break;
            case Opcode.@continue:
                WriteLine("continue;");
                break;
            case Opcode.continuec:
                WriteLine($"if ({ConditionText(instruction, operands[0])}) continue;");
                break;
            case Opcode.@switch:
                WriteLine($"switch ({OperandText(operands[0], Int)})");
                OpenBlock();
                break;
            case Opcode.@case:
                WriteLine($"case {OperandText(operands[0], Int)}:");
                break;
            case Opcode.@default:
                WriteLine("default:");
                break;
            case Opcode.ret:
                WriteLine("return;");
                break;
            case Opcode.retc:
                WriteLine($"if ({ConditionText(instruction, operands[0])}) return;");
                break;
            case Opcode.nop:
                break;
            default:
                throw new NotSupportedException($"instruction {instruction.opcode}");
        }
    }

    private void WriteComponentOperation(SHDRInstruction instruction, ComponentOperation operation)
    {
        var operands = instruction.operands;
        int destination = operation.DestinationOperand;
        if (destination == 1 && operands[0].operand != Operand.Null)
        {
            throw new NotSupportedException($"{instruction.opcode} high result");
        }
        WriteAssignment(operands[destination], components =>
        {
            var texts = new string[operation.Sources.Length];
            for (int i = 0; i < texts.Length; i++)
            {
                texts[i] = OperandText(operands[destination + 1 + i], components, operation.Sources[i]);
            }
            return operation.Text(texts, components.Length);
        }, operation.Result, operation.Saturates(instruction));
    }

    private void WriteDot(SHDRInstruction instruction, int count)
    {
        var operands = instruction.operands;
        WriteAssignment(operands[0], components =>
        {
            string game = $"dot({OperandText(operands[1], ComponentRange(count), Float)}, {OperandText(operands[2], ComponentRange(count), Float)})";
            return _hooks == null ? game : ReplaceInner(game, components, Float, InnerRole.Dot, true);
        }, Float, instruction.saturated, scalar: true);
    }

    // With both results live the first may overwrite an operand the second reads, so the operands are read once, first.
    private void WriteUnsignedDivision(SHDRInstruction instruction)
    {
        var operands = instruction.operands;
        bool both = operands[0].operand != Operand.Null && operands[1].operand != Operand.Null;
        if (!both)
        {
            WriteAssignment(operands[0], components => $"{Paren(OperandText(operands[2], components, UInt))} / {Paren(OperandText(operands[3], components, UInt))}", UInt, false);
            WriteAssignment(operands[1], components => $"{Paren(OperandText(operands[2], components, UInt))} % {Paren(OperandText(operands[3], components, UInt))}", UInt, false);
            return;
        }
        OpenBlock();
        WriteLine($"uint4 dividend = {OperandText(operands[2], ComponentRange(4), UInt)};");
        WriteLine($"uint4 divisor = {OperandText(operands[3], ComponentRange(4), UInt)};");
        WriteAssignment(operands[0], components => $"dividend.{Swizzle(components)} / divisor.{Swizzle(components)}", UInt, false);
        WriteAssignment(operands[1], components => $"dividend.{Swizzle(components)} % divisor.{Swizzle(components)}", UInt, false);
        CloseBlock();
    }

    // The angle is read once for both results.
    private void WriteSineCosine(SHDRInstruction instruction)
    {
        var operands = instruction.operands;
        OpenBlock();
        WriteLine($"float4 sc = {OperandText(operands[2], ComponentRange(4), Float)};");
        foreach (var (destination, function, role) in new[] { (operands[0], "sin", InnerRole.Result), (operands[1], "cos", InnerRole.SecondResult) })
        {
            WriteAssignment(destination, components => $"{function}(sc.{Swizzle(components)})", Float, instruction.saturated, role);
        }
        CloseBlock();
    }
}
