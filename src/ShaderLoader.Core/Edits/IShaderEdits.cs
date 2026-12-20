using ShaderLoader.Decompile;

namespace ShaderLoader.Edits;

// What ShaderBuilder.Build applies to a game shader; EditSet implements it.
public interface IShaderEdits
{
    // The programs that change. Throws EditException when an edit does not fit, and then nothing of the shader changes.
    IEnumerable<EditedProgram> Apply(IReadOnlyList<SourceProgram> programs);

    // SubShader tags to set, as (name, value).
    IReadOnlyList<(string Name, string Value)> Tags { get; }
}

// One of the shader's programs and its decompile, not written yet.
public sealed class SourceProgram
{
    public readonly ShaderProgram Program;
    public readonly DxbcToHlsl Code;
    public readonly string Shader; // the shader's name, for error messages

    public SourceProgram(ShaderProgram program, DxbcToHlsl code, string shader = "")
    {
        Program = program;
        Code = code;
        Shader = shader;
    }
}

// The HLSL that replaces a program or, with added keywords, becomes a new variant next to it. Inputs the source program
// lacks are found in the compiled code (its RDEF chunk) and bound by name.
public sealed class EditedProgram
{
    public readonly ShaderProgram Source;
    public readonly string Hlsl;
    public readonly string[] AddedKeywords;

    public EditedProgram(ShaderProgram source, string hlsl, params string[] addedKeywords)
    {
        Source = source;
        Hlsl = hlsl;
        AddedKeywords = addedKeywords;
    }
}

public sealed class EditException : Exception
{
    public EditException()
    {
    }

    public EditException(string message) : base(message)
    {
    }

    public EditException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
