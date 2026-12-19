using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// Our own shaders (template/Assets/ShaderLoader/Study) as Unity built them, laid out the way ShaderBuilder reads the game:
// as a data file in a folder.
internal static class Study
{
    private static readonly Lazy<string> DataDir = new(() =>
    {
        var dir = Directory.CreateTempSubdirectory("study");
        var manager = new AssetsManager();
        var bundle = manager.LoadBundleFile(File("study.bundle"), true);
        var info = bundle.file.BlockAndDirInfo.DirectoryInfos[0];
        bundle.file.DataReader.Position = info.Offset;
        System.IO.File.WriteAllBytes(Path.Combine(dir.FullName, "study.assets"), bundle.file.DataReader.ReadBytes((int)info.DecompressedSize));
        manager.UnloadAll(true);
        return dir.FullName;
    });

    // The folder with the study shaders as a data file.
    public static string Data => DataDir.Value;

    public static string File(string name) => Path.Combine(AppContext.BaseDirectory, name);

    public static byte[] Dxbc(string name) => System.IO.File.ReadAllBytes(File(name + ".dxbc"));

    public static ShaderBuilder Builder() => new(DataDir.Value, System.IO.File.ReadAllBytes(File("shaderloader-template.bundle")));

    public static void Cleanup()
    {
        if (DataDir.IsValueCreated)
            Directory.Delete(DataDir.Value, true);
    }

    public static string Name(string shader) => "ShaderLoader/Study/" + shader;

    // The shader of a bundle, as Unity wrote it.
    public static AssetTypeValueField Read(byte[] bundle, string shader)
    {
        var manager = new AssetsManager();
        var b = manager.LoadBundleFile(new MemoryStream(bundle), "bundle", true);
        var file = manager.LoadAssetsFileFromBundle(b, 0, false);
        foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader))
        {
            var field = manager.GetBaseField(file, info);
            if (field["m_ParsedForm"]["m_Name"].AsString == Name(shader))
                return field;
        }
        throw new KeyNotFoundException(shader);
    }

    // Unity's own build of a study shader.
    public static AssetTypeValueField Unity(string shader)
    {
        var manager = new AssetsManager();
        var bundle = manager.LoadBundleFile(File("study.bundle"), true);
        var file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
        foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader))
        {
            var field = manager.GetBaseField(file, info);
            if (field["m_ParsedForm"]["m_Name"].AsString == Name(shader))
                return field;
        }
        throw new KeyNotFoundException(shader);
    }

    public static IEnumerable<string> Shaders()
    {
        var manager = new AssetsManager();
        var bundle = manager.LoadBundleFile(File("study.bundle"), true);
        var file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
        return file.file.GetAssetsOfType(AssetClassID.Shader).Select(i => manager.GetBaseField(file, i)["m_ParsedForm"]["m_Name"].AsString.Substring(Name("").Length)).ToList();
    }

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
