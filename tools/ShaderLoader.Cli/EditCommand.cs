using System.Globalization;
using System.Reflection;
using ShaderLoader.Decompile;
using ShaderLoader.Edits;

namespace ShaderLoader;

// edit <game data dir> <assembly> <out dir> [--set <id>] [shader...]: runs the edit sets of a mod's assembly outside the
// game, as ShaderBuilder.Build does before compiling. The sets are the EditSets of a public static member `All` of a public
// static class of the assembly. Each shader (default: every shader a set names) gets the sets that name it, or with --set
// the one set of that id, whatever shaders it names. The edited HLSL goes to <out dir>/<shader>/<blob>.hlsl with a
// variants.tsv that tools/compile.sh reads; a row per program with ok or the error; stdout has the same.
internal static class EditCommand
{
    public static int Run(string[] args)
    {
        string setId = null;
        var rest = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--set" && i + 1 < args.Length)
            {
                setId = args[++i];
            }
            else
            {
                rest.Add(args[i]);
            }
        }
        if (rest.Count < 3)
        {
            Console.Error.WriteLine("usage: ShaderLoader.Cli edit <game data dir> <assembly> <out dir> [--set <id>] [shader...]");
            return 2;
        }
        var sets = Sets(Assembly.LoadFrom(Path.GetFullPath(rest[1])));
        if (setId != null)
        {
            sets = sets.Where(s => s.Id == setId).ToList();
            if (sets.Count == 0)
            {
                Console.Error.WriteLine($"no set '{setId}' in {rest[1]}");
                return 2;
            }
        }
        var shaders = rest.Skip(3).ToList();
        if (shaders.Count == 0)
        {
            shaders = sets.SelectMany(s => s.Shaders).Distinct().ToList();
        }
        using var builder = new ShaderBuilder(rest[0], File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));
        var failed = 0;
        foreach (string shader in shaders)
        {
            foreach (EditSet set in sets.Where(s => setId != null || s.Shaders.Contains(shader)))
            {
                failed += Edit(builder, set, shader, Path.Combine(rest[2], shader.Replace('/', '_'))) ? 0 : 1;
            }
        }
        return failed == 0 ? 0 : 1;
    }

    private static List<EditSet> Sets(Assembly assembly)
    {
        var sets = new List<EditSet>();
        foreach (Type type in assembly.GetExportedTypes().Where(t => t.IsAbstract && t.IsSealed))
        {
            object all = type.GetProperty("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                ?? type.GetField("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (all is IEnumerable<EditSet> list)
            {
                sets.AddRange(list);
            }
        }
        return sets;
    }

    private static bool Edit(ShaderBuilder builder, EditSet set, string shader, string dir)
    {
        Directory.CreateDirectory(dir);
        var rows = new List<string>();
        string status = "ok";
        double ms = 0;
        try
        {
            var programs = builder.Edit(shader, set);
            ms = builder.Timings.Last(t => t.Shader == shader && t.Compiler == "edit").Ms;
            foreach (EditedProgram p in programs)
            {
                var src = p.Source;
                string name = p.AddedKeywords.Length == 0 ? src.Index.ToString(CultureInfo.InvariantCulture) : $"{src.Index}+{string.Join("+", p.AddedKeywords)}";
                File.WriteAllText(Path.Combine(dir, name + ".hlsl"), p.Hlsl);
                rows.Add(string.Join("\t", name, src.SubShader, src.Pass, src.PassName, src.LightMode, src.Stage, src.Target, src.Strict ? "1" : "0",
                    string.Join(" ", src.Keywords.Concat(p.AddedKeywords)), string.Join(",", src.Tiers), src.Hash, "ok"));
            }
        }
        catch (EditException e)
        {
            status = "error: " + e.Message.Replace('\t', ' ').Replace('\n', ' ');
            rows.Add(string.Join("\t", "-", "", "", "", "", "", "", "", "", "", "", status));
        }
        File.WriteAllLines(Path.Combine(dir, "variants.tsv"), new[] { VariantFiles.Header }.Concat(rows));
        Console.WriteLine($"{shader}\t{set.Id}\t{rows.Count}\t{ms.ToString("F0", CultureInfo.InvariantCulture)} ms\t{status}");
        return status == "ok";
    }
}
