using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// The loader's run: building on several threads, the cache, and a shader that fails alone.
[TestClass]
public class RunTests
{
    private static readonly string[] Names = RunFixture.Shaders;

    private static EditSet Set(string id = "set") => RunFixture.Tint(id, Names);

    private static byte[][] Bytes(Dictionary<string, ShaderResult> results) => Names.Select(n => results[Study.Name(n)].Bundle).ToArray();

    private static string[] CacheFiles(RunFixture f) => Directory.Exists(f.Cache) ? Directory.GetFiles(f.Cache) : new string[0];

    // ---- Threads

    [TestMethod]
    public void OneAndEightThreadsGiveTheSameBytes()
    {
        using var one = new RunFixture();
        using var eight = new RunFixture();
        var a = one.Run(new[] { Set() }, threads: 1);
        var b = eight.Run(new[] { Set() }, threads: 8);
        Assert.IsTrue(a.Values.All(r => r.Ok), string.Join("; ", a.Values.Where(r => !r.Ok).Select(r => r.Shader + ": " + r.Error)));
        Assert.AreEqual(Names.Length, b.Count);
        for (int i = 0; i < Names.Length; i++)
            CollectionAssert.AreEqual(Bytes(a)[i], Bytes(b)[i], Names[i]);
    }

    [TestMethod]
    public void EachShaderOfASetIsBuiltOnce()
    {
        using var f = new RunFixture();
        var compiler = new FakeCompiler();
        var results = f.Run(new[] { Set() }, compiler, threads: 4);
        Assert.AreEqual(Names.Length, results.Count);
        Assert.IsTrue(results.Values.All(r => r.SetId == "set" && !r.Cached));
    }

    // ---- A failing shader

    [TestMethod]
    public void AFailingShaderLeavesTheOthers()
    {
        using var f = new RunFixture();
        var broken = new EditSet("broken", Study.Name("InputsVec")).Edit(p => p.Is(Stage.Pixel), p => p.Read("_NoSuchInput", "float4(0, 0, 0, 0)"));
        var good = RunFixture.Tint("good", "InputsBase", "InputsArr");
        var unknown = new EditSet("unknown", "No/Such/Shader").Edit(p => true, p => { });
        var results = f.Run(new[] { good, broken, unknown }, threads: 3);
        Assert.IsTrue(results[Study.Name("InputsBase")].Ok);
        Assert.IsTrue(results[Study.Name("InputsArr")].Ok);
        Assert.IsFalse(results[Study.Name("InputsVec")].Ok);
        StringAssert.Contains(results[Study.Name("InputsVec")].Error, "_NoSuchInput");
        Assert.AreEqual("broken", results[Study.Name("InputsVec")].SetId);
        Assert.IsFalse(results["No/Such/Shader"].Ok);
        StringAssert.Contains(results["No/Such/Shader"].Error, "No/Such/Shader");
    }

    [TestMethod]
    public void ACompileErrorFailsOnlyItsShader()
    {
        using var f = new RunFixture();
        var bad = new EditSet("bad", Study.Name("InputsVec")).Prelude("// MARKER").Edit(p => p.Is(Stage.Pixel), p => p.Read("_Tint", "float4(1, 1, 1, 1)"));
        var results = f.Run(new[] { bad, RunFixture.Tint("good", "InputsBase") }, new FakeCompiler { FailOn = "MARKER" });
        Assert.IsTrue(results[Study.Name("InputsBase")].Ok);
        Assert.IsFalse(results[Study.Name("InputsVec")].Ok);
        StringAssert.Contains(results[Study.Name("InputsVec")].Error, "fake compile error");
    }

    [TestMethod]
    public void FailuresAreNotCached()
    {
        using var f = new RunFixture();
        var broken = new EditSet("broken", Study.Name("InputsVec")).Edit(p => p.Is(Stage.Pixel), p => p.Read("_NoSuchInput", "float4(0, 0, 0, 0)"));
        f.Run(new[] { broken, RunFixture.Tint("good", "InputsBase") });
        Assert.AreEqual(1, CacheFiles(f).Length);
        Assert.IsFalse(f.Run(new[] { broken }).Values.Single().Ok);
    }

    // ---- The cache

