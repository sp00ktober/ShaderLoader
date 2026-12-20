using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using ShaderLoader.Decompile;

namespace ShaderLoader.Tests;

// The decompiler's HLSL for programs of our own (Shaders/*.hlsl, compiled once under Wine to Dxbc/*.ms.dxbc, see
// tools/compile.sh --source --only ms) against stored snapshots.
[TestClass]
[UsesVerify]
public partial class DecompileTests
{
    private static Task Check(string name, TestParameters parameters)
    {
        var dxbc = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Dxbc", name + ".ms.dxbc"));
        var hlsl = new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(dxbc)), parameters.Build()).Write();
        return Verify(hlsl, "txt").UseParameters(name);
    }

    [TestMethod]
    public Task Branch() => Check("Branch", new TestParameters().Float("_Mode", 0).Float("_Day", 16, 4).Float("_Night", 32, 4));

    [TestMethod]
    public Task Texture() => Check("Texture", new TestParameters().Float("_Tint", 0, 4).Float("_Bias", 16, 4).Texture("_MainTex", 0, 0));

    [TestMethod]
    public Task Packed() => Check("Packed", new TestParameters().Float("_Gain", 0).Float("_Offset", 4).Float("_Power", 8));
}
