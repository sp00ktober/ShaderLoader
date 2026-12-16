using ShaderLoader.Decompile;

namespace ShaderLoader.Edits;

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

    private static ulong Of(Sum s) => Sequence(s.Terms.SelectMany(t => new[] { t.Key, (ulong)System.BitConverter.DoubleToInt64Bits(Math.Round(t.Value, 5)) }));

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
        Graph g = GraphBuilder.Build(code);
        var hash = loose ? Loosely(g) : Hashes(g);
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>();
        var discards = new List<ulong>();
        foreach (Edge e in g.Sinks)
        {
            if (e.Sink == SinkKind.Discard)
            {
                discards.Add(Mix(hash[e.From], 7));
                continue;
            }
            int k = counts.TryGetValue(e.SinkName, out int c) ? c : 0;
            counts[e.SinkName] = k + 1;
            result[$"{e.SinkName}.{k}"] = hash[e.From].ToString("x16");
        }
        discards.Sort();
        result["discard"] = Sequence(discards).ToString("x16");
        return result;
    }

    private static Dictionary<Node, ulong> Loosely(Graph g)
    {
        var sums = new Dictionary<Node, Sum>();
        var hash = new Dictionary<Node, ulong>();
        foreach (Node n in g.Nodes)
        {
            Sum s;
            var a = n.Args.Select(x => sums[x]).ToList();
            switch (n.Kind)
            {
                case ValueKind.Constant when n.Type == null || n.Type == DxbcToHlsl.T.F:
                    s = Constant(System.BitConverter.ToSingle(System.BitConverter.GetBytes(n.Bits), 0));
                    break;
                case ValueKind.Neg when n.Type == DxbcToHlsl.T.F:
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
                    for (int i = 0; i < n.ArgsA; i++)
                    {
                        s = Add(s, Multiply(a[i], a[n.ArgsA + i]));
                    }
                    break;
                }
                default:
                    if (n.Kind == ValueKind.Op && n.Op == "rcp")
                    {
                        s = Atom(Sequence(new[] { Text("rcp"), Of(a[0]) }));
                        break;
                    }
                    // Anything else is an atom of its own kind and what it is computed from.
                    ulong h = Mix(Mix(Mix(14695981039346656037UL, (ulong)n.Kind), Text(n.Op)), Mix(Text(n.Name), (ulong)(n.Comp + 1)));
                    if (n.Kind == ValueKind.Constant)
                    {
                        h = Mix(h, n.Bits);
                    }
                    var parts = a.Select(Of).ToList();
                    if (n.Kind == ValueKind.Add || n.Kind == ValueKind.Mul || Commutative.Contains(n.Op))
                    {
                        parts.Sort();
                    }
                    s = Atom(Mix(h, Sequence(parts)));
                    break;
            }
            sums[n] = s;
            hash[n] = Of(s);
        }
        return hash;
    }

    private static Dictionary<Node, ulong> Hashes(Graph g)
    {
        var hash = new Dictionary<Node, ulong>();
        foreach (Node n in g.Nodes)
        {
            var args = n.Args.Select(a => hash[a]).ToList();
            ulong h = Mix(Mix(Mix(14695981039346656037UL, (ulong)n.Kind), Text(n.Op)), Mix(Text(n.Name), (ulong)(n.Comp + 1)));
            if (n.Kind == ValueKind.Constant)
            {
                h = Mix(h, n.Bits);
            }
            if (n.Kind == ValueKind.Dot)
            {
                // The two sides are symmetric; each side keeps its order.
                ulong a = Sequence(args.Take(n.ArgsA)), b = Sequence(args.Skip(n.ArgsA));
                h = Mix(h, Math.Min(a, b));
                h = Mix(h, Math.Max(a, b));
            }
            else
            {
                if (n.Kind == ValueKind.Add || n.Kind == ValueKind.Mul || Commutative.Contains(n.Op))
                {
                    args.Sort();
                }
                h = Mix(h, Sequence(args));
            }
            hash[n] = h;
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
                bool close = x == y || (double.IsNaN(x) && double.IsNaN(y)) || Math.Abs(x - y) <= 1e-4 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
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

    // Values of nodes on one input, to find where two programs part: the nodes of each whose value no node of the other has.
    public static string Values(DxbcToHlsl a, DxbcToHlsl b, int seed)
    {
        var lines = new List<string>();
        var vs = new[] { Evaluator.Nodes(GraphBuilder.Build(a), seed), Evaluator.Nodes(GraphBuilder.Build(b), seed) };
        for (int k = 0; k < 2; k++)
        {
            var other = new HashSet<double>(vs[1 - k].Select(x => Math.Round(x.Value, 4)));
            int shown = 0;
            foreach (var kv in vs[k])
            {
                if (!other.Contains(Math.Round(kv.Value, 4)) && shown++ < 6)
                {
                    lines.Add($"{(k == 0 ? "game" : "edited")} {kv.Key.Id}: {kv.Value:G6} = {Text(kv.Key, 6)}");
                }
            }
        }
        return string.Join("\n", lines);
    }

    // The first values of each program that the other does not compute (by the loose digest) whose operands it does.
    public static string Novel(DxbcToHlsl a, DxbcToHlsl b)
    {
        Graph ga = GraphBuilder.Build(a), gb = GraphBuilder.Build(b);
        var ha = Loosely(ga);
        var hb = Loosely(gb);
        var sa = new HashSet<ulong>(ha.Values);
        var sb = new HashSet<ulong>(hb.Values);
        var lines = new List<string>();
        foreach (var (g, h, other, name) in new[] { (ga, ha, sb, "game"), (gb, hb, sa, "edited") })
        {
            int shown = 0;
            foreach (Node n in g.Nodes.Where(n => !other.Contains(h[n]) && n.Args.All(x => other.Contains(h[x]))))
            {
                lines.Add($"{name}: {Text(n, 2)}");
                if (++shown == 3)
                {
                    break;
                }
            }
        }
        return string.Join("\n", lines);
    }

    // The first place where two compiles' expressions of an output component differ, as text of both.
    public static string Where(DxbcToHlsl a, DxbcToHlsl b, string sink)
    {
        (Node root, Dictionary<Node, ulong> hash) Find(DxbcToHlsl code)
        {
            Graph g = GraphBuilder.Build(code);
            var h = Hashes(g);
            var counts = new Dictionary<string, int>();
            foreach (Edge e in g.Sinks.Where(e => e.Sink == SinkKind.Output))
            {
                int k = counts.TryGetValue(e.SinkName, out int c) ? c : 0;
                counts[e.SinkName] = k + 1;
                if ($"{e.SinkName}.{k}" == sink)
                {
                    return (e.From, h);
                }
            }
            return (null, h);
        }
        var (ra, ha) = Find(a);
        var (rb, hb) = Find(b);
        if (ra == null || rb == null)
        {
            return "(output missing)";
        }
        Node x = ra, y = rb;
        while (true)
        {
            var rx = Ordered(x, ha);
            var ry = Ordered(y, hb);
            // What both have is the same; what is left of each is where they differ.
            foreach (Node n in rx.ToList())
            {
                Node match = ry.FirstOrDefault(m => hb[m] == ha[n]);
                if (match != null)
                {
                    rx.Remove(n);
                    ry.Remove(match);
                }
            }
            if (rx.Count != ry.Count || rx.Count == 0 || x.Kind != y.Kind || x.Op != y.Op)
            {
                return Text(x, 3) + "\n   vs\n" + Text(y, 3);
            }
            x = rx[0];
            y = ry[0];
        }
    }

    private static List<Node> Ordered(Node n, Dictionary<Node, ulong> hash)
    {
        var args = n.Args.ToList();
        if (n.Kind == ValueKind.Add || n.Kind == ValueKind.Mul || Commutative.Contains(n.Op))
        {
            args = args.OrderBy(a => hash[a]).ToList();
        }
        return args;
    }

    // The expression of one output component as text, to see where two compiles differ.
    public static string Tree(DxbcToHlsl code, string sink, int depth)
    {
        Graph g = GraphBuilder.Build(code);
        var counts = new Dictionary<string, int>();
        foreach (Edge e in g.Sinks.Where(e => e.Sink == SinkKind.Output))
        {
            int k = counts.TryGetValue(e.SinkName, out int c) ? c : 0;
            counts[e.SinkName] = k + 1;
            if ($"{e.SinkName}.{k}" == sink)
            {
                return Text(e.From, depth);
            }
        }
        return "(no such output)";
    }

    private static string Text(Node n, int depth)
    {
        string head = n.Kind == ValueKind.Constant ? System.BitConverter.ToSingle(System.BitConverter.GetBytes(n.Bits), 0).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : n.Kind == ValueKind.Input || n.Kind == ValueKind.Interpolant ? $"{n.Name}[{n.Comp}]"
            : n.Kind == ValueKind.Op || n.Kind == ValueKind.Texture ? $"{n.Op}{(n.Name.Length > 0 ? ":" + n.Name : "")}{(n.Kind == ValueKind.Texture ? "." + n.Comp : "")}"
            : n.Kind.ToString();
        if (n.Args.Length == 0 || depth == 0)
        {
            return n.Args.Length == 0 ? head : head + "(...)";
        }
        return head + "(" + string.Join(", ", n.Args.Select(a => Text(a, depth - 1))) + ")";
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
