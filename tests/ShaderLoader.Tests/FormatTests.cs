using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

[TestClass]
public class FormatTests
{
    [TestMethod]
    public void ParameterBlobsWriteBackAsRead()
    {
        int blobs = 0;
        foreach (var name in Study.Shaders())
        {
            var shader = Study.Unity(name);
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
            if (!File.Exists(Study.File(fixture + ".wine.dxbc")))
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

[TestClass]
public class ProgramTests
{
    private static ShaderProgram Add(AssetsTools.NET.AssetTypeValueField shader, params string[] keywords) =>
        new ShaderBlob(shader).PassPrograms().Single(p => p.Stage == "ps" && p.LightMode == "FORWARDADD" && p.Keywords.OrderBy(k => k).SequenceEqual(keywords.OrderBy(k => k)));

    [TestMethod]
    public void ProgramsOfOneEntryAreOnePerPass()
    {
        var shader = Study.Unity("AddBase");
        var blob = new ShaderBlob(shader);
        var shared = blob.PassPrograms().GroupBy(p => p.Index).First(g => g.Count() > 1).ToList();
        CollectionAssert.AreEquivalent(new[] { "FORWARDBASE", "FORWARDADD" }, shared.Select(p => p.LightMode).Distinct().ToArray());
        Assert.AreEqual(blob.PassPrograms().Select(p => p.Index).Distinct().Count(), blob.Programs().Count);
    }

    [TestMethod]
    public void EditedProgramOfASharedEntryChangesItsPassOnly()
    {
        var before = Study.Unity("AddBase");
        var built = Study.Read(Study.Build("AddBase", programs => programs.Where(p => p.Program.Stage == "ps" && p.Program.LightMode == "FORWARDADD"
                && p.Program.Keywords.SequenceEqual(new[] { "DIRECTIONAL" })).Select(p => new EditedProgram(p.Program, "AddShadowsPs")), "ms"), "AddBase");
        var was = new ShaderBlob(before).PassPrograms().Where(p => p.Stage == "ps" && p.Keywords.SequenceEqual(new[] { "DIRECTIONAL" })).ToList();
        var now = new ShaderBlob(built).PassPrograms().Where(p => p.Stage == "ps" && p.Keywords.SequenceEqual(new[] { "DIRECTIONAL" })).ToList();
        var baseWas = was.Single(p => p.LightMode == "FORWARDBASE");
        var baseNow = now.Single(p => p.LightMode == "FORWARDBASE");
        var addWas = was.Single(p => p.LightMode == "FORWARDADD");
        var addNow = now.Single(p => p.LightMode == "FORWARDADD");
        Assert.AreEqual(baseWas.Index, addWas.Index);
        Assert.AreNotEqual(baseNow.Index, addNow.Index);
        CollectionAssert.AreEqual(baseWas.Dxbc, baseNow.Dxbc);
        CollectionAssert.AreEqual(Study.Dxbc("AddShadowsPs.ms"), addNow.Dxbc);
        CollectionAssert.AreEqual(Layout.Of(before, baseWas), Layout.Of(built, baseNow));
        Assert.IsTrue(Layout.Of(built, addNow).Any(l => l.StartsWith("texture _ShadowMapTexture @1 sampler -1 ms False dim 2")));
        Assert.IsFalse(Layout.Of(built, baseNow).Any(l => l.Contains("_ShadowMapTexture")));
    }

    [TestMethod]
    public void VariantGetsItsInputs()
    {
        var built = Study.Read(Study.Build("AddBase", programs => programs.Where(p => p.Program.Stage == "ps" && p.Program.LightMode == "FORWARDADD"
                && p.Program.Keywords.SequenceEqual(new[] { "DIRECTIONAL" })).Select(p => new EditedProgram(p.Program, "AddShadowsPs", "SHADOWS_SCREEN")), "wine"), "AddBase");
        var source = Add(built, "DIRECTIONAL");
        var variant = Add(built, "DIRECTIONAL", "SHADOWS_SCREEN");
        CollectionAssert.AreEqual(Study.Dxbc("AddShadowsPs.wine"), variant.Dxbc);
        Assert.AreNotEqual(source.ParamBlob, variant.ParamBlob);
        Assert.IsTrue(Layout.Of(built, variant).Any(l => l.StartsWith("texture _ShadowMapTexture @1 sampler -1 ms False dim 2")));
        Assert.IsFalse(Layout.Of(built, source).Any(l => l.Contains("_ShadowMapTexture")));
        CollectionAssert.AreEqual(Layout.Of(built, source).Where(l => !l.Contains("_ShadowMapTexture")).ToArray(),
            Layout.Of(built, variant).Where(l => !l.Contains("_ShadowMapTexture")).ToArray());
    }
}
