using System.Globalization;
using ShaderLoader.Proof;

const string Usage = "usage: ShaderLoader.Proof identity <game data dir> <names file> <out dir> <sample size>\n"
    + "       ShaderLoader.Proof canon <base dir> <dir>...";

if (args.Length == 5 && args[0] == "identity")
    return IdentityCommand.Run(args[1], args[2], args[3], int.Parse(args[4], CultureInfo.InvariantCulture));
if (args.Length >= 3 && args[0] == "canon")
    return CanonCommand.Run(args[1], args.Skip(2).ToArray());
Console.Error.WriteLine(Usage);
return 2;
