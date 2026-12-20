using System.Globalization;
using AssetRipper.Primitives;
using AssetsTools.NET;

namespace ShaderLoader.Decompile;

// A shader's programs as files in dir: <blob>.hlsl, <blob>.dxbc and variants.tsv (pass, stage, keywords, tiers, compile
// target and status of each).
internal static class VariantFiles
{
    // Returns the rows, one per program; a program that does not convert gets an "error: ..." status, no target and no files.
    public static List<VariantRow> Write(AssetTypeValueField shader, ShaderBlob blob, UnityVersion version, string dir)
    {
        Directory.CreateDirectory(dir);
        var rows = new List<VariantRow>();
        foreach (var program in blob.Programs())
        {
            var row = VariantRow.Of(program.Index.ToString(CultureInfo.InvariantCulture), program);
            try
            {
                string hlsl = VariantWriter.Convert(shader, program, blob.ReadEntry, version);
                row.Keywords = VariantWriter.SortedKeywords(program);
                File.WriteAllBytes(Path.Combine(dir, $"{program.Index}.dxbc"), program.Dxbc);
                File.WriteAllText(Path.Combine(dir, $"{program.Index}.hlsl"), hlsl);
            }
            catch (Exception e) when (e is NotSupportedException || e is KeyNotFoundException || e is InvalidOperationException)
            {
                row.Target = row.Strict = row.Keywords = "";
                row.Status = VariantRow.Error(e.Message);
            }
            rows.Add(row);
        }
        File.WriteAllLines(Path.Combine(dir, "variants.tsv"), new[] { VariantRow.Header }.Concat(rows.Select(r => r.ToString())));
        return rows;
    }
}
