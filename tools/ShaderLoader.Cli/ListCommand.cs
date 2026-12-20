namespace ShaderLoader;

// list <game data dir or bundle>: the names of its shaders.
internal static class ListCommand
{
    public static int Run(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: ShaderLoader.Cli list <game data dir or bundle>");
            return 2;
        }
        using var source = ShaderSource.Open(args[1]);
        foreach (string name in source.Names())
            Console.WriteLine(name);
        return 0;
    }
}
