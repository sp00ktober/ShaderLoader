using Microsoft.VisualStudio.TestTools.UnitTesting;
using VerifyMSTest;
using static VerifyMSTest.Verifier;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using ShaderLoader.Decompile;
using ShaderLoader.Edits;
using EditProgram = ShaderLoader.Edits.Program;

namespace ShaderLoader.Tests;

// The edit API on programs of our own (Shaders/*.hlsl, compiled once to Dxbc/*.dxbc): what the queries find, what the
// replacements print (snapshots), and each error.
[TestClass]
[UsesVerify]
public partial class EditTests
{
    private static ParamsBlob Light() => new ParamsBlob().Float("_LightDir", 0, 1, 4).Float("_LightColor", 16, 1, 4).Float("_Other", 32, 1, 4).Float("_Gain", 48);

    private static ParamsBlob Split() => new ParamsBlob().Float("_Scale", 0, 1, 4).Float("_Offset", 16, 1, 4);

    private static ParamsBlob Branch() => new ParamsBlob().Float("_Mode", 0).Float("_Day", 16, 1, 4).Float("_Night", 32, 1, 4);

    private static ParamsBlob Mixed() => new ParamsBlob().Float("_K", 0, 1, 4);

    private static ParamsBlob Shared() => new ParamsBlob().Float("_K", 0, 1, 4);

    private static ParamsBlob Suns() => new ParamsBlob().Float("_SunDir", 0, 1, 4).Float("_SunColor", 16, 1, 4).Float("_Sky", 32, 1, 4).Float("_Use", 48);

