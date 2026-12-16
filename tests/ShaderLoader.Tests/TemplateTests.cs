using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ShaderLoader.Tests;

[TestClass]
public class TemplateTests
{
    [TestMethod]
    public void TemplateBundleLoads()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var template = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle"));
            using var builder = new ShaderBuilder(dir.FullName, template);
            Assert.AreEqual(0, builder.Names().Count());
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
