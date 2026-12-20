using AssetsTools.NET;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

[TestClass]
public class ProgramTests
{
    private static ShaderProgram Add(AssetTypeValueField shader, params string[] keywords) =>
        new ShaderBlob(shader).PassPrograms().Single(p => p.Stage == "ps" && p.LightMode == "FORWARDADD" && p.Keywords.OrderBy(k => k).SequenceEqual(keywords.OrderBy(k => k)));

    [TestMethod]
    public void ProgramsOfOneEntryAreOnePerPass()
    {
        var shader = Study.Unity["AddBase"];
        var blob = new ShaderBlob(shader);
        var shared = blob.PassPrograms().GroupBy(p => p.Index).First(g => g.Count() > 1).ToList();
        CollectionAssert.AreEquivalent(new[] { "FORWARDBASE", "FORWARDADD" }, shared.Select(p => p.LightMode).Distinct().ToArray());
        Assert.AreEqual(blob.PassPrograms().Select(p => p.Index).Distinct().Count(), blob.Programs().Count);
    }

    [TestMethod]
    public void EditedProgramOfASharedEntryChangesItsPassOnly()
    {
        var before = Study.Unity["AddBase"];
        var built = Study.ShadersOf(Study.Build("AddBase", programs => Study.AddPassPrograms(programs, "ps").Select(p => new EditedProgram(p.Program, "AddShadowsPs")), "ms"))["AddBase"];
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
        Assert.IsTrue(Layout.Of(built, addNow).Any(l => l.StartsWith("texture _ShadowMapTexture @1 sampler -1 ms False dim 2", StringComparison.Ordinal)));
        Assert.IsFalse(Layout.Of(built, baseNow).Any(l => l.Contains("_ShadowMapTexture")));
    }

    [TestMethod]
    public void VariantGetsItsInputs()
    {
        var built = Study.ShadersOf(Study.Build("AddBase", programs => Study.AddPassPrograms(programs, "ps").Select(p => new EditedProgram(p.Program, "AddShadowsPs", "SHADOWS_SCREEN")), "wine"))["AddBase"];
        var source = Add(built, "DIRECTIONAL");
        var variant = Add(built, "DIRECTIONAL", "SHADOWS_SCREEN");
        CollectionAssert.AreEqual(Study.Dxbc("AddShadowsPs.wine"), variant.Dxbc);
        Assert.AreNotEqual(source.ParamBlob, variant.ParamBlob);
        Assert.IsTrue(Layout.Of(built, variant).Any(l => l.StartsWith("texture _ShadowMapTexture @1 sampler -1 ms False dim 2", StringComparison.Ordinal)));
        Assert.IsFalse(Layout.Of(built, source).Any(l => l.Contains("_ShadowMapTexture")));
        CollectionAssert.AreEqual(Layout.Of(built, source).Where(l => !l.Contains("_ShadowMapTexture")).ToArray(),
            Layout.Of(built, variant).Where(l => !l.Contains("_ShadowMapTexture")).ToArray());
    }
}
