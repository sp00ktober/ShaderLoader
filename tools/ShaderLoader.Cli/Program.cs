using ShaderLoader;

const string Usage = "usage: ShaderLoader.Cli list <game data dir or bundle>\n"
    + "       ShaderLoader.Cli dump <game data dir or bundle> <out dir> <shader name>...\n"
    + "       ShaderLoader.Cli edit <game data dir> <assembly> <out dir> [--set <id>] [shader...]\n"
    + "       ShaderLoader.Cli inspect <game data dir or bundle> [shader name] [--fields]\n"
    + "       ShaderLoader.Cli check <game data dir> [names file]";

switch (args.FirstOrDefault())
{
    case "list":
        return ListCommand.Run(args);
    case "dump":
        return DumpCommand.Run(args);
    case "edit":
        return EditCommand.Run(args);
    case "inspect":
        return InspectCommand.Run(args);
    case "check":
        return CheckCommand.Run(args);
    default:
        Console.Error.WriteLine(Usage);
        return 2;
}
