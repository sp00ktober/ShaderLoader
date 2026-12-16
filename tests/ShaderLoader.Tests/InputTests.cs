using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// ShaderBuilder adds the inputs of an edited program's compiled code (fixtures: our own programs compiled under Wine with
// Microsoft's compiler and with vkd3d's) to its parameters, and Unity's own build of a shader with that input has the same.
[TestClass]
public class InputTests
{
    private const string Base = "InputsBase";

    // The pixel program of Base replaced by the fixture's compile.
    private static byte[] Build(string fixture, string compiler) =>
        Study.Build(Base, programs => programs.Where(p => p.Program.Stage == "ps").Select(p => new EditedProgram(p.Program, fixture)), compiler);

    private static string[] Layout(byte[] bundle, string shader) => ShaderLoader.Tests.Layout.Of(Study.Read(bundle, shader), Study.Program(Study.Read(bundle, shader), "ps"));

    [TestMethod]
    [DataRow("Vec", "ms")]
    [DataRow("Vec", "wine")]
    [DataRow("Arr", "ms")]
    [DataRow("Arr", "wine")]
    [DataRow("Tex", "ms")]
    [DataRow("Tex", "wine")]
    [DataRow("Cb", "ms")]
    [DataRow("Cb", "wine")]
    [DataRow("Mat", "ms")]
    [DataRow("Mat", "wine")]
    [DataRow("Scalars", "ms")]
    [DataRow("Scalars", "wine")]
    [DataRow("Buf", "ms")]
    [DataRow("Buf", "wine")]
    public void AddedInputMatchesUnity(string input, string compiler)
    {
        var built = Build("Inputs" + input, compiler);
        CollectionAssert.AreEqual(Layout(System.IO.File.ReadAllBytes(Study.File("study.bundle")), "Inputs" + input), Layout(built, Base));
    }
}

[TestClass]
public class InputKindTests
{
    private static byte[] Build(string shader, Func<ShaderProgram, bool> pick, string fixture, string compiler) =>
        Study.Build(shader, programs => programs.Where(p => pick(p.Program)).Select(p => new EditedProgram(p.Program, fixture)), compiler);

    [TestMethod]
    [DataRow("ms")]
    [DataRow("wine")]
    public void AllKindsInOneProgramMatchUnity(string compiler)
    {
        var built = Study.Read(Build("InputsKw", p => p.Stage == "ps" && p.Keywords.Length == 0, "InputsKw", compiler), "InputsKw");
        var unity = Study.Unity("InputsKw");
        CollectionAssert.AreEqual(Layout.Of(unity, Study.Program(unity, "ps", "", "STUDY_KW")), Layout.Of(built, Study.Program(built, "ps")));
    }

    [TestMethod]
    [DataRow("ms")]
    [DataRow("wine")]
    public void TexturesOfEveryKindAndBuffersMatchUnity(string compiler)
    {
        var built = Study.Read(Build("InputsKw2", p => p.Stage == "ps" && p.Keywords.Length == 0, "InputsKw2", compiler), "InputsKw2");
        var unity = Study.Unity("InputsKw2");
        CollectionAssert.AreEqual(Layout.Of(unity, Study.Program(unity, "ps", "", "STUDY_KW")), Layout.Of(built, Study.Program(built, "ps")));
    }

    [TestMethod]
    [DataRow("ms")]
    [DataRow("wine")]
    public void UneditedInputsAddNothing(string compiler)
    {
        var built = Study.Read(Build("InputsBase", p => p.Stage == "ps", "InputsBase", compiler), "InputsBase");
        var unity = Study.Unity("InputsBase");
        CollectionAssert.AreEqual(Layout.Of(unity, Study.Program(unity, "ps")), Layout.Of(built, Study.Program(built, "ps")));
        Assert.AreEqual(new ShaderBlob(unity).Count, new ShaderBlob(built).Count);
    }

    [TestMethod]
    [DataRow("BadMatrix", "ms", "float4x4")]
    [DataRow("BadMatrix", "wine", "float4x4")]
    [DataRow("BadStruct", "ms", "class 5")]
    [DataRow("BadStruct", "wine", "class 5")]
    [DataRow("BadSampler", "ms", "my_clamp")]
    [DataRow("BadSampler", "wine", "my_clamp")]
    [DataRow("BadUav", "ms", "input type")]
    public void InputsOfOtherKindsThrow(string fixture, string compiler, string message)
    {
        var e = Assert.ThrowsExactly<NotSupportedException>(() => Build("InputsBase", p => p.Stage == "ps", "Inputs" + fixture, compiler));
        StringAssert.Contains(e.Message, message);
    }

    [TestMethod]
    public void TwoBuildsAreTheSameBytes()
    {
        using var builder = Study.Builder();
        var edits = new[] { "InputsVec", "InputsCb" };
        foreach (var fixture in edits)
        {
            var stub = Study.Edits(programs => programs.Where(p => p.Program.Stage == "ps").Select(p => new EditedProgram(p.Program, fixture)));
            byte[] a = builder.Build(Study.Name("InputsBase"), p => Study.Dxbc(p.Hlsl + ".ms"), stub);
            byte[] b = builder.Build(Study.Name("InputsBase"), p => Study.Dxbc(p.Hlsl + ".ms"), stub);
            CollectionAssert.AreEqual(a, b);
        }
    }
}
