using ShaderLoader.Decompile;
using ShaderLoader.Edits;

namespace ShaderLoader.Proof;

// A digest of what a program computes, independent of instruction order, registers, and how components are grouped into
// instructions: one hash per output component, and one of all discards. Two compiles of the same computation have the same
// digest; a changed computation has another.
public static class Equivalence
{
    private static readonly HashSet<string> Commutative = new HashSet<string>
    {
        "min", "max", "imin", "imax", "umin", "umax", "and", "or", "xor", "iadd", "imul", "umul", "eq", "ne", "ieq", "ine",
    };

    // The digest of what is computed up to what a compiler may do to float expressions: reassociate sums, reorder
    // products, write a dot product as a sum of products, divide as multiplying by the reciprocal, and drop x * 1,
    // x + 0, and x * 0 (it makes the product zero even for infinities and NaNs).
    public static SortedDictionary<string, string> Loose(DxbcToHlsl code) => Digest(code, true);

    public static SortedDictionary<string, string> Digest(DxbcToHlsl code) => Digest(code, false);

    private sealed class Sum
    {
        // The terms: the hash of a product's non-constant factors to its constant factor.
        public readonly SortedDictionary<ulong, double> Terms = new SortedDictionary<ulong, double>();
    }

    private static readonly ulong One = Text("one");

    private static Sum Constant(double value)
    {
        var s = new Sum();
        if (value != 0)
        {
            s.Terms[One] = value;
        }
        return s;
    }

    private static Sum Add(Sum a, Sum b)
    {
        var s = new Sum();
        foreach (var t in a.Terms.Concat(b.Terms))
        {
            s.Terms[t.Key] = (s.Terms.TryGetValue(t.Key, out double c) ? c : 0) + t.Value;
        }
        foreach (ulong k in s.Terms.Where(t => Math.Abs(t.Value) < 1e-12).Select(t => t.Key).ToList())
        {
            s.Terms.Remove(k);
        }
        return s;
    }

    private static Sum Scale(Sum a, double k)
    {
        var s = new Sum();
        foreach (var t in a.Terms)
        {
            s.Terms[t.Key] = t.Value * k;
        }
        return s;
    }

    private static ulong Of(Sum s) => Sequence(s.Terms.SelectMany(t => new[] { t.Key, (ulong)BitConverter.DoubleToInt64Bits(Math.Round(t.Value, 5)) }));

    // A product of sums: a single term of each multiplies out (their constants multiply, their factors join); a sum with
    // several terms stays one factor.
    private static Sum Multiply(Sum a, Sum b)
    {
        if (a.Terms.Count == 0 || b.Terms.Count == 0)
        {
            return new Sum();
        }
        var s = new Sum();
        if (a.Terms.Count == 1 && b.Terms.Count == 1)
        {
            var x = a.Terms.First();
            var y = b.Terms.First();
            s.Terms[x.Key == One ? y.Key : y.Key == One ? x.Key : Sequence(new[] { Math.Min(x.Key, y.Key), Math.Max(x.Key, y.Key) })] = x.Value * y.Value;
            return s;
        }
        ulong[] f = { Of(a), Of(b) };
        Array.Sort(f);
        s.Terms[Sequence(f.Concat(new[] { Text("product") }))] = 1;
        return s;
    }

    private static Sum Atom(ulong h) => new Sum { Terms = { [h] = 1 } };

    private static SortedDictionary<string, string> Digest(DxbcToHlsl code, bool loose)
    {
        Graph graph = GraphBuilder.Build(code);
        var hash = loose ? Loosely(graph) : Hashes(graph);
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>();
        var discards = new List<ulong>();
        foreach (Edge edge in graph.Sinks)
        {
            if (edge.Sink == SinkKind.Discard)
            {
                discards.Add(Mix(hash[edge.From], 7));
                continue;
            }
            int k = counts.TryGetValue(edge.SinkName, out int c) ? c : 0;
            counts[edge.SinkName] = k + 1;
            result[$"{edge.SinkName}.{k}"] = hash[edge.From].ToString("x16");
        }
        discards.Sort();
        result["discard"] = Sequence(discards).ToString("x16");
        return result;
    }

