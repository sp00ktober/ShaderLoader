using Microsoft.VisualStudio.TestTools.UnitTesting;
using VerifyMSTest;
using static VerifyMSTest.Verifier;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using ShaderLoader.Decompile;

namespace ShaderLoader.Tests;

// The decompiler's HLSL for programs of our own (Shaders/*.hlsl, compiled once under Wine to Dxbc/*.dxbc, see
// tools/compile.sh --source) against stored snapshots.
[TestClass]
[UsesVerify]
public partial class DecompileTests
{
    private static Task Check(string name, ParamsBlob parameters)
    {
        var dxbc = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Dxbc", name + ".dxbc"));
        var hlsl = new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(dxbc)), parameters.Build()).Write();
        return Verify(hlsl, "txt").UseParameters(name);
    }

    [TestMethod]
    public Task Branch() => Check("Branch", new ParamsBlob().Float("_Mode", 0).Float("_Day", 16, 1, 4).Float("_Night", 32, 1, 4));

    [TestMethod]
    public Task Texture() => Check("Texture", new ParamsBlob().Float("_Tint", 0, 1, 4).Float("_Bias", 16, 1, 4).Texture("_MainTex", 0, 0));

    [TestMethod]
    public Task Packed() => Check("Packed", new ParamsBlob().Float("_Gain", 0).Float("_Offset", 4).Float("_Power", 8));
}
