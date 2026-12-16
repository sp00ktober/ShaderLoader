using System.Globalization;
using AssetRipper.Primitives;
using AssetsTools.NET;

namespace ShaderLoader.Decompile;

// A shader's programs as files in dir: <blob>.hlsl, <blob>.dxbc and variants.tsv (pass, stage, keywords, tiers, compile
// target and status of each).
public static class VariantFiles
{
    public const string Header = "blob\tsubshader\tpass\tpass_name\tlight_mode\tstage\ttarget\tstrict\tkeywords\ttiers\tdxbc\tstatus";

    // Returns the rows, one per program; a program that does not convert gets an "error: ..." status and no files.
    public static List<string> Write(AssetTypeValueField shader, ShaderBlob blob, string unityVersion, string dir)
    {
        Directory.CreateDirectory(dir);
        var version = UnityVersion.Parse(unityVersion);
        var rows = new List<string>();
        foreach (var p in blob.Programs())
        {
            string status = "ok";
            var c = new VariantWriter.Converted();
            try
            {
                c = VariantWriter.Convert(shader, p, blob.Entry, version);
                File.WriteAllBytes(Path.Combine(dir, $"{p.Index}.dxbc"), p.Dxbc);
                File.WriteAllText(Path.Combine(dir, $"{p.Index}.hlsl"), c.Hlsl);
            }
            catch (Exception e) when (e is NotSupportedException || e is KeyNotFoundException || e is InvalidOperationException)
            {
                status = "error: " + e.Message.Replace('\t', ' ').Replace('\n', ' ');
            }
            rows.Add(string.Join("\t", p.Index.ToString(CultureInfo.InvariantCulture), p.SubShader, p.Pass, p.PassName, p.LightMode, p.Stage, c.Target,
                c.Strict ? "1" : c.Target == "" ? "" : "0", c.Keywords, string.Join(",", p.Tiers), Bytecode.Hash(p.Dxbc), status));
        }
        File.WriteAllLines(Path.Combine(dir, "variants.tsv"), new[] { Header }.Concat(rows));
        return rows;
    }
}
