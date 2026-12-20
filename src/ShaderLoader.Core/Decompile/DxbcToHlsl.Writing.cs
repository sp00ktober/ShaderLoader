using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Decompile;

// Writes the resource declarations and main().
public partial class DxbcToHlsl
{
    private void WriteResources(StringBuilder sb)
    {
        foreach (var cb in _cbuffers.Values.OrderBy(c => c.Slot))
        {
            sb.AppendLine($"cbuffer {cb.Name} : register(b{cb.Slot})");
            sb.AppendLine("{");
            if (cb.Raw)
            {
                sb.AppendLine($"    float4 cb{cb.Slot}[{cb.Size}] : packoffset(c0);");
            }
            foreach (var m in cb.Members)
            {
                string scalar = m.Type == ScalarType.Int ? "int" : m.Type == ScalarType.UInt ? "uint" : "float";
                string type = m.Matrix ? $"{scalar}{m.Rows}x{m.Columns}" : m.ComponentCount == 1 ? scalar : $"{scalar}{m.ComponentCount}";
                string array = m.ArraySize > 0 ? $"[{m.ArraySize}]" : "";
                if (m.RawRows)
                {
                    type = "float4";
                    array = $"[{m.Registers * m.Count}]";
                }
                string offset = $"c{m.Start / 16}" + (m.Start % 16 != 0 ? "." + ComponentNames[m.Start % 16 / 4] : "");
                sb.AppendLine($"    {type} {m.Name}{array} : packoffset({offset});");
            }
            sb.AppendLine("};");
        }
        foreach (var r in _resources.Values.OrderBy(r => r.Slot))
        {
            string ret = r.ReturnType == ScalarType.Int ? "int4" : r.ReturnType == ScalarType.UInt ? "uint4" : "float4";
            switch (r.Dimension)
            {
                case ResourceDimension.structured_buffer:
                    if (r.Stride == 4)
                    {
                        sb.AppendLine($"StructuredBuffer<uint> {r.Name} : register(t{r.Slot});");
                    }
                    else
                    {
                        sb.AppendLine($"struct Words{r.Slot} {{ uint v[{r.Stride / 4}]; }};");
                        sb.AppendLine($"StructuredBuffer<Words{r.Slot}> {r.Name} : register(t{r.Slot});");
                    }
                    break;
                case ResourceDimension.raw_buffer:
                    sb.AppendLine($"ByteAddressBuffer {r.Name} : register(t{r.Slot});");
                    break;
                default:
                    string kind = r.Dimension switch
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
                        _ => throw new NotSupportedException($"resource dimension {r.Dimension}"),
                    };
                    string samples = (r.Dimension == ResourceDimension.texture2dms || r.Dimension == ResourceDimension.texture2dmsarray) && r.Samples > 0 ? $", {r.Samples}" : "";
                    sb.AppendLine($"{kind}<{ret}{samples}> {r.Name} : register(t{r.Slot});");
                    break;
            }
        }
        foreach (var s in _samplers.OrderBy(s => s.Key))
        {
            sb.AppendLine($"{(s.Value.Comparison ? "SamplerComparisonState" : "SamplerState")} {s.Value.Name} : register(s{s.Key});");
        }
        if (_immediateConstants.Length > 0)
        {
            int n = _immediateConstants.Length / 4;
            sb.AppendLine($"static const uint4 icb[{n}] =");
            sb.AppendLine("{");
            for (int i = 0; i < n; i++)
            {
                sb.AppendLine($"    uint4(0x{_immediateConstants[4 * i]:x8}u, 0x{_immediateConstants[4 * i + 1]:x8}u, 0x{_immediateConstants[4 * i + 2]:x8}u, 0x{_immediateConstants[4 * i + 3]:x8}u),");
            }
            sb.AppendLine("};");
        }
    }

    private void WriteMain(StringBuilder sb)
    {
        if ((_globalFlags & 4) != 0)
        {
            sb.AppendLine("[earlydepthstencil]");
        }
        var args = new List<string>();
        foreach (var e in _inputs)
        {
            args.Add($"{e.Interpolation}{ElementType(e)} {e.Variable} : {e.Semantic}");
        }
        foreach (var e in _outputs)
        {
            args.Add($"out {ElementType(e)} {e.Variable} : {e.Semantic}");
        }
        sb.AppendLine("void main(");
        sb.AppendLine("    " + string.Join(",\n    ", args) + ")");
        sb.AppendLine("{");
        foreach (int reg in InputRegisters())
        {
            sb.AppendLine($"    v{reg} = 0;");
        }
        foreach (var e in _inputs.Where(e => e.Register >= 0))
        {
            string value = e.IsFrontFace ? $"asfloat(msk({e.Variable}))" : e.Format == 3 ? e.Variable : $"asfloat({e.Variable})";
            sb.AppendLine($"    v{e.Register}.{e.ComponentText} = {value};");
        }
        AppendLines(sb, _hooks?.After(HookPosition.Entry));
        foreach (int reg in OutputRegisters())
        {
            sb.AppendLine($"    o{reg} = 0;");
        }
        if (_outputs.Any(o => o.Register < 0))
        {
            sb.AppendLine("    oDepth = 0;");
        }
        sb.AppendLine($"    {_hooks?.EntryStatement ?? "run();"}");
        AppendLines(sb, _hooks?.After(HookPosition.Exit));
        foreach (var e in _outputs)
        {
            string value = e.Register < 0 ? "oDepth" : $"o{e.Register}.{e.ComponentText}";
            value = e.Register < 0 || e.Format == 1 ? value : e.Format == 2 ? $"asint({value})" : $"asfloat({value})";
            sb.AppendLine($"    {e.Variable} = {value};");
        }
        sb.AppendLine("}");
    }

    private static void AppendLines(StringBuilder sb, IEnumerable<string> lines)
    {
        foreach (string line in lines ?? Enumerable.Empty<string>())
        {
            sb.AppendLine("    " + line);
        }
    }

    private static string ElementType(SignatureElement e)
    {
        if (e.IsFrontFace)
        {
            return "bool";
        }
        return TypeName(e.Type, Math.Max(1, e.Width));
    }
}
