using System.Globalization;
using System.Reflection;
using ShaderLoader.Edits;

namespace ShaderLoader;

// edit <game data dir> <assembly> <out dir> [--set <id>] [shader...]: runs the edit sets of a mod's assembly outside the
// game, as ShaderBuilder.Build does before compiling. The sets are the EditSets of a public static member `All` of a public
// static class of the assembly. Each shader (default: every shader a set names) gets the sets that name it, or with --set
// the one set of that id, whatever shaders it names. The edited HLSL goes to <out dir>/<shader>/<blob>.hlsl with a
// variants.tsv that tools/compile.sh reads; a row per program with ok or the error; stdout has the same.
internal static class EditCommand
{
    private const string Usage = "usage: ShaderLoader.Cli edit <game data dir> <assembly> <out dir> [--set <id>] [shader...]";

    public static int Run(string[] args)
    {
        var (setId, positional) = ParseArguments(args);
        if (positional.Count < 3)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        string dataDir = positional[0], assembly = positional[1], outDir = positional[2];
        var sets = SetsOf(Assembly.LoadFrom(Path.GetFullPath(assembly)));
        if (setId != null)
        {
            sets = sets.Where(set => set.Id == setId).ToList();
            if (sets.Count == 0)
            {
                Console.Error.WriteLine($"no set '{setId}' in {assembly}");
                return 2;
            }
        }
        var shaders = positional.Skip(3).ToList();
        if (shaders.Count == 0)
            shaders = sets.SelectMany(set => set.Shaders).Distinct().ToList();
        using var builder = ShaderSource.NewBuilder(dataDir);
        int failed = 0;
        foreach (string shader in shaders)
        {
            foreach (EditSet set in sets.Where(s => setId != null || s.Shaders.Contains(shader)))
                failed += Edit(builder, set, shader, Path.Combine(outDir, ShaderSource.Folder(shader))) ? 0 : 1;
        }
        return failed == 0 ? 0 : 1;
    }

    private static (string SetId, List<string> Positional) ParseArguments(string[] args)
    {
        string setId = null;
        var positional = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--set" && i + 1 < args.Length)
                setId = args[++i];
            else
                positional.Add(args[i]);
        }
        return (setId, positional);
    }

    private static List<EditSet> SetsOf(Assembly assembly)
    {
        var sets = new List<EditSet>();
        foreach (Type type in assembly.GetExportedTypes().Where(t => t.IsAbstract && t.IsSealed))
        {
            object all = type.GetProperty("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                ?? type.GetField("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (all is IEnumerable<EditSet> list)
                sets.AddRange(list);
        }
        return sets;
    }

    // Writes the edited programs of one shader and set; false when an edit does not fit.
    private static bool Edit(ShaderBuilder builder, EditSet set, string shader, string dir)
    {
        Directory.CreateDirectory(dir);
        var rows = new List<VariantRow>();
        double milliseconds = 0;
        try
        {
            var programs = builder.Edit(shader, set);
            milliseconds = builder.Timings.LastMilliseconds(shader, BuildStep.Edit);
            foreach (EditedProgram program in programs)
            {
                string blob = program.Source.Index.ToString(CultureInfo.InvariantCulture) + VariantRow.KeywordSuffix(program.AddedKeywords);
                File.WriteAllText(Path.Combine(dir, blob + ".hlsl"), program.Hlsl);
                var row = VariantRow.Of(blob, program.Source);
                row.Keywords = string.Join(" ", program.Source.Keywords.Concat(program.AddedKeywords));
                rows.Add(row);
            }
        }
        catch (EditException e)
        {
            rows.Add(new VariantRow { Blob = "-", Status = VariantRow.Error(e.Message) });
        }
        File.WriteAllLines(Path.Combine(dir, "variants.tsv"), new[] { VariantRow.Header }.Concat(rows.Select(row => row.ToString())));
        var failedRow = rows.Find(row => !row.IsOk);
        string status = failedRow?.Status ?? "ok";
        Console.WriteLine($"{shader}\t{set.Id}\t{rows.Count}\t{milliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms\t{status}");
        return failedRow == null;
    }
}
