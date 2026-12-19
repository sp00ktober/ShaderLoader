using System.Diagnostics;
using ShaderLoader;
using ShaderLoader.Edits;

// Usage: LoadTime <game data dir> <template bundle> <shader list> <compiler dll> <cache dir> <threads>...
// Per thread count: a first start (empty cache), then a start from the cache. The edit is the sample mod's: the sun's color
// of every lit pass times a red. Prints wall time, the seconds summed over threads per step, the peak working set.
var (data, template, list, dll, cache) = (args[0], File.ReadAllBytes(args[1]), File.ReadAllLines(args[2]).Where(l => l.Length > 0).ToArray(), args[3], args[4]);
using var compiler = new HlslCompiler(dll);
Console.WriteLine($"compiler {compiler.ModulePath} {compiler.Version}; {list.Length} shaders");
EditSet Set() => new EditSet("loadtime", list).Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => p.Read("_LightColor0", "_LightColor0 * float4(1.0, 0.3, 0.3, 1.0)"));
foreach (int threads in args.Skip(5).Select(int.Parse))
{
    if (Directory.Exists(cache))
        Directory.Delete(cache, true);
    foreach (string pass in new[] { "first start", "cached start" })
    {
        var clock = Stopwatch.StartNew();
        using var builder = new ShaderBuilder(data, template);
        using var run = new ShaderRun(new[] { Set() }, builder, compiler, cache, threads, "loadtime");
        var results = run.Results().ToList();
        double Sum(string step) { lock (builder.Timings) return builder.Timings.Where(t => t.Compiler == step || (step == "compile" && t.Index >= 0)).Sum(t => t.Ms) / 1000; }
        Console.WriteLine($"{threads} threads, {pass}: {clock.Elapsed.TotalSeconds:F1} s; {run.Cached} cached, {run.Built} built, {run.Failed} failed; " +
            $"summed seconds: read {Sum("read"):F1}, decompile {Sum("decompile"):F1}, edit {Sum("edit"):F1}, compile {Sum("compile"):F1}, bundle {Sum("bundle"):F1}; " +
            $"peak working set {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB; bundles {results.Where(r => r.Ok).Sum(r => (long)r.Bundle.Length) >> 20} MB");
        // The same input must give the same bytes whatever the thread count and the cache.
        var all = results.Where(r => r.Ok).OrderBy(r => r.Shader, StringComparer.Ordinal).SelectMany(r => r.Bundle).ToArray();
        Console.WriteLine($"  hash of all bundles {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(all))[..16]}");
        File.WriteAllLines(Path.Combine(Path.GetDirectoryName(cache.TrimEnd('\\', '/'))!, $"hashes-{threads}-{pass.Split(' ')[0]}.tsv"),
            results.Where(r => r.Ok).OrderBy(r => r.Shader, StringComparer.Ordinal).Select(r => r.Shader + "\t" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(r.Bundle))[..16]));
        foreach (var r in results.Where(r => !r.Ok).Take(5))
            Console.WriteLine($"  {r.Shader}: {r.Error.Split('\n')[0]}");
    }
}
