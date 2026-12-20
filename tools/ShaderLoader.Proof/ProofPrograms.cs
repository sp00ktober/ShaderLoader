using ShaderLoader.Decompile;
using ShaderLoader.Edits;

namespace ShaderLoader.Proof;

// A program of a game shader, ready for edit sets.
internal sealed class ProofProgram
{
    public string Shader;
    public SourceProgram Source;
    public ShaderProgram Program => Source.Program;
}

internal static class ProofPrograms
{
    public static ShaderBuilder NewBuilder(string dataDir) =>
        new ShaderBuilder(dataDir, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));

    public static List<ProofProgram> Of(ShaderBuilder builder, IEnumerable<string> shaderNames)
    {
        var programs = new List<ProofProgram>();
        foreach (string name in shaderNames.Where(n => n.Length > 0))
        {
            var (file, shader) = builder.Read(name);
            var blob = new ShaderBlob(shader);
            var version = ShaderBuilder.VersionOf(file);
            foreach (ShaderProgram program in blob.Programs())
                programs.Add(new ProofProgram { Shader = name, Source = new SourceProgram(program, VariantWriter.OpenProgram(program, blob.ReadEntry, version), name) });
        }
        return programs;
    }
}
