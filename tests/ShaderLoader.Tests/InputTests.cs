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

    private static string[] Layout(byte[] bundle, string shader) 
    {
        var field = Study.ShadersOf(bundle)[shader];
        return ShaderLoader.Tests.Layout.Of(field, Study.Program(field, "ps"));
    }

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
        CollectionAssert.AreEqual(Layout(File.ReadAllBytes(Study.PathOf("study.bundle")), "Inputs" + input), Layout(built, Base));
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
        var built = Study.ShadersOf(Build("InputsKw", p => p.Stage == "ps" && p.Keywords.Length == 0, "InputsKw", compiler))["InputsKw"];
        var unity = Study.Unity["InputsKw"];
        CollectionAssert.AreEqual(Layout.Of(unity, Study.Program(unity, "ps", "", "STUDY_KW")), Layout.Of(built, Study.Program(built, "ps")));
    }

    [TestMethod]
    [DataRow("ms")]
    [DataRow("wine")]
    public void TexturesOfEveryKindAndBuffersMatchUnity(string compiler)
    {
        var built = Study.ShadersOf(Build("InputsKw2", p => p.Stage == "ps" && p.Keywords.Length == 0, "InputsKw2", compiler))["InputsKw2"];
        var unity = Study.Unity["InputsKw2"];
        CollectionAssert.AreEqual(Layout.Of(unity, Study.Program(unity, "ps", "", "STUDY_KW")), Layout.Of(built, Study.Program(built, "ps")));
    }

    [TestMethod]
    [DataRow("ms")]
    [DataRow("wine")]
    public void UneditedInputsAddNothing(string compiler)
    {
        var built = Study.ShadersOf(Build("InputsBase", p => p.Stage == "ps", "InputsBase", compiler))["InputsBase"];
        var unity = Study.Unity["InputsBase"];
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

[TestClass]
public class InputRuleTests
{
    // What the decompiler calls a buffer, texture and sampler the game's metadata does not list stays the game's.
    [TestMethod]
    public void UnlistedResourcesAreTheGames()
    {
        var rdef = new ResourceDefinitions();
        var raw = new ResourceDefinitions.ConstantBuffer { Name = "CB3", BindPoint = 3, Size = 64 };
        raw.Variables.Add(new ResourceDefinitions.Variable { Name = "cb3", Class = VariableClass.Vector, Type = VariableType.Float, Rows = 1, Columns = 4, Elements = 4, Offset = 0 });
        rdef.Buffers.Add(raw);
        rdef.Resources.Add(new ResourceDefinitions.Resource { Name = "t5", Type = InputType.Texture, Dimension = ViewDimension.Texture2D, BindPoint = 5 });
        rdef.Resources.Add(new ResourceDefinitions.Resource { Name = "t6", Type = InputType.Structured, Dimension = ViewDimension.Buffer, BindPoint = 6 });
        rdef.Resources.Add(new ResourceDefinitions.Resource { Name = "s2", Type = InputType.Sampler, BindPoint = 2 });
        var own = new ParamBlob { Version = 0x0C0A75BA };
        own.Buffers.Add(new ParamBlob.BufferRecord { Name = "" });
        var known = new TestParameters().Build();
        Assert.IsFalse(InputBinder.AddMissing(own, known, rdef));
        Assert.AreEqual(1, own.Buffers.Count);
        Assert.AreEqual(0, own.Bindings.Count);
    }

    [TestMethod]
    public void MemberOfAnotherOffsetOrRegisterThrows()
    {
        var own = new ParamBlob { Version = 0x0C0A75BA };
        own.Buffers.Add(new ParamBlob.BufferRecord { Name = "" });
        var known = new TestParameters().Float("_Tint", 32, 4).Texture("_MainTex", 0, 0).Build();
        var moved = new ResourceDefinitions();
        var cb = new ResourceDefinitions.ConstantBuffer { Name = "Globals_", BindPoint = 0, Size = 64 };
        cb.Variables.Add(new ResourceDefinitions.Variable { Name = "_Tint", Class = VariableClass.Vector, Type = VariableType.Float, Rows = 1, Columns = 4, Offset = 48 });
        moved.Buffers.Add(cb);
        Assert.ThrowsExactly<InvalidOperationException>(() => InputBinder.AddMissing(own, known, moved));
        var texture = new ResourceDefinitions();
        texture.Resources.Add(new ResourceDefinitions.Resource { Name = "_MainTex", Type = InputType.Texture, Dimension = ViewDimension.Texture2D, BindPoint = 3 });
        Assert.ThrowsExactly<InvalidOperationException>(() => InputBinder.AddMissing(own, known, texture));
    }
}