    private static Dictionary<Node, ulong> Loosely(Graph graph)
    {
        var sums = new Dictionary<Node, Sum>();
        var hash = new Dictionary<Node, ulong>();
        foreach (Node node in graph.Nodes)
        {
            Sum s;
            var a = node.Args.Select(x => sums[x]).ToList();
            switch (node.Kind)
            {
                case ValueKind.Constant when node.Type == null || node.Type == ScalarType.Float:
                    s = Constant(BitConverter.ToSingle(BitConverter.GetBytes(node.Bits), 0));
                    break;
                case ValueKind.Neg when node.Type == ScalarType.Float:
                    s = Scale(a[0], -1);
                    break;
                case ValueKind.Add:
                    s = Add(a[0], a[1]);
                    break;
                case ValueKind.Mul:
                    s = Multiply(a[0], a[1]);
                    break;
                case ValueKind.Div:
                    s = Multiply(a[0], Atom(Sequence(new[] { Text("rcp"), Of(a[1]) })));
                    break;
                case ValueKind.Dot:
                {
                    s = new Sum();
                    for (int i = 0; i < node.FirstSideCount; i++)
                    {
                        s = Add(s, Multiply(a[i], a[node.FirstSideCount + i]));
                    }
                    break;
                }
                default:
                    if (node.Kind == ValueKind.Op && node.Operation == "rcp")
                    {
                        s = Atom(Sequence(new[] { Text("rcp"), Of(a[0]) }));
                        break;
                    }
                    // Anything else is an atom of its own kind and what it is computed from.
                    ulong h = Mix(Mix(Mix(14695981039346656037UL, (ulong)node.Kind), Text(node.Operation)), Mix(Text(node.Name), (ulong)(node.Component + 1)));
                    if (node.Kind == ValueKind.Constant)
                    {
                        h = Mix(h, node.Bits);
                    }
                    var parts = a.Select(Of).ToList();
                    if (node.Kind == ValueKind.Add || node.Kind == ValueKind.Mul || Commutative.Contains(node.Operation))
                    {
                        parts.Sort();
                    }
                    s = Atom(Mix(h, Sequence(parts)));
                    break;
            }
            sums[node] = s;
            hash[node] = Of(s);
        }
        return hash;
    }

    private static Dictionary<Node, ulong> Hashes(Graph graph)
    {
        var hash = new Dictionary<Node, ulong>();
        foreach (Node node in graph.Nodes)
        {
            var args = node.Args.Select(a => hash[a]).ToList();
            ulong h = Mix(Mix(Mix(14695981039346656037UL, (ulong)node.Kind), Text(node.Operation)), Mix(Text(node.Name), (ulong)(node.Component + 1)));
            if (node.Kind == ValueKind.Constant)
            {
                h = Mix(h, node.Bits);
            }
            if (node.Kind == ValueKind.Dot)
            {
                // The two sides are symmetric; each side keeps its order.
                ulong a = Sequence(args.Take(node.FirstSideCount)), b = Sequence(args.Skip(node.FirstSideCount));
                h = Mix(h, Math.Min(a, b));
                h = Mix(h, Math.Max(a, b));
            }
            else
            {
                if (node.Kind == ValueKind.Add || node.Kind == ValueKind.Mul || Commutative.Contains(node.Operation))
                {
                    args.Sort();
                }
                h = Mix(h, Sequence(args));
            }
            hash[node] = h;
        }
        return hash;
    }

    // Whether two programs give the same outputs, within float rounding, on made-up inputs. The reason when not.
    public static bool Agree(DxbcToHlsl a, DxbcToHlsl b, int trials, out string why)
    {
        Graph ga = GraphBuilder.Build(a), gb = GraphBuilder.Build(b);
        for (int seed = 1; seed <= trials; seed++)
        {
            var ra = Evaluator.Run(ga, seed, out bool ua);
            var rb = Evaluator.Run(gb, seed, out bool ub);
            if (ua || ub)
            {
                why = "an instruction the evaluator lacks";
                return false;
            }
            foreach (string key in ra.Keys.Union(rb.Keys))
            {
                if (!ra.TryGetValue(key, out double x) || !rb.TryGetValue(key, out double y))
                {
                    why = $"{key} missing in one";
                    return false;
                }
                bool close = x == y || (double.IsNaN(x) && double.IsNaN(y)) || Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
                if (!close)
                {
                    why = $"{key} on input {seed}: {x:G6} vs {y:G6}";
                    return false;
                }
            }
        }
        why = "";
        return true;
    }

    private static ulong Mix(ulong h, ulong x) => (h ^ (x + 0x9e3779b97f4a7c15UL + (h << 6) + (h >> 2))) * 1099511628211UL;

    private static ulong Sequence(IEnumerable<ulong> items)
    {
        ulong h = 1469598103934665603UL;
        foreach (ulong x in items)
        {
            h = Mix(h, x);
        }
        return h;
    }

    private static ulong Text(string s)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in s)
        {
            h = (h ^ c) * 1099511628211UL;
        }
        return h;
    }
}
