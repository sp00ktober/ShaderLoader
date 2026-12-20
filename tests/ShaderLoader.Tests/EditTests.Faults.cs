using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using ShaderLoader.Decompile;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

public partial class EditTests
{
    [TestMethod]
    public void ForeignExceptionBecomesEditException()
    {
        var inner = new InvalidOperationException("sequence has no element");
        var error = Throws("Light", Light(), p => throw inner);
        Assert.AreSame(inner, error.InnerException);
        StringAssert.Contains(error.Message, "shader 'Test/Shader', pass 1 'FORWARD'");
        StringAssert.Contains(error.Message, "sequence has no element");
    }

    [TestMethod]
    public void ForeignExceptionInAVariantBecomesEditException()
    {
        var set = Set().Variant(p => true, new[] { "X" }, p => throw new InvalidOperationException("boom"));
        var error = Assert.ThrowsExactly<EditException>(() => set.Apply(new[] { Source("Light", Light()) }));
        StringAssert.Contains(error.Message, "shader 'Test/Shader'");
    }

    // Our own programs of the fixtures that are named by their compiler, as Source takes the older names.
    private static SourceProgram MsSource(string name)
    {
        byte[] dxbc = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Dxbc", name + ".ms.dxbc"));
        var program = new ShaderProgram { Index = 3, Pass = 1, PassName = "FORWARD", LightMode = "ForwardBase", Stage = "ps", Dxbc = dxbc, Keywords = new[] { "DIRECTIONAL" } };
        return new SourceProgram(program, new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(dxbc)), new ParamsBlob().Build()), "Test/Shader");
    }

    [TestMethod]
    [DataRow("Buffers")]
    [DataRow("Raw")]
    public void ZeroOfABufferThrows(string fixture)
    {
        string name = fixture == "Raw" ? "t1" : "t0";
        var error = Assert.ThrowsExactly<EditException>(() => Set().Edit(p => true, p => p.Zero(name)).Apply(new[] { MsSource(fixture) }));
        StringAssert.Contains(error.Message, $"Zero(\"{name}\")");
        StringAssert.Contains(error.Message, "never ask the hooks");
    }

    [TestMethod]
    public void ARawBufferProgramIsDecompiled()
    {
        StringAssert.Contains(MsSource("Raw").Code.Write(), "t1.Load4(");
    }
}
