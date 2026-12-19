using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// EditSet.Tag sets a tag of every sub shader the way Unity stores it.
[TestClass]
public class TagTests
{
    private const string Shader = "InputsBase";

    private static byte[] Build(ShaderBuilder builder, string shader, EditSet set) =>
        builder.Build(Study.Name(shader), p => throw new InvalidOperationException("nothing is compiled"), set);

    private static string[] Tags(byte[] bundle, string shader) =>
        Study.Read(bundle, shader)["m_ParsedForm"]["m_SubShaders.Array"].Children
            .Select(s => string.Join(",", s["m_Tags"]["tags.Array"].Children.Select(t => t["first"].AsString + "=" + t["second"].AsString))).ToArray();

    // A builder over the shader of a bundle that ShaderBuilder wrote.
    private static ShaderBuilder Over(byte[] bundle, out string dir)
    {
        dir = Directory.CreateTempSubdirectory("tag").FullName;
        var manager = new AssetsManager();
        var b = manager.LoadBundleFile(new MemoryStream(bundle), "bundle", true);
        var info = b.file.BlockAndDirInfo.DirectoryInfos[0];
        b.file.DataReader.Position = info.Offset;
        File.WriteAllBytes(Path.Combine(dir, "built.assets"), b.file.DataReader.ReadBytes((int)info.DecompressedSize));
        manager.UnloadAll(true);
        return new ShaderBuilder(dir, File.ReadAllBytes(Study.File("shaderloader-template.bundle")));
    }

    [TestMethod]
    public void QueueIsStoredUpperCase()
    {
        using var builder = Study.Builder();
        var tags = Tags(Build(builder, Shader, new EditSet("t", Study.Name(Shader)).Tag("Queue", "Transparent-1")), Shader);
        CollectionAssert.AreEqual(new[] { "QUEUE=Transparent-1" }, tags);
    }

    [TestMethod]
    public void OtherTagsKeepTheirCaseAndStaySorted()
    {
        using var builder = Study.Builder();
        var set = new EditSet("t", Study.Name(Shader)).Tag("RenderType", "Transparent").Tag("IgnoreProjector", "True").Tag("Queue", "Overlay");
        CollectionAssert.AreEqual(new[] { "IGNOREPROJECTOR=True,QUEUE=Overlay,RenderType=Transparent" }, Tags(Build(builder, Shader, set), Shader));
    }

    [TestMethod]
    public void ATagTheShaderHasIsReplacedWhateverItsCase()
    {
        using var first = Study.Builder();
        var built = Build(first, Shader, new EditSet("t", Study.Name(Shader)).Tag("Queue", "Geometry").Tag("RenderType", "Opaque"));
        using var second = Over(built, out string dir);
        try
        {
            var again = Build(second, Shader, new EditSet("t", Study.Name(Shader)).Tag("queue", "Transparent").Tag("renderType", "Fade"));
            CollectionAssert.AreEqual(new[] { "QUEUE=Transparent,RenderType=Fade" }, Tags(again, Shader));
        }
        finally
        {
            second.Dispose();
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void EveryShaderOfTheSetGetsIt()
    {
        using var builder = Study.Builder();
        foreach (string shader in new[] { "InputsBase", "InputsVec" })
            CollectionAssert.AreEqual(new[] { "QUEUE=Overlay" }, Tags(Build(builder, shader, new EditSet("t", Study.Name(shader)).Tag("Queue", "Overlay")), shader));
    }

    [TestMethod]
    public void TheLastValueOfATagWins()
    {
        var set = new EditSet("t", "x").Tag("Queue", "A").Tag("queue", "B");
        CollectionAssert.AreEqual(new[] { ("queue", "B") }, set.Tags.ToArray());
    }
}
