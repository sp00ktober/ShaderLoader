using ShaderLoader;

// Usage: BlobCheck <game data dir> <shader name> <variants dir> <tag>: replaces each program with <dir>/<blob>.<tag>.dxbc,
// writes the blob, reads it again and checks every entry.
using var builder = new ShaderBuilder(args[0], File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));
var (_, shader) = builder.Read(args[1]);
var blob = new ShaderBlob(shader);
var programs = blob.Programs();
var before = Enumerable.Range(0, blob.Count).Select(blob.Entry).ToList();
var rows = File.ReadAllLines(Path.Combine(args[2], "variants.tsv")).Skip(1).Select(l => l.Split('\t')).ToDictionary(c => int.Parse(c[0]));
int bad = 0;
foreach (var p in programs)
{
    var row = rows[p.Index];
    if (row[10] != p.Hash || row[6] != p.Target || (row[7] == "1") != p.Strict || row[5] != p.Stage)
    {
        Console.WriteLine($"{p.Index}: program {p.Hash} {p.Target} {p.Strict} {p.Stage}, variants.tsv {row[10]} {row[6]} {row[7]} {row[5]}");
        bad++;
    }
    blob.Replace(p.Index, File.ReadAllBytes(Path.Combine(args[2], $"{p.Index}.{args[3]}.dxbc")));
}
blob.Write();
var again = new ShaderBlob(shader);
var replaced = programs.ToDictionary(p => p.Index);
foreach (var p in again.Programs())
{
    if (!p.Dxbc.SequenceEqual(File.ReadAllBytes(Path.Combine(args[2], $"{p.Index}.{args[3]}.dxbc"))))
    {
        Console.WriteLine($"{p.Index}: DXBC not the compiled one");
        bad++;
    }
}
for (int i = 0; i < before.Count; i++)
{
    if (!replaced.ContainsKey(i) && !again.Entry(i).SequenceEqual(before[i]))
    {
        Console.WriteLine($"entry {i} changed");
        bad++;
    }
}
Console.WriteLine($"{args[1]}: {programs.Count} programs, {before.Count} entries, {bad} problems; blob {shader["compressedBlob.Array"].AsByteArray.Length} bytes");
