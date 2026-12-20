namespace ShaderLoader.Tests;

[TestClass]
public class TemplateTests
{
    [TestMethod]
    public void TemplateBundleLoads()
    {
        using var folder = new TempFolder("template");
        using var builder = new ShaderBuilder(folder.Path, Study.Template);
        Assert.AreEqual(0, builder.Names().Count());
    }
}
