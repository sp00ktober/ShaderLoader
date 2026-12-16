using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// A program edited with added keywords becomes a new variant next to its source: its entry, a sub-program in every tier that
// lists the source, the keyword table and the stage's keyword state mask. Fixtures: the ForwardAdd DIRECTIONAL programs of
// AddBase with a screen-space shadow map read in the pixel program; Unity's own build with SHADOWS_SCREEN there is AddFull.
[TestClass]
public class VariantTests
{
    private static readonly string[] Added = { "SHADOWS_SCREEN" };

    private static bool IsAdd(SourceProgram p) => p.Program.LightMode == "FORWARDADD" && p.Program.Keywords.SequenceEqual(new[] { "DIRECTIONAL" });

    private static byte[] Build(string shader, string compiler, bool vertex)
    {
        IEnumerable<EditedProgram> Edits(IReadOnlyList<SourceProgram> programs) =>
            programs.Where(p => IsAdd(p) && (vertex || p.Program.Stage == "ps"))
                .Select(p => new EditedProgram(p.Program, p.Program.Stage == "ps" ? "AddShadowsPs" : "AddShadowsVs", Added));
        return Study.Build(shader, Edits, compiler);
    }

    // The slots with this keyword set are Unity's, with one new next to the source.
    private static void AssertListed(AssetsTools.NET.AssetTypeValueField built, AssetsTools.NET.AssetTypeValueField before, string stage)
    {
        var was = Study.Slots(before, stage, "FORWARDADD");
        var now = Study.Slots(built, stage, "FORWARDADD");
        int source = was.ToList().FindIndex(s => s.StartsWith("[DIRECTIONAL] "));
        CollectionAssert.AreEqual(was.Take(source + 1).ToArray(), now.Take(source + 1).ToArray());
        Assert.AreEqual(was[source], now[source + 1].Replace(" SHADOWS_SCREEN", ""), "the new slot is the source's with the keyword");
        StringAssert.StartsWith(now[source + 1], "[DIRECTIONAL SHADOWS_SCREEN] ");
        StringAssert.EndsWith(now[source + 1], "entry [DIRECTIONAL SHADOWS_SCREEN]");
        CollectionAssert.AreEqual(was.Skip(source + 1).ToArray(), now.Skip(source + 2).ToArray());
    }

    [TestMethod]
    [DataRow("ms")]
    [DataRow("wine")]
    public void PixelVariantIsListedNextToItsSource(string compiler)
    {
        var before = Study.Unity("AddBase");
        var built = Study.Read(Build("AddBase", compiler, false), "AddBase");
        AssertListed(built, before, "ps");
        CollectionAssert.AreEqual(Study.Slots(before, "vs", "FORWARDADD"), Study.Slots(built, "vs", "FORWARDADD"));
        CollectionAssert.AreEqual(Study.Slots(before, "ps", "FORWARDBASE"), Study.Slots(built, "ps", "FORWARDBASE"));
    }

    [TestMethod]
    public void VariantIsListedLikeUnitys()
    {
        var unity = Study.Unity("AddFull");
        var built = Study.Read(Build("AddBase", "ms", false), "AddBase");
        string listed = Study.Slots(built, "ps", "FORWARDADD").Single(s => s.StartsWith("[DIRECTIONAL SHADOWS_SCREEN] "));
        Assert.AreEqual(listed.Substring(0, listed.IndexOf(" req")), Study.Slots(unity, "ps", "FORWARDADD").Single(s => s.StartsWith("[DIRECTIONAL SHADOWS_SCREEN] ")).Substring(0, listed.IndexOf(" req")));
        Assert.AreEqual("SHADOWS_SCREEN", Study.KeywordNames(built)[11]);
        Assert.AreEqual("SHADOWS_SCREEN", Study.KeywordNames(unity)[11]);
    }

    [TestMethod]
    public void KeywordMaskGainsTheKeywordInTheStageOnly()
    {
        var before = Study.Unity("AddBase");
        var built = Study.Read(Build("AddBase", "ms", false), "AddBase");
        CollectionAssert.AreEqual(Study.Mask(before, "vs", "FORWARDADD"), Study.Mask(built, "vs", "FORWARDADD"));
        CollectionAssert.AreEqual(Study.Mask(before, "ps", "FORWARDADD").Append("SHADOWS_SCREEN").OrderBy(n => Array.IndexOf(Study.KeywordNames(before), n)).ToArray(),
            Study.Mask(built, "ps", "FORWARDADD"));
        CollectionAssert.AreEqual(Study.Mask(before, "ps", "FORWARDBASE"), Study.Mask(built, "ps", "FORWARDBASE"));
    }

    [TestMethod]
    public void VertexVariantIsListedToo()
    {
        var before = Study.Unity("AddBase");
        var built = Study.Read(Build("AddBase", "ms", true), "AddBase");
        AssertListed(built, before, "vs");
        AssertListed(built, before, "ps");
        CollectionAssert.Contains(Study.Mask(built, "vs", "FORWARDADD"), "SHADOWS_SCREEN");
    }

    [TestMethod]
    public void KeywordMissingFromTheShaderIsAppended()
    {
        var before = Study.Unity("AddOnlyBase");
        var built = Study.Read(Build("AddOnlyBase", "ms", false), "AddOnlyBase");
        CollectionAssert.AreEqual(Study.KeywordNames(before).Append("SHADOWS_SCREEN").ToArray(), Study.KeywordNames(built));
        Assert.AreEqual(Study.KeywordNames(built).Length, built["m_ParsedForm"]["m_KeywordFlags.Array"].AsByteArray.Length);
        Assert.IsTrue(Study.Slots(built, "ps", "FORWARDADD").Any(s => s.StartsWith("[DIRECTIONAL SHADOWS_SCREEN] ")));
    }

    [TestMethod]
    public void TwoVariantsOfOneProgramAreBothListed()
    {
        var built = Study.Read(Study.Build("AddBase", programs => programs.Where(p => IsAdd(p) && p.Program.Stage == "ps").SelectMany(p => new[]
        {
            new EditedProgram(p.Program, "AddShadowsPs", "SHADOWS_SCREEN"),
            new EditedProgram(p.Program, "AddShadowsPs", "SHADOWS_SOFT"),
        }), "ms"), "AddBase");
        var slots = Study.Slots(built, "ps", "FORWARDADD").Select(s => s.Substring(0, s.IndexOf(" req"))).ToList();
        int source = slots.IndexOf("[DIRECTIONAL]");
        CollectionAssert.AreEqual(new[] { "[DIRECTIONAL]", "[DIRECTIONAL SHADOWS_SOFT]", "[DIRECTIONAL SHADOWS_SCREEN]" }, slots.Skip(source).Take(3).ToArray());
        Assert.AreEqual(Study.Slots(Study.Unity("AddBase"), "ps", "FORWARDADD").Length + 2, slots.Count);
    }

    [TestMethod]
    public void VariantThatExistsAlreadyThrows()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => Study.Build("AddFull", programs => programs.Where(p => IsAdd(p) && p.Program.Stage == "ps")
            .Select(p => new EditedProgram(p.Program, "AddShadowsPs", "SHADOWS_SCREEN")), "ms"));
        Assert.ThrowsExactly<InvalidOperationException>(() => Study.Build("AddBase", programs => programs.Where(p => IsAdd(p) && p.Program.Stage == "ps")
            .Select(p => new EditedProgram(p.Program, "AddShadowsPs", "DIRECTIONAL")), "ms"));
    }
}
