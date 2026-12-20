using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// Our own shaders (template/Assets/ShaderLoader/Study) as Unity built them, laid out the way ShaderBuilder reads the game:
// as a data file in a folder.
internal static class Study
{
    private static readonly Lazy<TempFolder> DataDir = new(() =>
    {
        var folder = new TempFolder("study");
        ExtractAssets(File.ReadAllBytes(PathOf("study.bundle")), folder.File("study.assets"));
        return folder;
    });

    // The folder with the study shaders as a data file.
    public static string Data => DataDir.Value.Path;

    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, name);

    public static byte[] Dxbc(string name) => File.ReadAllBytes(PathOf(name + ".dxbc"));

    // The template bundle every builder is made from.
    public static byte[] Template => File.ReadAllBytes(PathOf("shaderloader-template.bundle"));

    public static ShaderBuilder Builder() => new(Data, Template);

    public static void Cleanup()
    {
        if (DataDir.IsValueCreated)
            DataDir.Value.Dispose();
    }

    // The assets file inside a bundle, written to path as a data file.
    public static void ExtractAssets(byte[] bundle, string path)
    {
        var manager = new AssetsManager();
        var loaded = manager.LoadBundleFile(new MemoryStream(bundle), "bundle", true);
        var info = loaded.file.BlockAndDirInfo.DirectoryInfos[0];
        loaded.file.DataReader.Position = info.Offset;
        File.WriteAllBytes(path, loaded.file.DataReader.ReadBytes((int)info.DecompressedSize));
        manager.UnloadAll(true);
    }

    // The ForwardAdd DIRECTIONAL programs of a stage (of both with none given).
    public static IEnumerable<SourceProgram> AddPassPrograms(IReadOnlyList<SourceProgram> programs, string stage = null) =>
        programs.Where(p => p.Program.LightMode == "FORWARDADD" && p.Program.Keywords.SequenceEqual(new[] { "DIRECTIONAL" }) && (stage == null || p.Program.Stage == stage));

    public static string Name(string shader) => "ShaderLoader/Study/" + shader;

    // The shaders of a bundle by their short names, as Unity wrote them.
    public static Dictionary<string, AssetTypeValueField> ShadersOf(byte[] bundle)
    {
        var manager = new AssetsManager();
        var loaded = manager.LoadBundleFile(new MemoryStream(bundle), "bundle", true);
        var file = manager.LoadAssetsFileFromBundle(loaded, 0, false);
        return file.file.GetAssetsOfType(AssetClassID.Shader).Select(info => manager.GetBaseField(file, info))
            .ToDictionary(field => field["m_ParsedForm"]["m_Name"].AsString.Substring(Name("").Length));
    }

    // Unity's own build of the study shaders, read anew at each access.
    public static Dictionary<string, AssetTypeValueField> Unity => ShadersOf(File.ReadAllBytes(PathOf("study.bundle")));

    public static ShaderProgram Program(AssetTypeValueField shader, string stage, string lightMode = "", params string[] keywords) =>
        new ShaderBlob(shader).Programs().Single(p => p.Stage == stage && p.LightMode.Equals(lightMode, StringComparison.OrdinalIgnoreCase)
            && p.Keywords.OrderBy(k => k).SequenceEqual(keywords.OrderBy(k => k)));

    // A pass's stage program by the pass's LightMode tag.
    public static AssetTypeValueField Stage(AssetTypeValueField shader, string stage, string lightMode)
    {
        foreach (var pass in shader["m_ParsedForm"]["m_SubShaders.Array"][0]["m_Passes.Array"].Children)
        {
            if (pass["m_State"]["m_Tags"]["tags.Array"].Children.Any(t => t["first"].AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                    && t["second"].AsString.Equals(lightMode, StringComparison.OrdinalIgnoreCase)))
                return pass[stage == "vs" ? "progVertex" : "progFragment"];
        }
        throw new KeyNotFoundException(lightMode);
    }

    public static string[] KeywordNames(AssetTypeValueField shader) =>
        shader["m_ParsedForm"]["m_KeywordNames.Array"].Children.Select(c => c.AsString).ToArray();

    // The sub-programs of a tier as keyword names (in the shader's order of keywords), requirements and program type,
    // each with the keywords of its entry's header, in list order.
    public static string[] Slots(AssetTypeValueField shader, string stage, string lightMode, int tier = 3)
    {
        var names = KeywordNames(shader);
        var blob = new ShaderBlob(shader);
        var programs = blob.Programs().ToDictionary(p => p.Index);
        return Stage(shader, stage, lightMode)["m_PlayerSubPrograms.Array"][tier]["Array"].Children.Select(c =>
            $"[{string.Join(" ", c["m_KeywordIndices.Array"].Children.Select(k => names[k.AsUShort]))}] req {c["m_ShaderRequirements"].AsLong} " +
            $"type {c["m_GpuProgramType"].AsSByte} entry [{string.Join(" ", programs[(int)c["m_BlobIndex"].AsUInt].Keywords)}]").ToArray();
    }

    // The keywords the stage's program selects on, as names.
    public static string[] Mask(AssetTypeValueField shader, string stage, string lightMode)
    {
        var names = KeywordNames(shader);
        return Stage(shader, stage, lightMode)["m_SerializedKeywordStateMask.Array"].Children.Select(c => names[c.AsUShort]).ToArray();
    }

    // The fixture compiled by the compiler tag (ms or wine) stands for the edited program.
    public static byte[] Build(string shader, Func<IReadOnlyList<SourceProgram>, IEnumerable<EditedProgram>> edits, string compiler)
    {
        using var builder = Builder();
        return builder.Build(Name(shader), p => Dxbc($"{p.Hlsl}.{compiler}"), Edits(edits));
    }

    public static IShaderEdits Edits(Func<IReadOnlyList<SourceProgram>, IEnumerable<EditedProgram>> edits) => new Stub(edits);

    private sealed class Stub : IShaderEdits
    {
        private readonly Func<IReadOnlyList<SourceProgram>, IEnumerable<EditedProgram>> _edits;

        public Stub(Func<IReadOnlyList<SourceProgram>, IEnumerable<EditedProgram>> edits) => _edits = edits;

        public IEnumerable<EditedProgram> Apply(IReadOnlyList<SourceProgram> programs) => _edits(programs);

        public IReadOnlyList<(string Name, string Value)> Tags => Array.Empty<(string, string)>();
    }
}

[TestClass]
public static class Cleanup
{
    [AssemblyCleanup]
    public static void Run() => Study.Cleanup();
}
