namespace ShaderLoader.Edits;

// What an edit set adds to every program it changes: the mod's functions and its own inputs.
internal sealed class SetAdditions
{
    public string Id = "";
    public readonly List<string> Prelude = new List<string>();
    public readonly List<(string Type, string Name, int Count)> Inputs = new List<(string, string, int)>();
    public readonly List<(string Type, string Name)> Textures = new List<(string, string)>();
}
