using System;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShaderLoader;

namespace ShaderLoader.Tests;

[TestClass]
public class BytecodeTests
{
    // A container with one SHEX chunk: version token, length, then the given first instruction.
    private static byte[] Dxbc(uint version, uint first)
    {
        var tokens = new[] { version, 3u, first };
        var chunk = Encoding.ASCII.GetBytes("SHEX").Concat(BitConverter.GetBytes(12)).Concat(tokens.SelectMany(BitConverter.GetBytes));
        var head = Encoding.ASCII.GetBytes("DXBC").Concat(Enumerable.Range(1, 16).Select(i => (byte)i))
            .Concat(BitConverter.GetBytes(1)).Concat(BitConverter.GetBytes(36 + 20)).Concat(BitConverter.GetBytes(1)).Concat(BitConverter.GetBytes(36));
        return head.Concat(chunk).ToArray();
    }

    [TestMethod]
    public void TargetAndStrictnessFromCode()
    {
        var refactoring = Dxbc(0x00000050, 106u | 1u << 11 | 1u << 24);
        Assert.AreEqual("ps_5_0", Bytecode.Target(refactoring));
        Assert.IsFalse(Bytecode.Strict(refactoring));
        Assert.AreEqual("0102030405060708090a0b0c0d0e0f10", Bytecode.Hash(refactoring));
        var strict = Dxbc(0x00010040, 106u | 1u << 24);
        Assert.AreEqual("vs_4_0", Bytecode.Target(strict));
        Assert.IsTrue(Bytecode.Strict(strict));
    }
}
