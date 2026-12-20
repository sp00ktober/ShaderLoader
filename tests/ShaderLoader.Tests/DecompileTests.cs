namespace ShaderLoader.Tests;

// The decompiler's HLSL for programs of our own (Shaders/*.hlsl, compiled once under Wine to Dxbc/*.ms.dxbc, see
// tools/compile.sh --source --only ms) against stored snapshots.
[TestClass]
[UsesVerify]
public partial class DecompileTests
{
    private static Task Check(string name, TestParameters parameters)
    {
        return Verify(TestPrograms.Decompiler(name, parameters).Write(), "txt").UseParameters(name);
    }

    [TestMethod]
    public Task Branch() => Check("Branch", TestPrograms.Branch());

    [TestMethod]
    public Task Texture() => Check("Texture", TestPrograms.TintedTexture());

    [TestMethod]
    public Task Packed() => Check("Packed", new TestParameters().Float("_Gain", 0).Float("_Offset", 4).Float("_Power", 8));

    // The quotient overwrites the dividend, which the remainder still needs.
    [TestMethod]
    public Task Divide() => Check("Divide", new TestParameters());
}
