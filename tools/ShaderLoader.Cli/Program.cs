using ShaderLoader;

const string Usage = "usage: ShaderLoader.Cli dump <game data dir> <out dir> <shader name>... | --list";
if (args.Length < 4 || args[0] != "dump")
{
    Console.Error.WriteLine(Usage);
    return 2;
}

using var builder = new ShaderBuilder(args[1], File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));
if (args[3] == "--list")
{
    foreach (var name in builder.Names())
        Console.WriteLine(name);
    return 0;
}

int failed = 0;
foreach (var name in args.Skip(3))
{
    try
    {
        var rows = builder.Dump(name, Path.Combine(args[2], name.Replace('/', '_')));
        int bad = rows.Count(r => !r.EndsWith("\tok"));
        Console.WriteLine($"{name}: {rows.Count} variants, {bad} not written");
        failed += bad;
    }
    catch (KeyNotFoundException e)
    {
        Console.WriteLine(e.Message);
        failed++;
    }
}
return failed == 0 ? 0 : 1;
