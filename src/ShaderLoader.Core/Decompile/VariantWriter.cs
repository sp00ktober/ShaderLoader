using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Primitives;
using AssetsTools.NET;
using USCSandbox.Processor;

namespace ShaderLoader.Decompile;

// A D3D11 program of a game shader as compilable HLSL (DxbcToHlsl) with a header naming its pass, keywords and DXBC hash.
internal static class VariantWriter
{
    // The program's decompiler, ready to write.
    public static DxbcToHlsl OpenProgram(ShaderProgram program, Func<int, byte[]> readEntry, UnityVersion version)
    {
        var subProgram = new ShaderSubProgram(new AssetsFileReader(new MemoryStream(readEntry(program.Index))), version);
        ShaderParams parameters = program.ParamBlob >= 0
            ? new ShaderParams(new AssetsFileReader(new MemoryStream(readEntry(program.ParamBlob))), version, true)
            : subProgram.ShaderParams;
        parameters.CombineCommon(program.Info);
        return new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(program.Dxbc)), parameters);
    }

    // The program's HLSL with its header. Throws NotSupportedException, KeyNotFoundException or InvalidOperationException
    // when the program does not convert.
    public static string Convert(AssetTypeValueField shader, ShaderProgram program, Func<int, byte[]> readEntry, UnityVersion version)
    {
        string hlsl = OpenProgram(program, readEntry, version).Write();
        var header = new StringBuilder();
        header.AppendLine($"// {shader["m_ParsedForm"]["m_Name"].AsString}, pass {program.Pass} '{program.PassName}' ({program.LightMode}), {program.Target}");
        header.AppendLine($"// keywords: {SortedKeywords(program)}");
        header.AppendLine($"// dxbc {program.Hash}");
        return header + hlsl;
    }

    public static string SortedKeywords(ShaderProgram program) => string.Join(" ", program.Keywords.OrderBy(k => k, StringComparer.Ordinal));

    // Each program's HLSL by blob index. Throws on the first that does not convert.
    public static Dictionary<int, string> Hlsl(AssetTypeValueField shader, ShaderBlob blob, UnityVersion version) =>
        blob.Programs().ToDictionary(p => p.Index, p => Convert(shader, p, blob.ReadEntry, version));
}
