using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ShaderLoader;

// Usage: Compile <dll> <tag> <dump dir>...
//   compiles each ok row of <dir>/variants.tsv to <dir>/<blob>.<tag>.dxbc (an error to <blob>.<tag>.err) and writes
//   <dir>/compile-<tag>.tsv with the time of each compile.
//        Compile <dll> <tag> --source <out dir> <file.hlsl>...
//   compiles each file's main to <out dir>/<name>.<tag>.dxbc for the target of its "// target: " line (default ps_5_0).
// Exits 1 when a program did not compile.
const string DefaultTarget = "ps_5_0";
var clock = Stopwatch.StartNew();
using var compiler = new HlslCompiler(args[0]);
string tag = args[1];
Console.WriteLine($"{args[0]} loaded in {clock.Elapsed.TotalMilliseconds:F1} ms");
int failed = args[2] == "--source" ? CompileSources(args[3], args.Skip(4)) : args.Skip(2).Sum(CompileDump);
return failed == 0 ? 0 : 1;

int CompileSources(string outDir, IEnumerable<string> files)
{
    int failedCount = 0;
    foreach (string file in files)
    {
        string source = File.ReadAllText(file);
        var target = Regex.Match(source, @"^// target: (\S+)", RegexOptions.Multiline);
        var code = compiler.Compile(source, "main", target.Success ? target.Groups[1].Value : DefaultTarget, HlslCompiler.OptimizationLevel3, out var errors);
        if (code == null)
        {
            Console.Error.WriteLine($"{file}: {errors}");
            failedCount++;
            continue;
        }
        File.WriteAllBytes(Path.Combine(outDir, $"{Path.GetFileNameWithoutExtension(file)}.{tag}.dxbc"), code);
        Console.WriteLine($"{file}: {code.Length} bytes");
    }
    return failedCount;
}

int CompileDump(string dir)
{
    var rows = File.ReadAllLines(Path.Combine(dir, "variants.tsv")).Skip(1).Select(VariantRow.Parse).Where(row => row.IsOk);
    using var log = new StreamWriter(Path.Combine(dir, $"compile-{tag}.tsv"));
    log.WriteLine("blob\ttarget\tms\tbytes\tstatus");
    int compiled = 0, failedCount = 0;
    double totalMilliseconds = 0;
    foreach (var row in rows)
    {
        string hlsl = File.ReadAllText(Path.Combine(dir, $"{row.Blob}.hlsl"));
        uint flags = HlslCompiler.OptimizationLevel3 | (row.Strict == "1" ? HlslCompiler.IeeeStrictness : 0);
        clock.Restart();
        var code = compiler.Compile(hlsl, "main", row.Target, flags, out var errors);
        double milliseconds = clock.Elapsed.TotalMilliseconds;
        totalMilliseconds += milliseconds;
        string errorFile = Path.Combine(dir, $"{row.Blob}.{tag}.err");
        if (code != null)
        {
            compiled++;
            File.WriteAllBytes(Path.Combine(dir, $"{row.Blob}.{tag}.dxbc"), code);
            File.Delete(errorFile);
        }
        else
        {
            failedCount++;
            File.WriteAllText(errorFile, errors);
        }
        log.WriteLine(string.Join("\t", row.Blob, row.Target, milliseconds.ToString("F1", CultureInfo.InvariantCulture), code?.Length ?? 0, code != null ? "ok" : "error"));
    }
    Console.WriteLine($"{Path.GetFileName(dir)}: {compiled} compiled, {failedCount} failed, {totalMilliseconds:F0} ms");
    return failedCount;
}
