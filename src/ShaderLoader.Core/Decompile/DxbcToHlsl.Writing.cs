using System.Globalization;
using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using USCSandbox.Processor;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;

namespace ShaderLoader.Decompile;

// Writes the resource declarations and main().
public partial class DxbcToHlsl
{
    private void WriteResources(StringBuilder sb)
    {
        foreach (var cb in _cbs.Values.OrderBy(c => c.Slot))
        {
            sb.AppendLine($"cbuffer {cb.Name} : register(b{cb.Slot})");
            sb.AppendLine("{");
            if (cb.Raw)
            {
                sb.AppendLine($"    float4 cb{cb.Slot}[{cb.Size}] : packoffset(c0);");
            }
            foreach (var m in cb.Members)
            {
                string scalar = m.Type == T.I ? "int" : m.Type == T.U ? "uint" : "float";
                string type = m.Matrix ? $"{scalar}{m.Rows}x{m.Columns}" : m.Dim == 1 ? scalar : $"{scalar}{m.Dim}";
                string array = m.ArraySize > 0 ? $"[{m.ArraySize}]" : "";
                if (m.RawRows)
                {
                    type = "float4";
                    array = $"[{m.Registers * m.Count}]";
                }
                string offset = $"c{m.Start / 16}" + (m.Start % 16 != 0 ? "." + Swz[m.Start % 16 / 4] : "");
                sb.AppendLine($"    {type} {m.Name}{array} : packoffset({offset});");
            }
            sb.AppendLine("};");
        }
        foreach (var r in _res.Values.OrderBy(r => r.Slot))
        {
            string ret = r.Return == T.I ? "int4" : r.Return == T.U ? "uint4" : "float4";
            switch (r.Dim)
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
                    string kind = r.Dim switch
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
                        _ => throw new NotSupportedException($"resource dimension {r.Dim}"),
                    };
                    string samples = (r.Dim == ResourceDimension.texture2dms || r.Dim == ResourceDimension.texture2dmsarray) && r.Samples > 0 ? $", {r.Samples}" : "";
                    sb.AppendLine($"{kind}<{ret}{samples}> {r.Name} : register(t{r.Slot});");
                    break;
            }
        }
        foreach (var s in _samplers.OrderBy(s => s.Key))
        {
            sb.AppendLine($"{(s.Value.Comparison ? "SamplerComparisonState" : "SamplerState")} {s.Value.Name} : register(s{s.Key});");
        }
        if (_icb.Length > 0)
        {
            int n = _icb.Length / 4;
            sb.AppendLine($"static const uint4 icb[{n}] =");
            sb.AppendLine("{");
            for (int i = 0; i < n; i++)
            {
                sb.AppendLine($"    uint4(0x{_icb[4 * i]:x8}u, 0x{_icb[4 * i + 1]:x8}u, 0x{_icb[4 * i + 2]:x8}u, 0x{_icb[4 * i + 3]:x8}u),");
            }
            sb.AppendLine("};");
        }
    }

    private void WriteMain(StringBuilder sb)
    {
        if ((_flags & 4) != 0)
        {
            sb.AppendLine("[earlydepthstencil]");
        }
        var args = new List<string>();
        foreach (var e in _inputs)
        {
            args.Add($"{e.Interpolation}{ElementType(e)} {e.Var} : {e.Semantic}");
        }
        foreach (var e in _outputs)
        {
            args.Add($"out {ElementType(e)} {e.Var} : {e.Semantic}");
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
            string value = e.SysValue == 9 ? $"asfloat(msk({e.Var}))" : e.Format == 3 ? e.Var : $"asfloat({e.Var})";
            sb.AppendLine($"    v{e.Register}.{MaskText(e.Mask)} = {value};");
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
            string value = e.Register < 0 ? "oDepth" : $"o{e.Register}.{MaskText(e.Mask)}";
            value = e.Register < 0 || e.Format == 1 ? value : e.Format == 2 ? $"asint({value})" : $"asfloat({value})";
            sb.AppendLine($"    {e.Var} = {value};");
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

    private static string ElementType(Element e)
    {
        if (e.SysValue == 9)
        {
            return "bool";
        }
        string scalar = e.Format == 1 ? "uint" : e.Format == 2 ? "int" : "float";
        int width = Math.Max(1, e.Width);
        return width == 1 ? scalar : $"{scalar}{width}";
    }

    private static string MaskText(int mask)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 4; i++)
        {
            if ((mask >> i & 1) == 1)
            {
                sb.Append(Swz[i]);
            }
        }
        return sb.ToString();
    }

    private static int PopCount(int mask)
    {
        int n = 0;
        for (int i = 0; i < 4; i++)
        {
            n += mask >> i & 1;
        }
        return n;
    }

    private static int LowBit(int mask)
    {
        for (int i = 0; i < 4; i++)
        {
            if ((mask >> i & 1) == 1)
            {
                return i;
            }
        }
        return 0;
    }
}
