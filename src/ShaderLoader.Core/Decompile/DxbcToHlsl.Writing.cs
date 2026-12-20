using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Decompile;

// Writes the resource declarations and main().
public partial class DxbcToHlsl
{
    private void WriteResources(StringBuilder text)
    {
        foreach (CBuffer buffer in _cbuffers.Values.OrderBy(b => b.Slot))
        {
            WriteCBuffer(text, buffer);
        }
        foreach (BoundResource resource in _resources.Values.OrderBy(r => r.Slot))
        {
            WriteResource(text, resource);
        }
        foreach (var sampler in _samplers.OrderBy(s => s.Key))
        {
            text.AppendLine($"{(sampler.Value.Comparison ? "SamplerComparisonState" : "SamplerState")} {sampler.Value.Name} : register(s{sampler.Key});");
        }
        if (_immediateConstants.Length > 0)
        {
            int rowCount = _immediateConstants.Length / 4;
            text.AppendLine($"static const uint4 icb[{rowCount}] =");
            text.AppendLine("{");
            for (int i = 0; i < rowCount; i++)
            {
                text.AppendLine($"    uint4(0x{_immediateConstants[4 * i]:x8}u, 0x{_immediateConstants[4 * i + 1]:x8}u, 0x{_immediateConstants[4 * i + 2]:x8}u, 0x{_immediateConstants[4 * i + 3]:x8}u),");
            }
            text.AppendLine("};");
        }
    }

    private static void WriteCBuffer(StringBuilder text, CBuffer buffer)
    {
        text.AppendLine($"cbuffer {buffer.Name} : register(b{buffer.Slot})");
        text.AppendLine("{");
        if (buffer.Raw)
        {
            text.AppendLine($"    float4 cb{buffer.Slot}[{buffer.Size}] : packoffset(c0);");
        }
        foreach (CBufferMember member in buffer.Members)
        {
            string type = member.Matrix ? $"{TypeName(member.Type, 1)}{member.Rows}x{member.Columns}" : TypeName(member.Type, member.ComponentCount);
            string array = member.ArraySize > 0 ? $"[{member.ArraySize}]" : "";
            if (member.RawRows)
            {
                type = "float4";
                array = $"[{member.Registers * member.Count}]";
            }
            string offset = $"c{member.Start / 16}" + (member.Start % 16 != 0 ? "." + ComponentNames[member.Start % 16 / 4] : "");
            text.AppendLine($"    {type} {member.Name}{array} : packoffset({offset});");
        }
        text.AppendLine("};");
    }

    private static void WriteResource(StringBuilder text, BoundResource resource)
    {
        string register = $"register(t{resource.Slot})";
        switch (resource.Dimension)
        {
            case ResourceDimension.structured_buffer when resource.Stride == 4:
                text.AppendLine($"StructuredBuffer<uint> {resource.Name} : {register};");
                break;
            case ResourceDimension.structured_buffer:
                text.AppendLine($"struct Words{resource.Slot} {{ uint v[{resource.Stride / 4}]; }};");
                text.AppendLine($"StructuredBuffer<Words{resource.Slot}> {resource.Name} : {register};");
                break;
            case ResourceDimension.raw_buffer:
                text.AppendLine($"ByteAddressBuffer {resource.Name} : {register};");
                break;
            default:
                string samples = (resource.Dimension == ResourceDimension.texture2dms || resource.Dimension == ResourceDimension.texture2dmsarray) && resource.Samples > 0
                    ? $", {resource.Samples}" : "";
                text.AppendLine($"{TextureTypeName(resource.Dimension)}<{TypeName(resource.ReturnType, 4)}{samples}> {resource.Name} : {register};");
                break;
        }
    }

    private static string TextureTypeName(ResourceDimension dimension) => dimension switch
    {
        ResourceDimension.buffer => "Buffer",
        ResourceDimension.texture1d => "Texture1D",
        ResourceDimension.texture2d => "Texture2D",
        ResourceDimension.texture2dms => "Texture2DMS",
        ResourceDimension.texture3d => "Texture3D",
        ResourceDimension.texturecube => "TextureCube",
        ResourceDimension.texture1darray => "Texture1DArray",
        ResourceDimension.texture2darray => "Texture2DArray",
        ResourceDimension.texture2dmsarray => "Texture2DMSArray",
        ResourceDimension.texturecubearray => "TextureCubeArray",
        _ => throw new NotSupportedException($"resource dimension {dimension}"),
    };

    private void WriteMain(StringBuilder text)
    {
        if ((_globalFlags & EarlyDepthStencil) != 0)
        {
            text.AppendLine("[earlydepthstencil]");
        }
        var parameters = new List<string>();
        foreach (SignatureElement input in _inputs)
        {
            parameters.Add($"{input.Interpolation}{ElementType(input)} {input.Variable} : {input.Semantic}");
        }
        foreach (SignatureElement output in _outputs)
        {
            parameters.Add($"out {ElementType(output)} {output.Variable} : {output.Semantic}");
        }
        text.AppendLine("void main(");
        text.AppendLine("    " + string.Join(",\n    ", parameters) + ")");
        text.AppendLine("{");
        WriteEntry(text);
        text.AppendLine($"    {_hooks?.EntryStatement ?? "run();"}");
        WriteExit(text);
        text.AppendLine("}");
    }

    // Copies the stage inputs to the register variables.
    private void WriteEntry(StringBuilder text)
    {
        foreach (int register in InputRegisters())
        {
            text.AppendLine($"    v{register} = 0;");
        }
        foreach (SignatureElement input in _inputs.Where(e => e.Register >= 0))
        {
            string value = input.IsFrontFace ? $"asfloat(msk({input.Variable}))" : input.Format == 3 ? input.Variable : $"asfloat({input.Variable})";
            text.AppendLine($"    v{input.Register}.{input.ComponentText} = {value};");
        }
        WriteHookLines(text, _hooks?.StatementsAfter(HookPosition.Entry));
        foreach (int register in OutputRegisters())
        {
            text.AppendLine($"    o{register} = 0;");
        }
        if (_outputs.Any(output => output.Register < 0))
        {
            text.AppendLine("    oDepth = 0;");
        }
    }

    // Copies the register variables to the stage outputs.
    private void WriteExit(StringBuilder text)
    {
        WriteHookLines(text, _hooks?.StatementsAfter(HookPosition.Exit));
        foreach (SignatureElement output in _outputs)
        {
            string value = output.Register < 0 ? "oDepth" : $"o{output.Register}.{output.ComponentText}";
            value = output.Register < 0 || output.Format == 1 ? value : output.Format == 2 ? $"asint({value})" : $"asfloat({value})";
            text.AppendLine($"    {output.Variable} = {value};");
        }
    }

    private static void WriteHookLines(StringBuilder text, IEnumerable<string> lines)
    {
        foreach (string line in lines ?? Enumerable.Empty<string>())
        {
            text.AppendLine("    " + line);
        }
    }

    private static string ElementType(SignatureElement element) =>
        element.IsFrontFace ? "bool" : TypeName(element.Type, Math.Max(1, element.Width));
}
