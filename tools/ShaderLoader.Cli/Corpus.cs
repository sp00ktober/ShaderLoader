using System.Globalization;
using System.Text;
using AssetRipper.Primitives;
using AssetsTools.NET;
using USCSandbox.Processor;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using ShaderLoader.Decompile;
using ShaderLoader.Edits;
using GraphProgram = ShaderLoader.Edits.Program;

namespace ShaderLoader;

// Runs the edit graph over the game's programs: builds it for all, and writes edited and unedited HLSL for compiling
// and comparing the code chunks (the proof that an edit that changes nothing changes nothing).
internal static class Corpus
{
    private sealed class Entry
    {
        public string Shader;
        public SourceProgram Source;
        public ShaderProgram Program => Source.Program;
    }

    public static int Run(string[] args)
    {
        if (args[0] == "tree")
        {
            ShaderParams blank = new ShaderParams(new AssetsFileReader(new MemoryStream(new byte[12])), UnityVersion.Parse("2022.3.62f3"), true);
            Console.WriteLine(Equivalence.Tree(new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(File.ReadAllBytes(args[1]))), blank), args[2], int.Parse(args[3], CultureInfo.InvariantCulture)));
            return 0;
        }
        if (args[0] == "prefix")
        {
            // prefix <data> <names> <sample size> <program id> <kind> <steps> <out dir>
            using var games = new ShaderBuilder(args[1], File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));
            List<Entry> sample = Sample(Programs(games, File.ReadAllLines(args[2])), int.Parse(args[3], CultureInfo.InvariantCulture));
            Entry e = sample[int.Parse(args[4], CultureInfo.InvariantCulture)];
            var kind = (ValueKind)Enum.Parse(typeof(ValueKind), args[5]);
            int steps = int.Parse(args[6], CultureInfo.InvariantCulture);
            int total = 0;
            Set(e, p => total = p.Values(kind).Count(v => v.IsFloat)).Apply(new[] { e.Source });
            Directory.CreateDirectory(args[7]);
            var rows = new List<string> { VariantFiles.Header };
            for (int j = 0; j <= steps; j++)
            {
                int n = total * j / steps;
                string hlsl = Set(e, p =>
                {
                    foreach (Value v in p.Values(kind).Where(v => v.IsFloat).Take(n).ToList())
                    {
                        v.Replace("{0}");
                    }
                }).Apply(new[] { e.Source }).Single().Hlsl;
                File.WriteAllText(Path.Combine(args[7], $"{j}.hlsl"), hlsl);
                ShaderProgram p0 = e.Program;
                rows.Add(string.Join("\t", j, p0.SubShader, p0.Pass, p0.PassName, p0.LightMode, p0.Stage, p0.Target, p0.Strict ? "1" : "0", string.Join(" ", p0.Keywords), "", p0.Hash, "ok"));
                Console.WriteLine($"{j}: first {n} of {total}");
            }
            File.WriteAllLines(Path.Combine(args[7], "variants.tsv"), rows);
            return 0;
        }
        if (args[0] == "values")
        {
            ShaderParams blank = new ShaderParams(new AssetsFileReader(new MemoryStream(new byte[12])), UnityVersion.Parse("2022.3.62f3"), true);
            DxbcToHlsl Open(string path) => new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(File.ReadAllBytes(path))), blank);
            Console.WriteLine(Equivalence.Values(Open(args[1]), Open(args[2]), int.Parse(args[3], CultureInfo.InvariantCulture)));
            return 0;
        }
        if (args[0] == "novel")
        {
            ShaderParams blank = new ShaderParams(new AssetsFileReader(new MemoryStream(new byte[12])), UnityVersion.Parse("2022.3.62f3"), true);
            DxbcToHlsl Open(string path) => new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(File.ReadAllBytes(path))), blank);
            Console.WriteLine(Equivalence.Novel(Open(args[1]), Open(args[2])));
            return 0;
        }
        if (args[0] == "where")
        {
            ShaderParams blank = new ShaderParams(new AssetsFileReader(new MemoryStream(new byte[12])), UnityVersion.Parse("2022.3.62f3"), true);
            DxbcToHlsl Open(string path) => new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(File.ReadAllBytes(path))), blank);
            Console.WriteLine(Equivalence.Where(Open(args[1]), Open(args[2]), args[3]));
            return 0;
        }
        if (args[0] == "canon")
        {
            return Canon(args[1], args.Skip(2).ToArray());
        }
        using var builder = new ShaderBuilder(args[1], File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));
        switch (args[0])
        {
            case "graph":
                return Graph(builder, Programs(builder, File.ReadAllLines(args[2])), args[3]);
            case "identity":
                return Identity(Programs(builder, File.ReadAllLines(args[2])), args[3], int.Parse(args[4], CultureInfo.InvariantCulture));
            default:
                return Queries(builder, args[2]);
        }
    }

    private static List<Entry> Programs(ShaderBuilder builder, IEnumerable<string> names)
    {
        var list = new List<Entry>();
        foreach (string name in names.Where(n => n.Length > 0))
        {
            var (file, shader) = builder.Read(name);
            var blob = new ShaderBlob(shader);
            var version = UnityVersion.Parse(ShaderBuilder.UnityVersion(file));
            foreach (ShaderProgram p in blob.Programs())
            {
                list.Add(new Entry { Shader = name, Source = new SourceProgram(p, VariantWriter.Open(p, blob.Entry, version), name) });
            }
        }
        return list;
    }

    private static EditSet Set(Entry e, Action<GraphProgram> edit) => new EditSet("proof", e.Shader).Edit(p => true, edit);

    // The graph builds for every program, and a program without edits prints as it does without the graph.
    private static int Graph(ShaderBuilder builder, List<Entry> programs, string tsv)
    {
        var rows = new List<string> { "shader\tblob\tstage\tvalues\tstatus" };
        int failed = 0;
        foreach (Entry e in programs)
        {
            string status = "ok";
            int values = 0;
            try
            {
                string game = e.Source.Code.Write();
                string edited = Set(e, p => values = p.ValueCount).Apply(new[] { e.Source }).Single().Hlsl;
                if (edited != game)
                {
                    status = "differs without edits";
                }
            }
            catch (Exception ex) when (ex is EditException || ex is NotSupportedException)
            {
                status = "error: " + ex.Message.Replace('\n', ' ').Replace('\t', ' ');
            }
            failed += status == "ok" ? 0 : 1;
            rows.Add($"{e.Shader}\t{e.Program.Index}\t{e.Program.Stage}\t{values}\t{status}");
        }
        File.WriteAllLines(tsv, rows);
        Console.WriteLine($"{programs.Count} programs, {failed} not ok, {programs.Sum(p => 0)}");
        return failed == 0 ? 0 : 1;
    }

    private static string Reason(EditException e)
    {
        int at = e.Message.IndexOf("]: ", StringComparison.Ordinal);
        return at < 0 ? e.Message : e.Message.Substring(at + 3);
    }

    private static void Replace(IEnumerable<Value> values, Dictionary<string, int> tally, bool firstUse = false)
    {
        foreach (Value v in values.ToList())
        {
            try
            {
                if (!v.IsFloat)
                {
                    tally["skipped: not float"] = tally.GetValueOrDefault("skipped: not float") + 1;
                    continue;
                }
                if (firstUse)
                {
                    var uses = v.Uses.Take(1).ToList();
                    if (uses.Count == 0)
                    {
                        tally["skipped: no use"] = tally.GetValueOrDefault("skipped: no use") + 1;
                        continue;
                    }
                    v.Replace(uses, "{0}");
                }
                else
                {
                    v.Replace("{0}");
                }
                tally["replaced"] = tally.GetValueOrDefault("replaced") + 1;
            }
            catch (EditException e)
            {
                string key = "skipped: " + Reason(e);
                tally[key] = tally.GetValueOrDefault(key) + 1;
            }
        }
    }

    private static readonly (string Name, Action<GraphProgram, Dictionary<string, int>> Edit)[] Batches =
    {
        ("mul", (p, t) => Replace(p.Values(ValueKind.Mul), t)),
        ("add", (p, t) => Replace(p.Values(ValueKind.Add), t)),
        ("dot", (p, t) => Replace(p.Values(ValueKind.Dot), t)),
        ("sat", (p, t) => Replace(p.Values(ValueKind.Saturate), t)),
        ("select", (p, t) => Replace(p.Values(ValueKind.Select), t)),
        ("mods", (p, t) => Replace(p.Values(ValueKind.Neg).Concat(p.Values(ValueKind.Abs)), t)),
        ("texture", (p, t) => Replace(p.Values(ValueKind.Texture), t)),
        ("op", (p, t) => Replace(p.Values(ValueKind.Op), t)),
        ("leaf", (p, t) => Replace(p.Values(ValueKind.Input).Concat(p.Values(ValueKind.Interpolant)).Concat(p.Values(ValueKind.Constant)), t)),
        ("uses", (p, t) => Replace(All(p), t, firstUse: true)),
        ("all", (p, t) => Replace(All(p), t)),
    };

    private static IEnumerable<Value> All(GraphProgram p) =>
        Enum.GetValues(typeof(ValueKind)).Cast<ValueKind>().SelectMany(k => p.Values(k));

    // A sample that covers every shader: up to three programs of each, then every n-th of the rest.
    private static List<Entry> Sample(List<Entry> programs, int size)
    {
        var chosen = new HashSet<Entry>();
        foreach (var group in programs.GroupBy(e => e.Shader))
        {
            var list = group.ToList();
            foreach (int i in new[] { 0, list.Count / 2, list.Count - 1 })
            {
                chosen.Add(list[i]);
            }
        }
        var rest = programs.Where(e => !chosen.Contains(e)).ToList();
        int need = size - chosen.Count;
        for (int k = 0; k < need && rest.Count > 0; k++)
        {
            chosen.Add(rest[(int)((long)k * rest.Count / need)]);
        }
        return programs.Where(chosen.Contains).ToList();
    }

    // For each program of the sample: the unedited HLSL in <out>/base and the edited in <out>/<batch>, each with a
    // variants.tsv that tools/compile reads.
    private static int Identity(List<Entry> programs, string outDir, int size)
    {
        List<Entry> sample = Sample(programs, size);
        Console.WriteLine($"{sample.Count} programs of {programs.Count}, {sample.Select(e => e.Shader).Distinct().Count()} shaders");
        var dirs = new[] { "base" }.Concat(Batches.Select(b => b.Name)).ToList();
        var rows = dirs.ToDictionary(d => d, d => new List<string> { VariantFiles.Header });
        var tallies = Batches.ToDictionary(b => b.Name, b => new Dictionary<string, int>());
        var failed = new List<string>();
        for (int i = 0; i < sample.Count; i++)
        {
            Entry e = sample[i];
            ShaderProgram p = e.Program;
            string id = i.ToString(CultureInfo.InvariantCulture);
            void Row(string dir, string hlsl)
            {
                Directory.CreateDirectory(Path.Combine(outDir, dir));
                File.WriteAllText(Path.Combine(outDir, dir, id + ".hlsl"), hlsl);
                rows[dir].Add(string.Join("\t", id, p.SubShader, p.Pass, p.PassName, p.LightMode, p.Stage, p.Target, p.Strict ? "1" : "0",
                    string.Join(" ", p.Keywords), "", p.Hash, "ok"));
            }
            Row("base", e.Source.Code.Write());
            // The game's own code, to compare the rebuilt with.
            Directory.CreateDirectory(Path.Combine(outDir, "game"));
            File.WriteAllBytes(Path.Combine(outDir, "game", id + ".ms.dxbc"), p.Dxbc);
            File.WriteAllText(Path.Combine(outDir, "game", id + ".hlsl"), "");
            foreach (var (name, edit) in Batches)
            {
                try
                {
                    var tally = new Dictionary<string, int>();
                    string hlsl = Set(e, prog => edit(prog, tally)).Apply(new[] { e.Source }).Single().Hlsl;
                    foreach (var kv in tally)
                    {
                        tallies[name][kv.Key] = tallies[name].GetValueOrDefault(kv.Key) + kv.Value;
                    }
                    Row(name, hlsl);
                }
                catch (EditException ex)
                {
                    failed.Add($"{id}\t{name}\t{ex.Message}");
                }
            }
        }
        foreach (string d in dirs)
        {
            File.WriteAllLines(Path.Combine(outDir, d, "variants.tsv"), rows[d]);
        }
        File.WriteAllLines(Path.Combine(outDir, "game", "variants.tsv"), new[] { VariantFiles.Header });
        File.WriteAllLines(Path.Combine(outDir, "failed.tsv"), failed);
        var sb = new StringBuilder();
        foreach (var (name, tally) in tallies)
        {
            sb.AppendLine(name);
            foreach (var kv in tally.OrderByDescending(k => k.Value))
            {
                sb.AppendLine($"    {kv.Value}\t{kv.Key}");
            }
        }
        File.WriteAllText(Path.Combine(outDir, "tally.txt"), sb.ToString());
        Console.WriteLine($"{failed.Count} edits threw as a whole");
        return 0;
    }

    // For each batch dir: the programs whose compiled code (<blob>.ms.dxbc) computes what the base's does, by digest.
    private static int Canon(string baseDir, string[] dirs)
    {
        // An empty parameter blob: version, no buffers, no parameters; constant buffers and textures keep their slots.
        ShaderParams Empty() => new ShaderParams(new AssetsFileReader(new MemoryStream(new byte[12])), UnityVersion.Parse("2022.3.62f3"), true);
        DxbcToHlsl Open(string path) => new DxbcToHlsl(new DirectXCompiledShader(new MemoryStream(File.ReadAllBytes(path))), Empty());
        foreach (string dir in dirs)
        {
            int bytes = 0, exact = 0, loose = 0, numeric = 0, different = 0, unknown = 0;
            var lines = new List<string>();
            foreach (string file in Directory.GetFiles(dir, "*.hlsl").OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f), CultureInfo.InvariantCulture)))
            {
                string blob = Path.GetFileNameWithoutExtension(file);
                string edited = Path.Combine(dir, blob + ".ms.dxbc"), game = Path.Combine(baseDir, blob + ".ms.dxbc");
                if (!File.Exists(edited) || !File.Exists(game))
                {
                    unknown++;
                    lines.Add($"{blob}\tnot compiled");
                    continue;
                }
                try
                {
                    DxbcToHlsl a = Open(game), b = Open(edited);
                    if (File.ReadAllBytes(game).SequenceEqual(File.ReadAllBytes(edited)) || Code(game).SequenceEqual(Code(edited)))
                    {
                        bytes++;
                    }
                    else if (Same(Equivalence.Digest(a), Equivalence.Digest(Open(edited))))
                    {
                        exact++;
                    }
                    else if (Same(Equivalence.Loose(Open(game)), Equivalence.Loose(Open(edited))))
                    {
                        loose++;
                    }
                    else if (Equivalence.Agree(Open(game), Open(edited), 6, out string why))
                    {
                        numeric++;
                    }
                    else
                    {
                        different++;
                        lines.Add($"{blob}\t{why}");
                    }
                }
                catch (Exception e) when (e is NotSupportedException || e is EditException)
                {
                    unknown++;
                    lines.Add($"{blob}\tno graph: {e.Message}");
                }
            }
            File.WriteAllLines(Path.Combine(dir, "canon.txt"), lines);
            Console.WriteLine($"{Path.GetFileName(dir.TrimEnd('/')),-10} code identical {bytes,4}  same structure {exact,3}  same up to reassociation {loose,3}  same on random inputs {numeric,3}  differs {different,3}  unknown {unknown,3}");
        }
        return 0;
    }

    private static bool Same(SortedDictionary<string, string> a, SortedDictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out string v) && v == kv.Value);

    // The code chunk of compiled DXBC.
    private static byte[] Code(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int count = BitConverter.ToInt32(data, 28);
        for (int i = 0; i < count; i++)
        {
            int off = BitConverter.ToInt32(data, 32 + 4 * i);
            string tag = Encoding.ASCII.GetString(data, off, 4);
            if (tag == "SHEX" || tag == "SHDR")
            {
                return data.Skip(off + 8).Take(BitConverter.ToInt32(data, off + 4)).ToArray();
            }
        }
        return new byte[0];
    }

    private static int Queries(ShaderBuilder builder, string outFile)
    {
        File.WriteAllText(outFile, "");
        return 0;
    }
}