    [TestMethod]
    public void ASecondRunTakesAllFromTheCacheWithoutReadingTheGame()
    {
        using var f = new RunFixture();
        var first = f.Run(new[] { Set() });
        Assert.AreEqual(Names.Length, CacheFiles(f).Length);
        var compiler = new FakeCompiler();
        using var builder = RunFixture.Builder(f.Data);
        using var run = new ShaderRun(new[] { Set() }, builder, compiler, f.Cache, 4, "1");
        var second = run.Results().ToDictionary(r => r.Shader);
        Assert.IsTrue(second.Values.All(r => r.Cached));
        Assert.AreEqual(0, compiler.Calls);
        Assert.AreEqual(0, builder.Timings.Count, "no shader was read");
        Assert.AreEqual((Names.Length, 0, 0), (run.Cached, run.Built, run.Failed));
        for (int i = 0; i < Names.Length; i++)
            CollectionAssert.AreEqual(Bytes(first)[i], Bytes(second)[i]);
    }

    private static IEnumerable<string> Keys(RunFixture f, EditSet set, FakeCompiler compiler = null, string version = "1", byte[] template = null)
    {
        using var builder = new ShaderBuilder(f.Data, template ?? System.IO.File.ReadAllBytes(Study.File("shaderloader-template.bundle")));
        using var run = new ShaderRun(new[] { set }, builder, compiler ?? new FakeCompiler(), f.Cache, 1, version);
        return run.Keys.Select(k => k.Key).ToList();
    }

    [TestMethod]
    public void EveryPartOfTheKeyChangesIt()
    {
        using var f = new RunFixture();
        var baseKeys = Keys(f, Set()).ToList();
        CollectionAssert.AreEqual(baseKeys, Keys(f, Set()).ToList(), "same input, same key");
        Assert.AreEqual(Names.Length, baseKeys.Distinct().Count(), "a key per shader");
        var others = new Dictionary<string, List<string>>
        {
            ["set id"] = Keys(f, Set("other")).ToList(),
            ["prelude"] = Keys(f, Set().Prelude("// x")).ToList(),
            ["input"] = Keys(f, Set().Input("float4", "_X")).ToList(),
            ["texture"] = Keys(f, Set().Texture("Texture2D<float4>", "_T")).ToList(),
            ["tag"] = Keys(f, Set().Tag("Queue", "Overlay")).ToList(),
            ["variant"] = Keys(f, Set().Variant(p => true, new[] { "KW" }, p => { })).ToList(),
            ["compiler"] = Keys(f, Set(), new FakeCompiler { Identity = "fake-2" }).ToList(),
            ["loader version"] = Keys(f, Set(), version: "2").ToList(),
            ["template"] = Keys(f, Set(), template: System.IO.File.ReadAllBytes(Study.File("shaderloader-template.bundle")).Concat(new byte[] { 0 }).ToArray()).ToList(),
            ["closure value"] = Keys(f, Closure(1)).ToList(),
        };
        CollectionAssert.AreNotEqual(Keys(f, Closure(1)).ToList(), Keys(f, Closure(2)).ToList());
        foreach (var (part, keys) in others)
        {
            if (part == "closure value")
                continue;
            Assert.IsFalse(keys.Intersect(baseKeys).Any(), part);
        }
        File.SetLastWriteTimeUtc(f.DataFile, File.GetLastWriteTimeUtc(f.DataFile).AddMinutes(1));
        Assert.IsFalse(Keys(f, Set()).Intersect(baseKeys).Any(), "data file time");
        File.AppendAllText(f.DataFile, "x");
        Assert.IsFalse(Keys(f, Set()).Intersect(baseKeys).Any(), "data file size");
    }

    private static EditSet Closure(int amount) =>
        new EditSet("closure", Names.Select(Study.Name).ToArray()).Edit(p => p.Is(Stage.Pixel), p => p.Read("_Tint", $"float4({amount}, 0, 0, 1)"));

    [TestMethod]
    public void AChangedKeyBuildsAgain()
    {
        using var f = new RunFixture();
        f.Run(new[] { Set() });
        var again = f.Run(new[] { Set() }, new FakeCompiler { Identity = "fake-2" });
        Assert.IsTrue(again.Values.All(r => r.Ok && !r.Cached));
    }

