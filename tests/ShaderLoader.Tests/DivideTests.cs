using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using ShaderLoader.Decompile;

namespace ShaderLoader.Tests;

// A division whose quotient and remainder both live, against the stored snapshot.
[TestClass]
[UsesVerify]
public partial class DivideTests
{
    [TestMethod]
    public Task QuotientAndRemainder()
    {
        var dxbc = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Dxbc", "Divide.ms.dxbc"));
        var hlsl = new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(dxbc)), new ParamsBlob().Build()).Write();
        return Verify(hlsl, "txt");
    }
}