    private static SourceProgram Source(string name, ParamsBlob blob, string[] keywords = null)
    {
        byte[] dxbc = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Dxbc", name + ".dxbc"));
        var program = new ShaderProgram
        {
            Index = 3, Pass = 1, PassName = "FORWARD", LightMode = "ForwardBase", Stage = "ps", Dxbc = dxbc,
            Keywords = keywords ?? new[] { "DIRECTIONAL" },
        };
        return new SourceProgram(program, new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(dxbc)), blob.Build()), "Test/Shader");
    }

    private static EditSet Set() => new EditSet("test.mod", "Test/Shader");

    // The HLSL of the one program with the edit applied.
    private static string Edited(string name, ParamsBlob blob, Action<EditProgram> edit) =>
        Set().Edit(p => true, edit).Apply(new[] { Source(name, blob) }).Single().Hlsl;

    private static EditException Throws(string name, ParamsBlob blob, Action<EditProgram> edit) =>
        Assert.ThrowsExactly<EditException>(() => Edited(name, blob, edit));

    private static Task Snapshot(string hlsl) => Verify(hlsl, "txt");

    // ---- A program without edits

    [TestMethod]
    public void Unedited()
    {
        var source = Source("Light", Light());
        Assert.AreEqual(source.Code.Write(), Edited("Light", Light(), p => { }));
    }

    // ---- Queries

    [TestMethod]
    public void Dots()
    {
        Edited("Light", Light(), p =>
        {
            var dots = p.Dots("_LightDir").Exactly(3);
            Assert.AreEqual(2, dots.Count(d => d.Other.IsInterpolant));
            Assert.AreEqual(1, dots.Count(d => d.Sign < 0));
            Assert.AreEqual(0, p.Dots("_Gain").Count);
            var negated = dots.Single(d => d.Sign < 0);
            CollectionAssert.AreEqual(new[] { "TEXCOORD1" }, negated.Other.Leaves.ToArray());
            Assert.AreEqual(3, negated.Other.Count);
            var fixedDot = dots.Single(d => !d.Other.IsInterpolant);
            CollectionAssert.AreEqual(new[] { "_Other" }, fixedDot.Other.Leaves.ToArray());
            CollectionAssert.AreEqual(new[] { "TEXCOORD0", "_LightDir" }, dots.Single(d => d.Sign > 0 && d.Other.IsInterpolant).Result.Leaves.ToArray());
        });
    }

    [TestMethod]
    public void Factors()
    {
        Edited("Light", Light(), p =>
        {
            var colors = p.Factors("_LightColor").Exactly(1);
            Assert.AreEqual(3, colors.One().Uses.Count);
            Assert.AreEqual(0, p.Factors("_Other").Count);
        });
    }

    [TestMethod]
    public void JoinsMeetsScales()
    {
        Edited("Light", Light(), p =>
        {
            var lit = p.Dots("_LightDir").Single(d => d.Sign > 0 && d.Other.IsInterpolant).Result;
            var joins = lit.Joins("_LightColor").Exactly(3);
            Assert.IsTrue(joins.All(j => j.How == JoinKind.Scale));
            Assert.IsTrue(lit.Meets("_LightColor"));
            Assert.IsTrue(lit.Scales("_LightColor"));
            // It is summed with the dot of _Other at the end: they meet there, as a sum.
            Assert.IsTrue(lit.Meets("_Other"));
            Assert.IsFalse(lit.Scales("_Other"));
            Assert.AreEqual(JoinKind.Mix, lit.Joins("_Other").First().How);
            Assert.IsFalse(lit.Meets("_NoSuch"));
            var constant = p.Dots("_LightDir").Single(d => !d.Other.IsInterpolant).Result;
            Assert.IsTrue(constant.Meets("_LightColor"));
            Assert.IsFalse(constant.Scales("_LightColor"));
            Assert.IsTrue(lit.Joins(constant).Count > 0);
        });
    }

    [TestMethod]
    public void JoinsOfAUse()
    {
        Edited("Light", Light(), p =>
        {
            var lit = p.Dots("_LightDir").Single(d => d.Sign > 0 && d.Other.IsInterpolant).Result;
            var uses = lit.Uses.Exactly(3);
            Assert.IsTrue(uses.All(u => u.Meets("_LightColor")));
            Assert.IsTrue(uses.All(u => u.Scales("_LightColor")));
            Assert.IsFalse(uses.Any(u => u.Scales("_Other")));
        });
    }

    [TestMethod]
    public void ScalesThrowsWhenMixed()
    {
        var e = Throws("Mixed", Mixed(), p => p.Values(ValueKind.Interpolant).First().Scales("_K"));
        StringAssert.Contains(e.Message, "scale");
        StringAssert.Contains(e.Message, "Test/Shader");
    }

    [TestMethod]
    public void UsesAndChain()
    {
        Edited("Split", Split(), p =>
        {
            var x = p.Values(ValueKind.Mul).Single(v => v.Leaves.Contains("_Offset") && v.Uses.Count == 2);
            Assert.AreEqual(2, x.Uses.Count);
            Assert.AreEqual(x.Uses[0].User.Order, x.Uses[1].User.Order);
            Assert.AreEqual(ValueKind.Mul, x.Kind);
            var chain = x.Chain();
            Assert.AreEqual(ValueKind.Mul, chain.Kind);
            Assert.AreEqual(0, x.Chain(constants: true).Uses.Count(u => u.Sink == SinkKind.None) - 2);
        });
        Edited("Mixed", Mixed(), p =>
        {
            var k = p.Values(ValueKind.Input).First();
            var product = k.Uses.One().User;
            Assert.AreEqual(ValueKind.Mul, product.Kind);
            // Through constants only: the product goes straight to the output.
            Assert.AreEqual(1, product.Chain(constants: true).Uses.Count);
            Assert.AreEqual(SinkKind.Output, product.Chain().Uses.One().Sink);
        });
    }

    [TestMethod]
    public void ValuesOfAKind()
    {
        Edited("Light", Light(), p =>
        {
            Assert.AreEqual(3, p.Values(ValueKind.Dot).Count);
            Assert.IsTrue(p.Values(ValueKind.Saturate).Count > 0);
            Assert.IsTrue(p.ValueCount > 20);
        });
    }

    // ---- Replacements

    [TestMethod]
    public Task ReplaceDot() => Snapshot(Edited("Light", Light(), p =>
        p.Dots("_LightDir").Single(d => d.Sign > 0 && d.Other.IsInterpolant).Replace("{0} * 0.5")));

    [TestMethod]
    public Task ReplaceNegatedDot() => Snapshot(Edited("Light", Light(), p =>
        p.Dots("_LightDir").Single(d => d.Sign < 0).Replace("{0} + 1.0")));

    [TestMethod]
    public Task ReplaceUseOfAValueUsedTwice() => Snapshot(Edited("Split", Split(), p =>
    {
        var x = p.Values(ValueKind.Mul).Single(v => v.Leaves.Contains("_Offset") && v.Uses.Count == 2);
        x.Replace(x.Uses.Take(1), "2.0");
    }));

    // ---- Again

    // The value used twice (scaled, capped): its second use takes the stage input b where the first keeps a.
    private static string Second(EditProgram p, string expr, string from = "TEXCOORD0")
    {
        var m = p.Values(ValueKind.Op).Where(v => v.Leaves.SequenceEqual(new[] { "TEXCOORD0" })).Single(v => v.Uses.Count == 2);
        string again = m.Again(p.Interpolant(from), expr);
        m.Replace(m.Uses.Skip(1), again, p.Interpolant("TEXCOORD1"));
        return again;
    }

    [TestMethod]
    public Task AgainOfASharedValue() => Snapshot(Edited("Shared", Shared(), p => Second(p, "{1}")));

    [TestMethod]
    public void AgainKeepsTheConstants()
    {
        string again = null;
        Edited("Shared", Shared(), p => again = Second(p, "{1}"));
        Assert.AreEqual("min(abs((({1}) * 5.0)), 1.0)", again);
    }

    [TestMethod]
    public void AgainRefusesWhatIsNotArithmetic()
    {
        var e = Throws("Shared", Shared(), p => p.Values(ValueKind.Op).Single(v => v.Leaves.SequenceEqual(new[] { "TEXCOORD0" }) && v.Uses.Count == 1).Again(p.Interpolant("TEXCOORD0"), "1.0"));
        StringAssert.Contains(e.Message, "Again");
    }

    [TestMethod]
    public void AgainRefusesAnInputOperand()
    {
        var e = Throws("Shared", Shared(), p => p.Values(ValueKind.Saturate).Single().Again(p.Interpolant("TEXCOORD0"), "1.0"));
        StringAssert.Contains(e.Message, "not a constant");
    }

    [TestMethod]
    public void AgainRefusesAValueThatDoesNotDependOnFrom()
    {
        var e = Throws("Shared", Shared(), p => Second(p, "{1}", "TEXCOORD1"));
        StringAssert.Contains(e.Message, "does not depend");
    }

    [TestMethod]
    public Task ReplaceSplitMad() => Snapshot(Edited("Split", Split(), p =>
        p.Values(ValueKind.Mul).Where(v => v.Leaves.Contains("_Scale"))[1].Replace("{0} * 2.0")));

    [TestMethod]
    public Task ReplaceSaturate() => Snapshot(Edited("Split", Split(), p =>
        p.Values(ValueKind.Saturate)[0].Replace("{0} * 0.5")));

    [TestMethod]
    public Task ReplaceAddOfASaturatedMad() => Snapshot(Edited("Split", Split(), p =>
        p.Values(ValueKind.Add).Where(v => v.Leaves.Contains("_Scale"))[2].Replace("{0} + 1.0")));

    [TestMethod]
    public Task ReplaceJoin() => Snapshot(Edited("Branch", Branch(), p =>
        p.Values(ValueKind.Select).Where(v => v.IsFloat)[0].Replace("{0} + 1.0")));

    [TestMethod]
    public Task ReplaceOperandRead() => Snapshot(Edited("Light", Light(), p =>
    {
        var negated = p.Dots("_LightDir").Single(d => d.Sign < 0);
        negated.Other[1].Replace("{0} * 3.0");
    }));

    [TestMethod]
    public Task ReplaceWithArgs() => Snapshot(Edited("Light", Light(), p =>
    {
        var dots = p.Dots("_LightDir");
        var lit = dots.Single(d => d.Sign > 0 && d.Other.IsInterpolant);
        var other = dots.Single(d => !d.Other.IsInterpolant);
        other.Replace("{0} * {1}", lit.Result);
    }));

    private static ParamsBlob Tint() => new ParamsBlob().Float("_Tint", 0, 1, 4);

    [TestMethod]
    public void Interpolant()
    {
        Edited("Position", Tint(), p =>
        {
            var pos = p.Interpolant("sv_position");
            Assert.AreEqual(4, pos.Count);
            Assert.IsTrue(pos.IsInterpolant);
            Assert.AreEqual("SV_POSITION", pos.Leaves.Single().ToUpperInvariant());
            // The read component is the graph's own value, the others are made.
            Assert.IsTrue(pos[0].Uses.Count > 0);
            Assert.AreEqual(0, pos[1].Uses.Count);
            Assert.AreEqual(3, p.Interpolant("TEXCOORD0").Count);
        });
        Edited("NoPosition", Tint(), p => Assert.AreEqual(4, p.Interpolant("SV_POSITION").Count));
        StringAssert.Contains(Throws("Position", Tint(), p => p.Interpolant("COLOR0")).Message, "COLOR0");
    }

    [TestMethod]
    public Task ReplaceWithAnUnreadInterpolant() => Snapshot(Edited("NoPosition", Tint(), p =>
    {
        var pos = p.Interpolant("SV_POSITION");
        p.Values(ValueKind.Mul).Where(v => v.Leaves.Contains("_Tint"))[0]
            .Replace("{0} + {1} * 0.001 + {2} * 0.002", pos[0], pos[1]);
    }));

    [TestMethod]
    public Task ReplaceUseAtAnOutput() => Snapshot(Edited("Light", Light(), p =>
    {
        var add = p.Values(ValueKind.Add).Last();
        add.Replace(add.Uses.Where(u => u.Sink == SinkKind.Output).Take(1), "{0} * 2.0");
    }));

    [TestMethod]
    public Task ReplaceAConstantStoredToAnOutput() => Snapshot(Edited("Light", Light(), p =>
        p.Values(ValueKind.Constant).Single(v => v.IsFloat).Replace("0.5")));

    [TestMethod]
    public Task ReadAndZero() => Snapshot(Edited("Light", Light(), p =>
    {
        p.Read("_Gain", "3.0");
        p.Zero("_Other", "_NotThere");
    }));

    // asuint(3) would be the bits of an integer, as a float nearly 0; asuint(-1) is NaN.
    [TestMethod]
    public void IntegerLiteralsAreFloats()
    {
        string hlsl = Edited("Light", Light(), p =>
        {
            p.Read("_Gain", "-1");
            p.Values(ValueKind.Constant).Single(v => v.IsFloat).Replace("3");
        });
        StringAssert.Contains(hlsl, "((float)(-1))");
        StringAssert.Contains(hlsl, "asuint(float(3))");
    }

    [TestMethod]
    public Task ZeroATexture() => Snapshot(Edited("Texture", new ParamsBlob().Float("_Tint", 0, 1, 4).Float("_Bias", 16, 1, 4).Texture("_MainTex", 0, 0),
        p => p.Zero("_MainTex")));

    [TestMethod]
    public Task ReplaceATextureRead() => Snapshot(Edited("Texture", new ParamsBlob().Float("_Tint", 0, 1, 4).Float("_Bias", 16, 1, 4).Texture("_MainTex", 0, 0),
        p => p.Values(ValueKind.Texture)[2].Replace("1.0 - {0}")));

    [TestMethod]
    public Task PreludeInputsAndEntry()
    {
        var set = Set()
            .Prelude("static float weight;\nfloat Scaled(float x) { return x * weight; }")
            .Input("float4", "_My_Dirs", 4)
            .Input("float", "_Gain")
            .Texture("Texture2D<float4>", "_Shadow")
            .Edit(p => true, p =>
            {
                p.Read("_LightDir", "_My_Dirs[1]");
                p.Values(ValueKind.Saturate).First().Replace("Scaled({0})");
                p.Entry("weight = 2.0; run();");
            });
        return Snapshot(set.Apply(new[] { Source("Light", Light()) }).Single().Hlsl);
    }

    [TestMethod]
    public Task VariantAfterEdits()
    {
        var set = Set()
            .Edit(p => true, p => p.Zero("_Other"))
            .Variant(p => p.Is(Stage.Pixel, "FORWARDBASE", "DIRECTIONAL"), new[] { "SHADOWS_SCREEN" }, p => p.Read("_Gain", "0.25"));
        var result = set.Apply(new[] { Source("Light", Light()) }).ToList();
        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(0, result[0].AddedKeywords.Length);
        CollectionAssert.AreEqual(new[] { "SHADOWS_SCREEN" }, result[1].AddedKeywords);
        Assert.IsFalse(result[0].Hlsl.Contains("0.25"));
        return Snapshot(result[0].Hlsl + "\n// ---- variant\n" + result[1].Hlsl);
    }

    // ---- Reaching

    [TestMethod]
    public void Reaches()
    {
        Edited("Suns", Suns(), p =>
        {
            var lit = p.Dots("_SunDir").Where(d => d.Other.Leaves.Contains("TEXCOORD0")).One().Result;
            var night = p.Dots("_SunDir").Where(d => d.Other.Leaves.Contains("TEXCOORD1")).One().Result;
            var amount = p.Factors("_Use").One();
            Assert.IsTrue(lit.Reaches(amount));
            Assert.IsFalse(amount.Reaches(lit));
            Assert.IsFalse(night.Reaches(amount));
            Assert.IsTrue(lit.Uses.Any(u => u.Reaches(amount)));
            Assert.IsFalse(night.Uses.Any(u => u.Reaches(amount)));
            Assert.IsTrue(lit.Reaches(lit));
        });
    }

    // ---- The pattern of a sun loop: run() once per sun, collecting each per-sun term, and once more with the combined ones

    [TestMethod]
    public Task SunLoopOverTwoRuns()
    {
        const string prelude = @"
static bool gather;
static float weight, sLit, sAmount, sNight = -1;
static float4 sunDir, sunColor;
static float3 sColor;
float Lit(float x) { if (gather) { sLit += weight * x; return x; } return sLit; }
float Amount(float x) { if (gather) { sAmount += weight * x; sColor += weight * x * sunColor.rgb; return x; } return min(sAmount, 1); }
float Color(int i) { return gather ? sunColor[i] : sColor[i] / max(sAmount, 1e-6); }
float Night(float x) { if (gather) { sNight = max(sNight, lerp(-1, x, sqrt(weight))); return x; } return sNight; }
void Suns() {
    gather = true;
    [unroll] for (int k = 0; k < 2; k++) { weight = _Suns[k].w; sunDir = float4(_Suns[k].xyz, 0); sunColor = _Colors[k]; run(); }
    gather = false;
    run();
}";
        var set = Set().Prelude(prelude).Input("float4", "_Suns", 2).Input("float4", "_Colors", 2).Edit(p => true, p =>
        {
            var lit = p.Dots("_SunDir").Where(d => d.Other.Leaves.Contains("TEXCOORD0")).One().Result;
            var up = p.Dots("_SunDir").Where(d => d.Other.Leaves.Contains("TEXCOORD1")).One().Result;
            var amount = p.Factors("_Use").One();
            var colors = p.Values(ValueKind.Input).Where(v => v.Leaves.Contains("_SunColor")).OrderBy(v => v.Order).ToList();
            Assert.AreEqual(3, colors.Count);
            p.Read("_SunDir", "sunDir");
            p.Read("_SunColor", "sunColor");
            lit.Replace("Lit({0})");
            amount.Replace("Amount({0})");
            for (int i = 0; i < 3; i++)
                colors[i].Replace(colors[i].Uses.Exactly(1).ToList(), $"Color({i})");
            up.Replace(up.Uses.ToList(), "Night({0})");
            p.Entry("Suns();");
            p.Covers("_SunDir", "_SunColor");
        });
        return Snapshot(set.Apply(new[] { Source("Suns", Suns()) }).Single().Hlsl);
    }

    // ---- Covers

    [TestMethod]
    public void CoversNeedsEveryPathReplaced()
    {
        var e = Throws("Light", Light(), p => p.Covers("_LightDir"));
        StringAssert.Contains(e.Message, "Covers(\"_LightDir\")");
        Edited("Light", Light(), p =>
        {
            foreach (var d in p.Dots("_LightDir"))
            {
                d.Replace("{0}");
            }
            p.Covers("_LightDir");
        });
        Throws("Light", Light(), p =>
        {
            var dots = p.Dots("_LightDir");
            dots[0].Replace("{0}");
            dots[1].Replace("{0}");
            p.Covers("_LightDir");
        });
    }

    [TestMethod]
    public void CoversCountsAReplacedUse()
    {
        Edited("Light", Light(), p =>
        {
            var lit = p.Dots("_LightDir").Single(d => d.Sign > 0 && d.Other.IsInterpolant).Result;
            var others = p.Dots("_LightDir").Where(d => !(d.Sign > 0 && d.Other.IsInterpolant));
            foreach (var d in others)
            {
                d.Replace("{0}");
            }
            lit.Replace(lit.Uses, "{0}");
            p.Covers("_LightDir");
        });
    }

    // ---- Errors

    [TestMethod]
    public void OneNamesProgramAndQuery()
    {
        var e = Throws("Light", Light(), p => p.Dots("_LightDir").One());
        foreach (string part in new[] { "Test/Shader", "pass 1", "FORWARD", "ForwardBase", "pixel", "DIRECTIONAL", "Dots(\"_LightDir\")", "found 3", "expected 1" })
        {
            StringAssert.Contains(e.Message, part);
        }
        Assert.IsFalse(e.Message.Contains("asuint"));
    }

    [TestMethod]
    public void ExactlyAndWhereKeepTheQuery()
    {
        var e = Throws("Light", Light(), p => p.Dots("_LightDir").Where(d => d.Sign < 0).Exactly(2));
        StringAssert.Contains(e.Message, "Dots(\"_LightDir\").Where(...)");
        StringAssert.Contains(e.Message, "found 1, expected 2");
    }

    [TestMethod]
    public void ReplacingANonFloatThrows()
    {
        var e = Throws("Branch", Branch(), p => p.Values(ValueKind.Op).First(v => !v.IsFloat).Replace("{0}"));
        StringAssert.Contains(e.Message, "not a float");
    }

    [TestMethod]
    public void ReplacingTwiceThrows()
    {
        Throws("Light", Light(), p =>
        {
            var d = p.Dots("_LightDir")[0];
            d.Replace("{0}");
            d.Replace("{0}");
        });
    }

    [TestMethod]
    public void ArgFromABranchIsNotAvailableAfterIt()
    {
        var e = Throws("Branch", Branch(), p =>
        {
            var inside = p.Values(ValueKind.Add).First();
            p.Values(ValueKind.Select).Where(v => v.IsFloat)[0].Replace("{0} + {1}", inside);
        });
        StringAssert.Contains(e.Message, "not computed before");
    }

    [TestMethod]
    public void ArgComputedLaterIsNotAvailable()
    {
        Throws("Light", Light(), p =>
        {
            var dots = p.Dots("_LightDir");
            var first = dots.OrderBy(d => d.Result.Order).First();
            var last = dots.OrderBy(d => d.Result.Order).Last();
            first.Replace("{0} + {1}", last.Result);
        });
    }

    [TestMethod]
    public void ArgInsideAnInstructionThrows()
    {
        var e = Throws("Split", Split(), p =>
        {
            var product = p.Values(ValueKind.Mul).Where(v => v.Leaves.Contains("_Scale"))[0];
            p.Values(ValueKind.Saturate)[1].Replace("{0} + {1}", product);
        });
        StringAssert.Contains(e.Message, "argument {1}");
    }

    [TestMethod]
    public void MoreSlotsThanArgsThrows()
    {
        Throws("Light", Light(), p => p.Dots("_LightDir")[0].Replace("{0} + {2}"));
    }

    [TestMethod]
    public void ReadOfAMissingInputThrows()
    {
        var e = Throws("Light", Light(), p => p.Read("_Nope", "1.0"));
        StringAssert.Contains(e.Message, "_Nope");
    }

    [TestMethod]
    public void UseAtAJoinCannotBeReplacedAlone()
    {
        Throws("Branch", Branch(), p =>
        {
            var add = p.Values(ValueKind.Add).First();
            add.Replace(add.Uses, "{0}");
        });
    }

    [TestMethod]
    public void FilterThatAcceptsNoneThrows()
    {
        var e = Assert.ThrowsExactly<EditException>(() =>
            Set().Edit(p => p.Is(Stage.Vertex), p => { }).Apply(new[] { Source("Light", Light()) }));
        StringAssert.Contains(e.Message, "accepts none");
    }

    [TestMethod]
    public void LoopThrows()
    {
        var e = Assert.ThrowsExactly<EditException>(() =>
            Set().Edit(p => true, p => { }).Apply(new[] { Source("Loop", new ParamsBlob().Float("_Count", 0, 1, 4).Float("_V", 16, 1, 4)) }));
        StringAssert.Contains(e.Message, "loop");
        StringAssert.Contains(e.Message, "Test/Shader");
    }

    [TestMethod]
    public void IsLooksAtStageLightModeAndKeywords()
    {
        var results = new List<bool>();
        Set().Edit(p =>
        {
            results.Add(p.Is(Stage.Pixel));
            results.Add(p.Is(Stage.Pixel, "forwardbase"));
            results.Add(p.Is(Stage.Pixel, "FORWARDBASE", "DIRECTIONAL"));
            results.Add(p.Is(Stage.Pixel, null, "DIRECTIONAL"));
            results.Add(p.Is(Stage.Vertex));
            results.Add(p.Is(Stage.Pixel, "FORWARDADD"));
            results.Add(p.Is(Stage.Pixel, "FORWARDBASE", "DIRECTIONAL", "SHADOWS_SCREEN"));
            return true;
        }, p => { }).Apply(new[] { Source("Light", Light()) });
        CollectionAssert.AreEqual(new[] { true, true, true, true, false, false, false }, results.Take(7).ToList());
    }
}
