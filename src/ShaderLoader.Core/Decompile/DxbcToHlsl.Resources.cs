using System.Globalization;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using static ShaderLoader.Decompile.HlslText;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Decompile;

// Texture, buffer and resource-info instructions.
public partial class DxbcToHlsl
{
    internal static int CoordinateCount(ResourceDimension dimension) => dimension switch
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
        _ => throw new NotSupportedException($"coordinates of {dimension}"),
    };

    internal static int DerivativeCount(ResourceDimension dimension) => dimension switch
    {
        ResourceDimension.texture1d or ResourceDimension.texture1darray => 1,
        ResourceDimension.texture3d or ResourceDimension.texturecube or ResourceDimension.texturecubearray => 3,
        _ => 2,
    };

    private static string TexelOffsetText(SHDRInstruction instruction, ResourceDimension dimension)
    {
        if (instruction.addrOffsetIU == 0 && instruction.addrOffsetIV == 0 && instruction.addrOffsetIW == 0)
        {
            return "";
        }
        int count = dimension == ResourceDimension.texture3d ? 3 : dimension == ResourceDimension.texture1d || dimension == ResourceDimension.texture1darray ? 1 : 2;
        var offsets = new[] { SignExtend4(instruction.addrOffsetIU), SignExtend4(instruction.addrOffsetIV), SignExtend4(instruction.addrOffsetIW) }
            .Take(count).Select(offset => offset.ToString(CultureInfo.InvariantCulture)).ToList();
        return count == 1 ? $", {offsets[0]}" : $", int{count}({string.Join(", ", offsets)})";
    }

    private static int SignExtend4(int value) => (value & 8) != 0 ? value - 16 : value;

    // The swizzle of a resource operand applied to the components the destination takes.
    private static string ResultSwizzle(SHDRInstructionOperand resource, int[] components)
    {
        int[] selection = SourceComponents(resource, ComponentRange(4));
        return Swizzle(components.Select(k => selection[k]).ToArray());
    }

    private void WriteSample(SHDRInstruction instruction)
    {
        var operands = instruction.operands;
        BoundResource resource = _resources[operands[2].arraySizes[0]];
        string sampler = _samplers[operands[3].arraySizes[0]].Name;
        string coordinates = OperandText(operands[1], ComponentRange(CoordinateCount(resource.Dimension)), Float);
        string offset = TexelOffsetText(instruction, resource.Dimension);
        string call = instruction.opcode switch
        {
            Opcode.sample => $"{resource.Name}.Sample({sampler}, {coordinates}{offset})",
            Opcode.sample_l => $"{resource.Name}.SampleLevel({sampler}, {coordinates}, {OperandText(operands[4], Float)}{offset})",
            Opcode.sample_b => $"{resource.Name}.SampleBias({sampler}, {coordinates}, {OperandText(operands[4], Float)}{offset})",
            Opcode.sample_d => $"{resource.Name}.SampleGrad({sampler}, {coordinates}, {GradientText(operands[4], resource)}, {GradientText(operands[5], resource)}{offset})",
            Opcode.sample_c => $"{resource.Name}.SampleCmp({sampler}, {coordinates}, {OperandText(operands[4], Float)}{offset})",
            Opcode.sample_c_lz => $"{resource.Name}.SampleCmpLevelZero({sampler}, {coordinates}, {OperandText(operands[4], Float)}{offset})",
            _ => $"{resource.Name}.Gather({sampler}, {coordinates}{offset})",
        };
        bool compares = instruction.opcode == Opcode.sample_c || instruction.opcode == Opcode.sample_c_lz;
        call = UnlessZeroed(resource, call, compares);
        WriteAssignment(operands[0], components => compares ? call : $"{call}.{ResultSwizzle(operands[2], components)}", resource.ReturnType,
            instruction.saturated && resource.ReturnType == Float, scalar: compares);
    }

    private string GradientText(SHDRInstructionOperand operand, BoundResource resource) =>
        OperandText(operand, ComponentRange(DerivativeCount(resource.Dimension)), Float);

    // A texture the edits zero reads as zeros.
    private string UnlessZeroed(BoundResource resource, string call, bool scalar)
    {
        if (_hooks == null || !_hooks.IsZeroed(resource.Name))
        {
            return call;
        }
        string zero = Literal(0, resource.ReturnType);
        return scalar ? zero : Vector(resource.ReturnType, new[] { zero, zero, zero, zero });
    }

    private void WriteLoad(SHDRInstruction instruction)
    {
        var operands = instruction.operands;
        BoundResource resource = _resources[operands[2].arraySizes[0]];
        int coordinateCount = CoordinateCount(resource.Dimension);
        string address;
        if (resource.Dimension == ResourceDimension.buffer)
        {
            address = OperandText(operands[1], Int);
        }
        else if (instruction.opcode == Opcode.ldms)
        {
            address = $"{OperandText(operands[1], ComponentRange(coordinateCount), Int)}, {OperandText(operands[3], Int)}";
        }
        else
        {
            address = $"int{coordinateCount + 1}({OperandText(operands[1], ComponentRange(coordinateCount), Int)}, {OperandText(operands[1], new[] { 3 }, Int)})";
        }
        string offset = TexelOffsetText(instruction, resource.Dimension);
        string load = UnlessZeroed(resource, $"{resource.Name}.Load({address}{offset})", false);
        WriteAssignment(operands[0], components => $"{load}.{ResultSwizzle(operands[2], components)}", resource.ReturnType, false);
    }

    private void WriteLoadRaw(SHDRInstruction instruction)
    {
        var operands = instruction.operands;
        BoundResource resource = _resources[operands[2].arraySizes[0]];
        WriteAssignment(operands[0], components => $"{resource.Name}.Load4({OperandText(operands[1], UInt)}).{ResultSwizzle(operands[2], components)}", UInt, false);
    }

    private void WriteLoadStructured(SHDRInstruction instruction)
    {
        var operands = instruction.operands; // destination, index, byte offset, buffer
        BoundResource resource = _resources[operands[3].arraySizes[0]];
        string index = OperandText(operands[1], UInt);
        int[] selection = SourceComponents(operands[3], ComponentRange(4));
        bool constantOffset = operands[2].operand == Operand.Immediate32;
        int offset = constantOffset ? (int)operands[2].immBits[0] / 4 : 0;
        string dynamicOffset = constantOffset ? "" : $"({OperandText(operands[2], UInt)} >> 2u) + ";
        WriteAssignment(operands[0], components =>
        {
            var parts = components.Select(k =>
            {
                if (resource.Stride == 4)
                {
                    return $"{resource.Name}[{index}]";
                }
                return constantOffset ? $"{resource.Name}[{index}].v[{offset + selection[k]}]" : $"{resource.Name}[{index}].v[{dynamicOffset}{selection[k]}]";
            }).ToList();
            return Vector(UInt, parts);
        }, UInt, false);
    }

    private void WriteResourceInfo(SHDRInstruction instruction)
    {
        var operands = instruction.operands; // destination, mip level, resource
        BoundResource resource = _resources[operands[2].arraySizes[0]];
        int mode = (int)((instruction.tokens[0] >> 11) & 3); // 0 float, 1 rcpFloat, 2 uint
        string mip = OperandText(operands[1], UInt);
        OpenBlock();
        WriteLine("uint4 ri = 0;");
        WriteLine(resource.Dimension switch
        {
            ResourceDimension.texture1d => $"{resource.Name}.GetDimensions({mip}, ri.x, ri.w);",
            ResourceDimension.texture1darray => $"{resource.Name}.GetDimensions({mip}, ri.x, ri.y, ri.w);",
            ResourceDimension.texture2d or ResourceDimension.texturecube => $"{resource.Name}.GetDimensions({mip}, ri.x, ri.y, ri.w);",
            ResourceDimension.texture2darray or ResourceDimension.texture3d or ResourceDimension.texturecubearray =>
                $"{resource.Name}.GetDimensions({mip}, ri.x, ri.y, ri.z, ri.w);",
            _ => throw new NotSupportedException($"resinfo of {resource.Dimension}"),
        });
        string value = mode switch
        {
            2 => "ri",
            1 => "float4(1.0 / float3(ri.xyz), float(ri.w))",
            _ => "float4(ri)",
        };
        ScalarType type = mode == 2 ? UInt : Float;
        WriteAssignment(operands[0], components => $"({value}).{ResultSwizzle(operands[2], components)}", type, instruction.saturated && type == Float);
        CloseBlock();
    }
}
