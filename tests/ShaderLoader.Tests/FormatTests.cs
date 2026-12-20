using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

[TestClass]
public class FormatTests
{
    [TestMethod]
    public void ParameterBlobsWriteBackAsRead()
    {
        int blobs = 0;
        foreach (var (name, shader) in Study.Unity)
        {
            var blob = new ShaderBlob(shader);
            foreach (var index in blob.PassPrograms().SelectMany(p => p.Uses).Select(u => u.ParamBlob).Distinct())
            {
                CollectionAssert.AreEqual(blob.ReadEntry(index), ParamBlob.Read(blob.ReadEntry(index)).Write(), $"{name} entry {index}");
                blobs++;
            }
        }
        Assert.IsTrue(blobs > 30);
    }

    [TestMethod]
    public void BothCompilersReportTheSameResources()
    {
        foreach (var fixture in Directory.GetFiles(AppContext.BaseDirectory, "*.ms.dxbc").Select(f => Path.GetFileName(f).Replace(".ms.dxbc", "")))
        {
            if (!File.Exists(Study.PathOf(fixture + ".wine.dxbc")))
                continue;
            var ms = ResourceDefinitions.Read(Study.Dxbc(fixture + ".ms"));
            var wine = ResourceDefinitions.Read(Study.Dxbc(fixture + ".wine"));
            CollectionAssert.AreEqual(Describe(ms), Describe(wine), fixture);
        }
    }

    // vkd3d lists a ByteAddressBuffer as a typed buffer (input type 2, dimension buffer); Microsoft's as input type 7.
    private static string[] Describe(ResourceDefinitions rdef) => rdef.Buffers
        .Select(b => $"{b.Name} b{b.BindPoint}: " + string.Join(" ", b.Variables.Select(v => $"{v.Name}@{v.Offset} {v.Class}/{v.Type} {v.Rows}x{v.Columns}[{v.Elements}]")))
        .Concat(rdef.Resources.Select(r => $"{r.Name} {(r.Type == InputType.ByteAddress ? InputType.Texture : r.Type)} dim {r.Dimension} @{r.BindPoint}")).OrderBy(s => s, StringComparer.Ordinal).ToArray();
}
