using ShaderLoader.Decompile;
using ShaderLoader.Edits;

namespace ShaderLoader;

// check <game data dir> [names file]: for each program of the named shaders (default: all), builds the edit graph and prints
// the program as an edit set that changes nothing would; the two must be the same text. Run it after a game update. Prints a
// line per program that is not ok and a summary; fails when there is one.
internal static class CheckCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 2 || args.Length > 3)
        {
            Console.Error.WriteLine("usage: ShaderLoader.Cli check <game data dir> [names file]");
            return 2;
        }
        using var builder = ShaderSource.NewBuilder(args[1]);
        var names = args.Length == 3 ? File.ReadAllLines(args[2]).Where(name => name.Length > 0).ToList() : builder.Names().ToList();
        int programCount = 0, failed = 0;
        foreach (string name in names)
        {
            var (file, shader) = builder.Read(name);
            var blob = new ShaderBlob(shader);
            var version = ShaderBuilder.VersionOf(file);
            foreach (ShaderProgram program in blob.Programs())
            {
                var source = new SourceProgram(program, VariantWriter.OpenProgram(program, blob.ReadEntry, version), name);
                string problem = ProblemOf(source);
                programCount++;
                if (problem != null)
                {
                    failed++;
                    Console.WriteLine($"{name}\t{program.Index}\t{program.Stage}\t{problem}");
                }
            }
        }
        Console.WriteLine($"{programCount} programs, {failed} not ok");
        return failed == 0 ? 0 : 1;
    }

    // What is wrong with the program, or null.
    private static string ProblemOf(SourceProgram source)
    {
        try
        {
            string game = source.Code.Write();
            string edited = new EditSet("check", source.Shader).Edit(program => true, program => { }).Apply(new[] { source }).Single().Hlsl;
            return edited == game ? null : "differs without edits";
        }
        catch (Exception e) when (e is EditException || e is NotSupportedException)
        {
            return "error: " + e.Message.Replace('\n', ' ').Replace('\t', ' ');
        }
    }
}
