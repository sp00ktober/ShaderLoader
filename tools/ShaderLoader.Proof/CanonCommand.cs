using System.Globalization;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Primitives;
using AssetsTools.NET;
using ShaderLoader.Decompile;
using ShaderLoader.Edits;
using USCSandbox.Processor;

namespace ShaderLoader.Proof;

// canon <base dir> <dir>...: for each batch dir, the programs whose compiled code (<blob>.ms.dxbc) computes what the base's does.
internal static class CanonCommand
{
    private const string UnityVersionText = "2022.3.62f3";

    public static int Run(string baseDir, string[] dirs)
    {
        foreach (string dir in dirs)
        {
            var tally = new Tally();
            var lines = new List<string>();
            foreach (string file in Directory.GetFiles(dir, "*.hlsl").OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f), CultureInfo.InvariantCulture)))
            {
                string blob = Path.GetFileNameWithoutExtension(file);
                string edited = Path.Combine(dir, blob + ".ms.dxbc"), game = Path.Combine(baseDir, blob + ".ms.dxbc");
                if (!File.Exists(edited) || !File.Exists(game))
                {
                    tally.Unknown++;
                    lines.Add($"{blob}\tnot compiled");
                    continue;
                }
                Compare(game, edited, blob, tally, lines);
            }
            File.WriteAllLines(Path.Combine(dir, "canon.txt"), lines);
            Console.WriteLine($"{Path.GetFileName(dir.TrimEnd('/')),-10} code identical {tally.Identical,4}  same structure {tally.SameStructure,3}  same up to reassociation {tally.SameUpToReassociation,3}  same on random inputs {tally.SameOnRandomInputs,3}  differs {tally.Different,3}  unknown {tally.Unknown,3}");
        }
        return 0;
    }

    private sealed class Tally
    {
        public int Identical, SameStructure, SameUpToReassociation, SameOnRandomInputs, Different, Unknown;
    }

    // Counts the pair under the first of the four equalities that holds.
    private static void Compare(string game, string edited, string blob, Tally tally, List<string> lines)
    {
        try
        {
            var gameCode = Open(game);
            _ = Open(edited); // a program that does not parse is unknown, also when the bytes are the same
            if (File.ReadAllBytes(game).SequenceEqual(File.ReadAllBytes(edited)) || CodeChunk(game).SequenceEqual(CodeChunk(edited)))
                tally.Identical++;
            else if (Same(Equivalence.Digest(gameCode), Equivalence.Digest(Open(edited))))
                tally.SameStructure++;
            else if (Same(Equivalence.Loose(Open(game)), Equivalence.Loose(Open(edited))))
                tally.SameUpToReassociation++;
            else if (Equivalence.Agree(Open(game), Open(edited), 16, out string why))
                tally.SameOnRandomInputs++;
            else
            {
                tally.Different++;
                lines.Add($"{blob}\t{why}");
            }
        }
        catch (Exception e) when (e is NotSupportedException || e is EditException)
        {
            tally.Unknown++;
            lines.Add($"{blob}\tno graph: {e.Message}");
        }
    }

    // The decompiler of a compiled program, with an empty parameter blob (version, no buffers, no parameters): constant
    // buffers and textures keep their slots.
    private static DxbcToHlsl Open(string path)
    {
        var parameters = new ShaderParams(new AssetsFileReader(new MemoryStream(new byte[12])), UnityVersion.Parse(UnityVersionText), true);
        return new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(File.ReadAllBytes(path))), parameters);
    }

    private static bool Same(SortedDictionary<string, string> first, SortedDictionary<string, string> second) =>
        first.Count == second.Count && first.All(pair => second.TryGetValue(pair.Key, out string value) && value == pair.Value);

    // The code chunk of compiled DXBC.
    private static byte[] CodeChunk(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        var (offset, size) = Bytecode.Chunk(data, "SHEX", "SHDR");
        return offset < 0 ? Array.Empty<byte>() : data.Skip(offset).Take(size).ToArray();
    }
}
