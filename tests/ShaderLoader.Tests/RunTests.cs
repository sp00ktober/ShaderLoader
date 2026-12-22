using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// The loader's run: building on several threads, the cache, and a shader that fails alone.
[TestClass]
public class RunTests
{
    private static readonly string[] Names = RunFixture.Shaders;

    private static EditSet Set(string id = "set") => RunFixture.Tint(id, Names);

    private static byte[][] Bytes(Dictionary<string, ShaderResult> results) => Names.Select(n => results[Study.Name(n)].Bundle).ToArray();

    private static string[] CacheFiles(RunFixture f) => Directory.Exists(f.Cache) ? Directory.GetFiles(f.Cache) : Array.Empty<string>();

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
        int pixelEntries = Names.Sum(name => new ShaderBlob(Study.Unity[name]).PassPrograms().Where(p => p.Stage == "ps").Select(p => p.Index).Distinct().Count());
        Assert.AreEqual(pixelEntries, compiler.Calls, "one compile per pixel program");
    }

    // ---- A failing shader

    [TestMethod]
    public void AFailingShaderLeavesTheOthers()
    {
        using var f = new RunFixture();
        var broken = new EditSet("broken", Study.Name("InputsVec")).Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_NoSuchInput", "float4(0, 0, 0, 0)"));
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
        var bad = new EditSet("bad", Study.Name("InputsVec")).Prelude("// MARKER").Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_Tint", "float4(1, 1, 1, 1)"));
        var results = f.Run(new[] { bad, RunFixture.Tint("good", "InputsBase") }, new FakeCompiler { FailOn = "MARKER" });
        Assert.IsTrue(results[Study.Name("InputsBase")].Ok);
        Assert.IsFalse(results[Study.Name("InputsVec")].Ok);
        StringAssert.Contains(results[Study.Name("InputsVec")].Error, "fake compile error");
    }

    [TestMethod]
    public void FailuresAreNotCached()
    {
        using var f = new RunFixture();
        var broken = new EditSet("broken", Study.Name("InputsVec")).Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_NoSuchInput", "float4(0, 0, 0, 0)"));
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
        using var run = new ShaderRun(new[] { Set() }, builder, compiler, f.Cache, 4);
        var second = run.Results().ToDictionary(r => r.Shader);
        Assert.IsTrue(second.Values.All(r => r.Cached));
        Assert.AreEqual(0, compiler.Calls);
        Assert.AreEqual(0, builder.Timings.Count, "no shader was read");
        Assert.AreEqual((Names.Length, 0, 0), (run.Cached, run.Built, run.Failed));
        for (int i = 0; i < Names.Length; i++)
            CollectionAssert.AreEqual(Bytes(first)[i], Bytes(second)[i]);
    }

    private static IEnumerable<string> Keys(RunFixture f, EditSet set, FakeCompiler compiler = null, byte[] template = null)
    {
        using var builder = new ShaderBuilder(f.Data, template ?? Study.Template);
        using var run = new ShaderRun(new[] { set }, builder, compiler ?? new FakeCompiler(), f.Cache, 1);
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
            ["template"] = Keys(f, Set(), template: Study.Template.Concat(new byte[] { 0 }).ToArray()).ToList(),
        };
        CollectionAssert.AreNotEqual(Keys(f, Closure(1)).ToList(), Keys(f, Closure(2)).ToList());
        foreach (var (part, keys) in others)
            Assert.IsFalse(keys.Intersect(baseKeys).Any(), part);
        File.SetLastWriteTimeUtc(f.DataFile, File.GetLastWriteTimeUtc(f.DataFile).AddMinutes(1));
        Assert.IsFalse(Keys(f, Set()).Intersect(baseKeys).Any(), "data file time");
        File.AppendAllText(f.DataFile, "x");
        Assert.IsFalse(Keys(f, Set()).Intersect(baseKeys).Any(), "data file size");
    }

    private static EditSet Closure(int amount) =>
        new EditSet("closure", Names.Select(Study.Name).ToArray()).Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_Tint", $"float4({amount}, 0, 0, 1)"));

    [TestMethod]
    public void AChangedKeyBuildsAgain()
    {
        using var f = new RunFixture();
        f.Run(new[] { Set() });
        var again = f.Run(new[] { Set() }, new FakeCompiler { Identity = "fake-2" });
        Assert.IsTrue(again.Values.All(r => r.Ok && !r.Cached));
    }

    [TestMethod]
    public void OnlyFilesUnusedForTwoWeeksAreDeleted()
    {
        using var f = new RunFixture();
        f.Run(new[] { Set() });
        var files = CacheFiles(f);
        string other = Path.Combine(f.Cache, new string('a', 32) + ".slc");
        string oldOther = Path.Combine(f.Cache, new string('b', 32) + ".slc");
        File.WriteAllText(other, "another instance's");
        File.WriteAllText(oldOther, "abandoned");
        File.SetLastWriteTimeUtc(oldOther, DateTime.UtcNow.AddDays(-15));
        File.WriteAllText(Path.Combine(f.Cache, "notes.txt"), "mine");
        File.SetLastWriteTimeUtc(Path.Combine(f.Cache, "notes.txt"), DateTime.UtcNow.AddDays(-30));
        f.Run(new[] { RunFixture.Tint("one", "InputsBase") }, new FakeCompiler { Identity = "fake-2" });
        Assert.IsTrue(files.All(File.Exists), "files of another set or version stay while they are young");
        Assert.IsTrue(File.Exists(other));
        Assert.IsFalse(File.Exists(oldOther));
        Assert.IsTrue(File.Exists(Path.Combine(f.Cache, "notes.txt")), "a file that is not the cache's stays");
    }

    [TestMethod]
    public void ReadingAFileKeepsItFromPruning()
    {
        using var f = new RunFixture();
        var set = RunFixture.Tint("one", "InputsBase");
        f.Run(new[] { set });
        string path = CacheFiles(f).Single();
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-20));
        Assert.IsTrue(f.Run(new[] { set }).Values.Single().Cached, "a file in the keep list survives the prune and is read");
        Assert.IsTrue(DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(1), "and is touched");
        var cache = new BuildCache(f.Cache);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-20));
        Assert.IsNotNull(cache.Read(Path.GetFileName(path)));
        Assert.AreEqual(0, cache.Prune(Array.Empty<string>(), ShaderRun.StaleAfter, DateTime.UtcNow));
    }

    [TestMethod]
    public void NoSetsPruneNothing()
    {
        using var f = new RunFixture();
        f.Run(new[] { Set() });
        foreach (string path in CacheFiles(f))
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-60));
        Assert.AreEqual(0, f.Run(Array.Empty<EditSet>()).Count);
        Assert.AreEqual(Names.Length, CacheFiles(f).Length);
    }

    [TestMethod]
    public void TheFileNameIsTheKeyAlone()
    {
        using var f = new RunFixture();
        f.Run(new[] { Set() });
        using var builder = RunFixture.Builder(f.Data);
        using var run = new ShaderRun(new[] { Set() }, builder, new FakeCompiler(), f.Cache, 1);
        var expected = run.Keys.Select(k => string.Concat(k.Key.AsSpan(0, 32), ".slc")).OrderBy(n => n).ToArray();
        CollectionAssert.AreEqual(expected, CacheFiles(f).Select(Path.GetFileName).OrderBy(n => n).ToArray());
        Assert.IsTrue(expected.All(n => n.Length == 36));
    }

    [TestMethod]
    public void TwoRunsOnOneCacheFolderAtOnce()
    {
        using var f = new RunFixture();
        var results = new[] { new Dictionary<string, ShaderResult>(), new Dictionary<string, ShaderResult>() };
        Parallel.For(0, 2, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            using var builder = RunFixture.Builder(f.Data);
            using var run = new ShaderRun(new[] { Set() }, builder, new FakeCompiler(), f.Cache, 3);
            results[i] = run.Results().ToDictionary(r => r.Shader);
        });
        Assert.IsTrue(results.All(r => r.Count == Names.Length && r.Values.All(x => x.Ok)));
        Assert.IsTrue(f.Run(new[] { Set() }).Values.All(r => r.Cached), "every file reads back");
    }

    [TestMethod]
    public void TwoInstancesWithDifferentModsKeepEachOthersFiles()
    {
        using var f = new RunFixture();
        f.Run(new[] { RunFixture.Tint("old", "InputsBase") });
        f.Run(new[] { RunFixture.Tint("new", "InputsBase") });
        Assert.AreEqual(2, CacheFiles(f).Length);
        Assert.IsTrue(f.Run(new[] { RunFixture.Tint("old", "InputsBase") }).Values.Single().Cached);
    }

    // ---- Dispose

    [TestMethod]
    public void DisposeAfterTheFirstResultStopsTheWritesAndLeavesNoBadFile()
    {
        using var f = new RunFixture();
        using (var builder = RunFixture.Builder(f.Data))
        {
            var run = new ShaderRun(new[] { Set() }, builder, new FakeCompiler(), f.Cache, 4);
            Assert.IsTrue(run.Results().First().Ok);
            Assert.IsTrue(Task.Run(run.Dispose).Wait(TimeSpan.FromSeconds(30)), "Dispose returns");
        }
        var sizes = CacheFiles(f).ToDictionary(p => p, p => new FileInfo(p).Length);
        Thread.Sleep(300);
        CollectionAssert.AreEquivalent(sizes, CacheFiles(f).ToDictionary(p => p, p => new FileInfo(p).Length), "no worker writes after Dispose");
        Assert.IsTrue(f.Run(new[] { Set() }).Values.All(r => r.Ok), "cached or rebuilt, never a partial file");
    }

    // ---- Unity version

    [TestMethod]
    public void AnotherUnityLineBuildsNothing()
    {
        using var f = new RunFixture();
        byte[] data = File.ReadAllBytes(f.DataFile);
        byte[] from = System.Text.Encoding.ASCII.GetBytes("2022.3.");
        int at = data.AsSpan().IndexOf(from);
        Assert.IsTrue(at >= 0, "the data file names its version");
        data[at + 3] = (byte)'1';
        File.WriteAllBytes(f.DataFile, data);
        var compiler = new FakeCompiler();
        using var builder = RunFixture.Builder(f.Data);
        using var run = new ShaderRun(new[] { Set() }, builder, compiler, f.Cache, 2);
        StringAssert.Contains(run.Blocked, "needs an update for Unity 2021.3");
        var results = run.Results().ToList();
        Assert.IsTrue(results.All(r => !r.Ok && r.Error == run.Blocked));
        Assert.AreEqual(Names.Length, results.Count);
        Assert.AreEqual(0, compiler.Calls);
        Assert.AreEqual(0, CacheFiles(f).Length);
    }

    [TestMethod]
    public void TheTemplatesOwnUnityLineIsNotBlocked()
    {
        using var f = new RunFixture();
        using var builder = RunFixture.Builder(f.Data);
        using var run = new ShaderRun(new[] { Set() }, builder, new FakeCompiler(), f.Cache, 1);
        Assert.IsNull(run.Blocked);
    }

    // ---- A set whose key throws

    private static IEnumerable<int> Throwing()
    {
        throw new InvalidOperationException("cannot enumerate");
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    [TestMethod]
    public void ASetWhoseKeyThrowsIsRefusedAndTheOthersBuild()
    {
        using var f = new RunFixture();
        var bad = Throwing();
        var broken = new EditSet("broken", Study.Name("InputsVec")).Edit(p => bad.Any(), p => { });
        var results = f.Run(new[] { RunFixture.Tint("good", "InputsBase", "InputsArr"), broken });
        Assert.IsTrue(results[Study.Name("InputsBase")].Ok);
        Assert.IsTrue(results[Study.Name("InputsArr")].Ok);
        var refused = results[Study.Name("InputsVec")];
        Assert.IsFalse(refused.Ok);
        StringAssert.Contains(refused.Error, "'broken'");
        Assert.AreEqual("broken", refused.SetId);
    }

    // ---- Frozen sets

    [TestMethod]
    public void ASetChangedAfterTheBuildStartedThrows()
    {
        using var f = new RunFixture();
        var set = Set();
        f.Run(new[] { set });
        Assert.ThrowsExactly<InvalidOperationException>(() => set.Edit(p => true, p => { }));
        Assert.ThrowsExactly<InvalidOperationException>(() => set.Tag("Queue", "Overlay"));
        Assert.ThrowsExactly<InvalidOperationException>(() => set.Prelude("// x"));
        Assert.ThrowsExactly<InvalidOperationException>(() => set.Input("float4", "_X"));
        Assert.ThrowsExactly<InvalidOperationException>(() => set.Texture("Texture2D<float4>", "_T"));
        Assert.ThrowsExactly<InvalidOperationException>(() => set.Variant(p => true, new[] { "KW" }, p => { }));
    }

    [TestMethod]
    public void TheRegistryFreezesItsSetsAtStart()
    {
        var registry = new EditRegistry();
        var set = new EditSet("one", "A");
        Assert.IsNull(registry.Add(set));
        set.Tag("Queue", "Geometry");
        registry.Start();
        Assert.ThrowsExactly<InvalidOperationException>(() => set.Tag("Queue", "Overlay"));
    }

    [TestMethod]
    public void ASetWithANullPartIsRefusedWhereItIsBuilt()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => _ = new EditSet(null, "A"));
        Assert.ThrowsExactly<ArgumentException>(() => _ = new EditSet("", "A"));
        Assert.ThrowsExactly<ArgumentNullException>(() => _ = new EditSet("x", null));
        Assert.ThrowsExactly<ArgumentNullException>(() => _ = new EditSet("x", "A", null));
        var set = new EditSet("x", "A");
        Assert.ThrowsExactly<ArgumentNullException>(() => set.Prelude(null));
        Assert.ThrowsExactly<ArgumentNullException>(() => set.Tag("Queue", null));
        Assert.ThrowsExactly<ArgumentNullException>(() => set.Tag(null, "x"));
        Assert.ThrowsExactly<ArgumentNullException>(() => set.Edit(p => true, null));
        Assert.ThrowsExactly<ArgumentNullException>(() => set.Edit(null, p => { }));
        Assert.ThrowsExactly<ArgumentException>(() => set.Variant(p => true, new string[] { null }, p => { }));
        Assert.ThrowsExactly<ArgumentException>(() => set.Tag("", "x"));
        Assert.ThrowsExactly<ArgumentNullException>(() => set.Input(null, "_X"));
        Assert.ThrowsExactly<ArgumentNullException>(() => set.Texture("Texture2D<float4>", null));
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
            case "empty": File.WriteAllBytes(path, Array.Empty<byte>()); break;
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
        var broken = new EditSet("broken", Study.Name("InputsVec")).Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_NoSuchInput", "float4(0, 0, 0, 0)"));
        using var builder = RunFixture.Builder(f.Data);
        using var run = new ShaderRun(new[] { RunFixture.Tint("good", "InputsBase"), broken }, builder, new FakeCompiler(), f.Cache, 2, dump);
        _ = run.Results().ToList();
        Assert.IsTrue(Directory.GetFiles(Path.Combine(dump, "ShaderLoader_Study_InputsBase"), "*.edited.hlsl").Length > 0);
        var vec = Path.Combine(dump, "ShaderLoader_Study_InputsVec");
        Assert.IsTrue(Directory.GetFiles(vec, "*.hlsl").Length > 0, "the decompile is there");
        StringAssert.Contains(File.ReadAllText(Path.Combine(vec, "edit-error.txt")), "_NoSuchInput");
    }

    // ---- Add

    [TestMethod]
    public void AddRefusesTheLaterSetAsAWholeWithoutThrowing()
    {
        var registry = new EditRegistry();
        Assert.IsNull(registry.Add(new EditSet("one", "A", "B")));
        string why = registry.Add(new EditSet("two", "C", "B"));
        StringAssert.Contains(why, "'one'");
        StringAssert.Contains(why, "'two'");
        StringAssert.Contains(why, "'B'");
        Assert.IsNull(registry.Add(new EditSet("three", "C")));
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
