using ShaderLoader.Decompile;

namespace ShaderLoader;

// dump <game data dir or bundle> <out dir> <shader name>...: each shader's programs as <blob>.hlsl and <blob>.dxbc with a
// variants.tsv, in <out dir>/<shader>. Prints a line per shader; fails when a program does not convert.
internal static class DumpCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("usage: ShaderLoader.Cli dump <game data dir or bundle> <out dir> <shader name>...");
            return 2;
        }
        using var source = ShaderSource.Open(args[1]);
        int failed = 0;
        foreach (string name in args.Skip(3))
        {
            try
            {
                var (file, shader) = source.Read(name);
                var rows = VariantFiles.Write(shader, new ShaderBlob(shader), ShaderBuilder.VersionOf(file), Path.Combine(args[2], ShaderSource.Folder(name)));
                int notWritten = rows.Count(row => !row.IsOk);
                Console.WriteLine($"{name}: {rows.Count} variants, {notWritten} not written");
                failed += notWritten;
            }
            catch (KeyNotFoundException e)
            {
                Console.WriteLine(e.Message);
                failed++;
            }
        }
        return failed == 0 ? 0 : 1;
    }
}
