using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// A compiler that returns our own compiled pixel program for every program, or fails for sources with a marker.
internal sealed class FakeCompiler : IHlslCompiler
{
    private int _calls;

    public string Dll => "fake";

    public string Identity { get; set; } = "fake-1";

    public string FailOn { get; set; }

    public int Calls => _calls;

    public byte[] Compile(string source, string entry, string target, uint flags, out string errors)
    {
        Interlocked.Increment(ref _calls);
        if (FailOn != null && source.Contains(FailOn))
        {
            errors = "fake compile error";
            return null;
        }
        errors = "";
        return Study.Dxbc("InputsBase.ms");
    }
}

// A copy of the study data folder and a cache folder of its own, removed at the end.
internal sealed class RunFixture : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("run").FullName;

    public RunFixture()
    {
        Directory.CreateDirectory(Data);
        foreach (var file in Directory.GetFiles(Study.Data))
            System.IO.File.Copy(file, Path.Combine(Data, Path.GetFileName(file)));
    }

    public string Data => Path.Combine(_root, "data");

    public string Cache => Path.Combine(_root, "cache");

    public string DataFile => Directory.GetFiles(Data, "*.assets").Single();

    public static readonly string[] Shaders = { "InputsBase", "InputsVec", "InputsArr", "InputsTex", "InputsCb", "InputsMat", "InputsScalars", "InputsBuf", "InputsKw" };

    // A set that tints the pixel programs of these shaders.
    public static EditSet Tint(string id, params string[] shaders) =>
        new EditSet(id, shaders.Select(Study.Name).ToArray()).Edit(p => p.Is(Stage.Pixel), p => p.Read("_Tint", "float4(1, 0, 0, 1)"));

    public static ShaderBuilder Builder(string data) => new ShaderBuilder(data, System.IO.File.ReadAllBytes(Study.File("shaderloader-template.bundle")));

    // Runs the sets to the end and returns the results by shader.
    public Dictionary<string, ShaderResult> Run(IEnumerable<EditSet> sets, FakeCompiler compiler = null, int threads = 2, string version = "1", Func<ShaderBuilder, ShaderBuilder> builder = null)
    {
        using var b = builder?.Invoke(null) ?? Builder(Data);
        using var run = new ShaderRun(sets, b, compiler ?? new FakeCompiler(), Cache, threads, version);
        return run.Results().ToDictionary(r => r.Shader);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
