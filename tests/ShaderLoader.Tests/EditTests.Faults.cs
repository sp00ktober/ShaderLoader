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

    [TestMethod]
    public void ZeroOfABufferThrows()
    {
        var error = Throws("Buffers", new ParamsBlob(), p => p.Zero("t0"));
        StringAssert.Contains(error.Message, "Zero(\"t0\")");
        StringAssert.Contains(error.Message, "never ask the hooks");
    }
}