    [TestMethod]
    public void AStaleFileIsDeleted()
    {
        using var f = new RunFixture();
        f.Run(new[] { Set() });
        var stale = CacheFiles(f);
        f.Run(new[] { Set() }, new FakeCompiler { Identity = "fake-2" });
        var now = CacheFiles(f);
        Assert.AreEqual(Names.Length, now.Length);
        Assert.IsFalse(now.Intersect(stale).Any());
        File.WriteAllText(Path.Combine(f.Cache, "notes.txt"), "mine");
        f.Run(new[] { RunFixture.Tint("one", "InputsBase") }, new FakeCompiler { Identity = "fake-2" });
        Assert.AreEqual(2, CacheFiles(f).Length, "the shaders nobody asks for are gone, a file that is not the cache's stays");
        Assert.IsTrue(File.Exists(Path.Combine(f.Cache, "notes.txt")));
    }

    [TestMethod]
    [DataRow("truncated")]
    [DataRow("flipped")]
    [DataRow("empty")]
    [DataRow("garbage")]
    [DataRow("longer")]
    public void ADamagedFileIsRebuilt(string damage)
    {
        using var f = new RunFixture();
        var set = RunFixture.Tint("one", "InputsBase");
        var first = f.Run(new[] { set }).Values.Single();
        string path = CacheFiles(f).Single();
        byte[] file = File.ReadAllBytes(path);
        switch (damage)
        {
            case "truncated": File.WriteAllBytes(path, file.Take(file.Length - 10).ToArray()); break;
            case "flipped": file[file.Length - 5] ^= 1; File.WriteAllBytes(path, file); break;
            case "empty": File.WriteAllBytes(path, new byte[0]); break;
            case "garbage": File.WriteAllBytes(path, Enumerable.Repeat((byte)7, file.Length).ToArray()); break;
            default: File.WriteAllBytes(path, file.Concat(new byte[] { 1 }).ToArray()); break;
        }
        var second = f.Run(new[] { set }).Values.Single();
        Assert.IsTrue(second.Ok);
        Assert.IsFalse(second.Cached, "a damaged file is not trusted");
        CollectionAssert.AreEqual(first.Bundle, second.Bundle);
        Assert.IsTrue(f.Run(new[] { set }).Values.Single().Cached, "and it was written again");
    }

    [TestMethod]
    public void AnUnwritableCacheOnlyWarns()
    {
        using var f = new RunFixture();
        File.WriteAllText(f.Cache, "a file where the folder should be");
        var result = f.Run(new[] { RunFixture.Tint("one", "InputsBase") }).Values.Single();
        Assert.IsTrue(result.Ok);
        Assert.IsNotNull(result.Warning);
    }

    // ---- Dump

    [TestMethod]
    public void DumpWritesTheDecompileAndTheEditedHlslAlsoForAFailingSet()
    {
        using var f = new RunFixture();
        string dump = Path.Combine(Path.GetDirectoryName(f.Cache), "dump");
        var broken = new EditSet("broken", Study.Name("InputsVec")).Edit(p => p.Is(Stage.Pixel), p => p.Read("_NoSuchInput", "float4(0, 0, 0, 0)"));
        using var builder = RunFixture.Builder(f.Data);
        using var run = new ShaderRun(new[] { RunFixture.Tint("good", "InputsBase"), broken }, builder, new FakeCompiler(), f.Cache, 2, "1", dump);
        run.Results().ToList();
        Assert.IsTrue(Directory.GetFiles(Path.Combine(dump, "ShaderLoader_Study_InputsBase"), "*.edited.hlsl").Length > 0);
        var vec = Path.Combine(dump, "ShaderLoader_Study_InputsVec");
        Assert.IsTrue(Directory.GetFiles(vec, "*.hlsl").Length > 0, "the decompile is there");
        StringAssert.Contains(File.ReadAllText(Path.Combine(vec, "edit-error.txt")), "_NoSuchInput");
    }

    // ---- Add

    [TestMethod]
    public void AddRefusesAShaderAnotherSetNames()
    {
        var registry = new EditRegistry();
        registry.Add(new EditSet("one", "A", "B"));
        var e = Assert.ThrowsExactly<InvalidOperationException>(() => registry.Add(new EditSet("two", "C", "B")));
        StringAssert.Contains(e.Message, "'one'");
        StringAssert.Contains(e.Message, "'B'");
        registry.Add(new EditSet("three", "C"));
        Assert.AreEqual(2, registry.Start().Count, "the refused set left nothing behind, not even its other shader");
    }

    [TestMethod]
    public void AddRefusesAfterTheBuildStarted()
    {
        var registry = new EditRegistry();
        registry.Add(new EditSet("one", "A"));
        registry.Start();
        Assert.ThrowsExactly<InvalidOperationException>(() => registry.Add(new EditSet("late", "Z")));
    }
}
