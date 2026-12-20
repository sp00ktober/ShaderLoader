using ShaderLoader.Edits;
using EditProgram = ShaderLoader.Edits.Program;

namespace ShaderLoader.Tests;

// What the cache key of an edit set covers: the values its edits capture, and the sets it cannot cover.
[TestClass]
public class CacheKeyTests
{
    private static byte[] Key(Action<EditProgram> edit) => new EditSet("k", "S").Edit(p => true, edit).Fingerprint();

    private static byte[] OfArray(string[] names) => Key(p => p.Zero(names));

    private static byte[] OfList(List<string> names) => Key(p => p.Zero(names.ToArray()));

    private static byte[] OfSequence(IEnumerable<string> names) => Key(p => p.Zero(names.ToArray()));

    private static byte[] OfNested(string name)
    {
        Func<string> inner = () => name;
        return Key(p => p.Zero(inner()));
    }

    private static byte[] OfDelegate(Func<string, string> map) => Key(p => p.Zero(map("a")));

    private static byte[] OfClosureInClosure(string name) => Key(p =>
    {
        Action later = () => p.Zero(name);
        later();
    });

    private static byte[] OfNumbers(float f, double d) => Key(p => p.Zero((f + d).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static void AssertDiffers(byte[] a, byte[] b) => CollectionAssert.AreNotEqual(a, b);

    [TestMethod]
    public void ArrayElementsAreInTheKey()
    {
        CollectionAssert.AreEqual(OfArray(new[] { "a", "b" }), OfArray(new[] { "a", "b" }));
        AssertDiffers(OfArray(new[] { "a", "b" }), OfArray(new[] { "a", "c" }));
        AssertDiffers(OfArray(new[] { "a" }), OfArray(new[] { "a", "b" }));
    }

    [TestMethod]
    public void NeighbouringNumbersAreTold()
    {
        float next = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(1f) + 1);
        double nextDouble = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(1.0) + 1);
        AssertDiffers(OfNumbers(1f, 1.0), OfNumbers(next, 1.0));
        AssertDiffers(OfNumbers(1f, 1.0), OfNumbers(1f, nextDouble));
        CollectionAssert.AreEqual(OfNumbers(1f, 1.0), OfNumbers(1f, 1.0));
    }

    [TestMethod]
    public void ListAndSequenceElementsAreInTheKey()
    {
        AssertDiffers(OfList(new List<string> { "a" }), OfList(new List<string> { "b" }));
        AssertDiffers(OfSequence(new[] { "a" }.Select(s => s)), OfSequence(new[] { "b" }.Select(s => s)));
    }

    [TestMethod]
    public void NestedClosureValuesAreInTheKey()
    {
        CollectionAssert.AreEqual(OfNested("a"), OfNested("a"));
        AssertDiffers(OfNested("a"), OfNested("b"));
        AssertDiffers(OfClosureInClosure("a"), OfClosureInClosure("b"));
    }

    [TestMethod]
    public void CapturedDelegateValuesAreInTheKey()
    {
        AssertDiffers(OfDelegate(Concat("x")), OfDelegate(Concat("y")));
        CollectionAssert.AreEqual(OfDelegate(Concat("x")), OfDelegate(Concat("x")));
    }

    private static Func<string, string> Concat(string suffix) => s => s + suffix;

    // The note a run gives about the set, or null when the set is cached.
    private static string NoteOf(EditSet set)
    {
        using var f = new RunFixture();
        return f.Run(new[] { set }).Values.Select(r => r.Warning).Single(w => w != null);
    }

    [TestMethod]
    public void AnUncoveredTypeIsNamedByItsField()
    {
        object holder = new Random(1);
        var note = NoteOf(new EditSet("k", Study.Name("InputsBase")).Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_Tint", holder == null ? "float4(0, 0, 0, 0)" : "float4(1, 0, 0, 1)")));
        StringAssert.Contains(note, "holder");
        StringAssert.Contains(note, "System.Random");
    }

    [TestMethod]
    public void AnUncoveredElementIsNamedWithItsIndex()
    {
        var items = new List<object> { "a", new Random(1) };
        var note = NoteOf(new EditSet("k", Study.Name("InputsBase")).Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_Tint", items.Count == 2 ? "float4(1, 0, 0, 1)" : "float4(0, 0, 0, 0)")));
        StringAssert.Contains(note, "items[1]");
    }

    [TestMethod]
    public void AnUncacheableSetIsBuiltEveryTimeAndNeverStored()
    {
        using var f = new RunFixture();
        object holder = new Random(1);
        EditSet Uncacheable() => new EditSet("odd", Study.Name("InputsBase"), Study.Name("InputsVec"))
            .Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_Tint", holder == null ? "float4(0, 0, 0, 0)" : "float4(1, 0, 0, 1)"));
        var first = f.Run(new[] { Uncacheable() });
        var second = f.Run(new[] { Uncacheable() });
        Assert.IsTrue(second.Values.All(r => r.Ok && !r.Cached));
        Assert.AreEqual(0, Directory.GetFiles(f.Cache).Length);
        var warned = first.Values.Where(r => r.Warning != null).ToList();
        Assert.AreEqual(1, warned.Count);
        StringAssert.Contains(warned[0].Warning, "set 'odd' is not cached");
        StringAssert.Contains(warned[0].Warning, "holder");
    }

    [TestMethod]
    public void ACoveredSetIsCached()
    {
        using var f = new RunFixture();
        var names = new[] { "float4(1, 0, 0, 1)" };
        EditSet Covered() => new EditSet("ok", Study.Name("InputsBase")).Edit(p => p.Is(Stage.Pixel), p => p.ReplaceInput("_Tint", names[0]));
        f.Run(new[] { Covered() });
        var second = f.Run(new[] { Covered() });
        Assert.IsTrue(second.Values.All(r => r.Cached && r.Warning == null));
    }
}
