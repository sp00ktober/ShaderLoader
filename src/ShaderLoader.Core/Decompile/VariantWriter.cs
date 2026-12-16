using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Primitives;
using AssetsTools.NET;
using USCSandbox.Processor;

namespace ShaderLoader.Decompile;

// A D3D11 program of a game shader as compilable HLSL (DxbcToHlsl) with a header naming its pass, keywords and DXBC hash.
public static class VariantWriter
{
    public sealed class Converted
    {
        public string Hlsl = "", Target = "", Keywords = "";
        public bool Strict;
    }

    // Throws NotSupportedException, KeyNotFoundException or InvalidOperationException when the program does not convert.
    public static Converted Convert(AssetTypeValueField shader, ShaderProgram p, Func<int, byte[]> entry, UnityVersion version)
    {
        var sub = new ShaderSubProgram(new AssetsFileReader(new MemoryStream(entry(p.Index))), version);
        ShaderParams param = p.ParamBlob >= 0
            ? new ShaderParams(new AssetsFileReader(new MemoryStream(entry(p.ParamBlob))), version, true)
            : sub.ShaderParams;
        param.CombineCommon(p.Info);
        var c = new Converted { Keywords = string.Join(" ", sub.GlobalKeywords.Concat(sub.LocalKeywords).OrderBy(k => k, StringComparer.Ordinal)) };
        var dxbc = Bytecode.FromProgramData(sub.ProgramData, 0, sub.ProgramData.Length);
        var conv = new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(dxbc)), param);
        string hlsl = conv.Write();
        c.Target = conv.Target;
        c.Strict = conv.Strict;
        var head = new StringBuilder();
        head.AppendLine($"// {shader["m_ParsedForm"]["m_Name"].AsString}, pass {p.Pass} '{p.PassName}' ({p.LightMode}), {c.Target}");
        head.AppendLine($"// keywords: {c.Keywords}");
        head.AppendLine($"// dxbc {Bytecode.Hash(dxbc)}");
        c.Hlsl = head + hlsl;
        return c;
    }

    // Each program's HLSL by blob index. Throws on the first that does not convert.
    public static Dictionary<int, string> Hlsl(AssetTypeValueField shader, ShaderBlob blob, string unityVersion)
    {
        var version = UnityVersion.Parse(unityVersion);
        return blob.Programs().ToDictionary(p => p.Index, p => Convert(shader, p, blob.Entry, version).Hlsl);
    }
}
