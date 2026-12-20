using System.Globalization;
using System.Text;
using ShaderLoader.Edits;
using GraphProgram = ShaderLoader.Edits.Program;

namespace ShaderLoader.Proof;

// identity <game data dir> <names file> <out dir> <sample size>: for each program of a sample of the named shaders, the unedited
// HLSL in <out>/base and the edited in <out>/<batch>, each with a variants.tsv that tools/compile.sh reads. A batch replaces
// every value of a kind by itself.
internal sealed class IdentityCommand
{
    private static readonly (string Name, Action<GraphProgram, Dictionary<string, int>> Edit)[] Batches =
    {
        ("mul", (p, t) => ReplaceAll(p.Values(ValueKind.Mul), t)),
        ("add", (p, t) => ReplaceAll(p.Values(ValueKind.Add), t)),
        ("dot", (p, t) => ReplaceAll(p.Values(ValueKind.Dot), t)),
        ("sat", (p, t) => ReplaceAll(p.Values(ValueKind.Saturate), t)),
        ("select", (p, t) => ReplaceAll(p.Values(ValueKind.Select), t)),
        ("mods", (p, t) => ReplaceAll(p.Values(ValueKind.Neg).Concat(p.Values(ValueKind.Abs)), t)),
        ("texture", (p, t) => ReplaceAll(p.Values(ValueKind.Texture), t)),
        ("op", (p, t) => ReplaceAll(p.Values(ValueKind.Op), t)),
        ("leaf", (p, t) => ReplaceAll(p.Values(ValueKind.Input).Concat(p.Values(ValueKind.Interpolant)).Concat(p.Values(ValueKind.Constant)), t)),
        ("uses", (p, t) => ReplaceAll(AllValues(p), t, firstUseOnly: true)),
        ("all", (p, t) => ReplaceAll(AllValues(p), t)),
        ("control", (p, t) => ReplaceAll(p.Values(ValueKind.Add), t, "{0} + 0.01")),
    };

    private readonly string _outDir;
    private readonly Dictionary<string, List<string>> _rows = new Dictionary<string, List<string>>();
    private readonly Dictionary<string, Dictionary<string, int>> _tallies = Batches.ToDictionary(b => b.Name, b => new Dictionary<string, int>());
    private readonly List<string> _failed = new List<string>();

    private IdentityCommand(string outDir)
    {
        _outDir = outDir;
        foreach (string directory in new[] { "base" }.Concat(Batches.Select(b => b.Name)))
            _rows[directory] = new List<string> { VariantRow.Header };
    }

    public static int Run(string dataDir, string namesFile, string outDir, int sampleSize)
    {
        using var builder = ProofPrograms.NewBuilder(dataDir);
        var programs = ProofPrograms.Of(builder, File.ReadAllLines(namesFile));
        var sample = Sample(programs, sampleSize);
        Console.WriteLine($"{sample.Count} programs of {programs.Count}, {sample.Select(p => p.Shader).Distinct().Count()} shaders");
        var run = new IdentityCommand(outDir);
        for (int i = 0; i < sample.Count; i++)
            run.AddProgram(sample[i], i.ToString(CultureInfo.InvariantCulture));
        run.WriteSummaries();
        Console.WriteLine($"{run._failed.Count} edits threw as a whole");
        return 0;
    }

    // A sample that covers every shader: up to three programs of each, then every n-th of the rest.
    private static List<ProofProgram> Sample(List<ProofProgram> programs, int size)
    {
        var chosen = new HashSet<ProofProgram>();
        foreach (var group in programs.GroupBy(p => p.Shader))
        {
            var list = group.ToList();
            foreach (int i in new[] { 0, list.Count / 2, list.Count - 1 })
                chosen.Add(list[i]);
        }
        var rest = programs.Where(p => !chosen.Contains(p)).ToList();
        int need = size - chosen.Count;
        for (int k = 0; k < need && rest.Count > 0; k++)
            chosen.Add(rest[(int)((long)k * rest.Count / need)]);
        return programs.Where(chosen.Contains).ToList();
    }

    private static IEnumerable<Value> AllValues(GraphProgram program) =>
        Enum.GetValues<ValueKind>().SelectMany(program.Values);

    // Replaces each value by itself (or by expression) and counts what happened.
    private static void ReplaceAll(IEnumerable<Value> values, Dictionary<string, int> tally, string expression = "{0}", bool firstUseOnly = false)
    {
        foreach (Value value in values.ToList())
        {
            try
            {
                if (!value.IsFloat)
                    Count(tally, "skipped: not float");
                else if (firstUseOnly && value.Uses.Count == 0)
                    Count(tally, "skipped: no use");
                else
                {
                    if (firstUseOnly)
                        value.Replace(value.Uses.Take(1).ToList(), expression);
                    else
                        value.Replace(expression);
                    Count(tally, "replaced");
                }
            }
            catch (EditException e)
            {
                Count(tally, "skipped: " + ReasonOf(e));
            }
        }
    }

    private static void Count(Dictionary<string, int> tally, string key) => tally[key] = tally.GetValueOrDefault(key) + 1;

    private static string ReasonOf(EditException e)
    {
        int at = e.Message.IndexOf("]: ", StringComparison.Ordinal);
        return at < 0 ? e.Message : e.Message.Substring(at + 3);
    }

    private void AddProgram(ProofProgram entry, string id)
    {
        var program = entry.Program;
        AddRow("base", entry.Source.Code.Write(), id, program);
        // The game's own code, to compare the rebuilt with.
        Directory.CreateDirectory(Path.Combine(_outDir, "game"));
        File.WriteAllBytes(Path.Combine(_outDir, "game", id + ".ms.dxbc"), program.Dxbc);
        File.WriteAllText(Path.Combine(_outDir, "game", id + ".hlsl"), "");
        foreach (var (name, edit) in Batches)
        {
            try
            {
                var tally = new Dictionary<string, int>();
                var set = new EditSet("proof", entry.Shader).Edit(p => true, p => edit(p, tally));
                string hlsl = set.Apply(new[] { entry.Source }).Single().Hlsl;
                foreach (var pair in tally)
                    _tallies[name][pair.Key] = _tallies[name].GetValueOrDefault(pair.Key) + pair.Value;
                AddRow(name, hlsl, id, program);
            }
            catch (EditException e)
            {
                _failed.Add($"{id}\t{name}\t{e.Message}");
            }
        }
    }

    private void AddRow(string directory, string hlsl, string id, ShaderProgram program)
    {
        Directory.CreateDirectory(Path.Combine(_outDir, directory));
        File.WriteAllText(Path.Combine(_outDir, directory, id + ".hlsl"), hlsl);
        var row = VariantRow.Of(id, program);
        row.Tiers = "";
        _rows[directory].Add(row.ToString());
    }

    private void WriteSummaries()
    {
        foreach (var (directory, rows) in _rows)
            File.WriteAllLines(Path.Combine(_outDir, directory, "variants.tsv"), rows);
        File.WriteAllLines(Path.Combine(_outDir, "game", "variants.tsv"), new[] { VariantRow.Header });
        File.WriteAllLines(Path.Combine(_outDir, "failed.tsv"), _failed);
        var text = new StringBuilder();
        foreach (var (name, tally) in _tallies)
        {
            text.AppendLine(name);
            foreach (var pair in tally.OrderByDescending(p => p.Value))
                text.AppendLine($"    {pair.Value}\t{pair.Key}");
        }
        File.WriteAllText(Path.Combine(_outDir, "tally.txt"), text.ToString());
    }
}
