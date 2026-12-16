using System.Diagnostics;
using System.Globalization;
using ShaderLoader;

// Usage: Compile <dll> <tag> <dump dir>...: compiles each ok row of <dir>/variants.tsv to <dir>/<blob>.<tag>.dxbc
// (errors to <blob>.<tag>.err) and writes <dir>/compile-<tag>.tsv with the time of each compile.
//        Compile <dll> --source <target> <out dir> <file.hlsl>...: compiles each file's main to <out dir>/<name>.dxbc.
var sw = Stopwatch.StartNew();
using var compiler = new HlslCompiler(args[0]);
Console.WriteLine($"{args[0]} loaded in {sw.Elapsed.TotalMilliseconds:F1} ms");
if (args[1] == "--source")
{
    foreach (var file in args.Skip(4))
    {
        var code = compiler.Compile(File.ReadAllText(file), "main", args[2], HlslCompiler.OptimizationLevel3, out var errors);
        if (code == null)
        {
            Console.Error.WriteLine($"{file}: {errors}");
            return 1;
        }
        File.WriteAllBytes(Path.Combine(args[3], Path.GetFileNameWithoutExtension(file) + ".dxbc"), code);
        Console.WriteLine($"{file}: {code.Length} bytes");
    }
    return 0;
}
var tag = args[1];
foreach (var dir in args.Skip(2))
{
    var rows = File.ReadAllLines(Path.Combine(dir, "variants.tsv")).Skip(1).Select(l => l.Split('\t')).Where(c => c[11] == "ok");
    using var log = new StreamWriter(Path.Combine(dir, $"compile-{tag}.tsv"));
    log.WriteLine("blob\ttarget\tms\tbytes\tstatus");
    int ok = 0, failed = 0;
    double total = 0;
    foreach (var c in rows)
    {
        var blob = c[0];
        var hlsl = File.ReadAllText(Path.Combine(dir, $"{blob}.hlsl"));
        var flags = HlslCompiler.OptimizationLevel3 | (c[7] == "1" ? HlslCompiler.IeeeStrictness : 0);
        sw.Restart();
        var code = compiler.Compile(hlsl, "main", c[6], flags, out var errors);
        var ms = sw.Elapsed.TotalMilliseconds;
        total += ms;
        var err = Path.Combine(dir, $"{blob}.{tag}.err");
        if (code != null)
        {
            ok++;
            File.WriteAllBytes(Path.Combine(dir, $"{blob}.{tag}.dxbc"), code);
            File.Delete(err);
        }
        else
        {
            failed++;
            File.WriteAllText(err, errors);
        }
        log.WriteLine(string.Join("\t", blob, c[6], ms.ToString("F1", CultureInfo.InvariantCulture), code?.Length ?? 0, code != null ? "ok" : "error"));
    }
    Console.WriteLine($"{Path.GetFileName(dir)}: {ok} compiled, {failed} failed, {total:F0} ms");
}
return 0;
