using ShaderLoader.Decompile;
using T = ShaderLoader.Decompile.DxbcToHlsl.T;

namespace ShaderLoader.Edits;

public enum Stage { Vertex, Pixel }

// Which program of a shader: what an edit's filter looks at.
public class ProgramInfo
{
    internal ProgramInfo(string shader, ShaderProgram program)
    {
        Shader = shader;
        Blob = program.Index;
        PassIndex = program.Pass;
        PassName = program.PassName ?? "";
        LightMode = program.LightMode ?? "";
        Stage = program.Stage == "vs" ? Stage.Vertex : Stage.Pixel;
        Keywords = program.Keywords ?? new string[0];
    }

    public string Shader { get; }

    // The program's entry in the shader's blob.
    public int Blob { get; }
    public int PassIndex { get; }
    public string PassName { get; }
    public string LightMode { get; }
    public Stage Stage { get; }
    public IReadOnlyList<string> Keywords { get; }

    // The program is of this stage and light mode (null: any) and has at least these keywords.
    public bool Is(Stage stage, string lightMode = null, params string[] keywords) =>
        Stage == stage
        && (lightMode == null || string.Equals(lightMode, LightMode, StringComparison.OrdinalIgnoreCase))
        && keywords.All(k => Keywords.Contains(k, StringComparer.OrdinalIgnoreCase));

    // Names the program in an error message.
    public string Describe => $"shader '{Shader}', pass {PassIndex} '{PassName}' ({LightMode}), {(Stage == Stage.Pixel ? "pixel" : "vertex")}, keywords [{string.Join(" ", Keywords)}]";
}

// One program of a game shader as a graph of scalar values: what an edit queries and replaces.
public sealed class Program : ProgramInfo
{
    internal readonly Graph G;
    internal readonly DxbcToHlsl Code;
    internal readonly EditPlan Plan;
    internal readonly ShaderProgram Source;

    private Program(ProgramInfo info, ShaderProgram source, Graph graph, DxbcToHlsl code, EditPlan plan)
        : base(info.Shader, source)
    {
        Source = source;
        G = graph;
        Code = code;
        Plan = plan;
        plan.Owner = this;
    }

    internal static Program Create(ProgramInfo info, SourceProgram source, EditPlan plan)
    {
        Graph graph;
        try
        {
            graph = GraphBuilder.Build(source.Code);
        }
        catch (NotSupportedException e)
        {
            throw new EditException($"{info.Describe}: no graph: {e.Message}");
        }
        return new Program(info, source.Program, graph, source.Code, plan);
    }

    // A copy with the same edits so far, to edit further.
    internal Program Clone() => new Program(this, Source, G, Code, Plan.Clone());

    internal EditException Fail(string message) => new EditException($"{Describe}: {message}");

    // The HLSL of the program with its edits.
    internal string Write()
    {
        Plan.Seal();
        return Code.Write(Plan);
    }

    internal Value Wrap(params Node[] nodes) => new Value(this, nodes);

    internal void Scalar(Value v, string what)
    {
        if (v.Count != 1)
        {
            throw Fail($"{what} takes one scalar, the value has {v.Count} (index it first)");
        }
    }

    // See Value.Again.
    internal string Again(Node v, Node from, string expr)
    {
        var reaches = new Dictionary<Node, bool>();
        bool Reaches(Node n)
        {
            if (!reaches.TryGetValue(n, out bool r))
            {
                r = n == from || n.Args.Any(Reaches);
                reaches[n] = r;
            }
            return r;
        }
        if (!Reaches(v))
        {
            throw Fail($"Again: the value ({Name(v)}) does not depend on the value to replace ({Name(from)})");
        }
        string Text(Node n)
        {
            if (n == from)
            {
                return "(" + expr + ")";
            }
            if (!Reaches(n))
            {
                if (n.Kind == ValueKind.Constant)
                {
                    return ConstantText(n.Bits);
                }
                throw Fail($"Again: {Name(n)} is not a constant, only constants may meet the value to replace");
            }
            string[] a = n.Args.Select(Text).ToArray();
            switch (n.Kind)
            {
                case ValueKind.Add when a.Length == 2: return $"({a[0]} + {a[1]})";
                case ValueKind.Mul when a.Length == 2: return $"({a[0]} * {a[1]})";
                case ValueKind.Div when a.Length == 2: return $"({a[0]} / {a[1]})";
                case ValueKind.Neg: return $"(-{a[0]})";
                case ValueKind.Abs: return $"abs({a[0]})";
                case ValueKind.Saturate: return $"saturate({a[0]})";
                case ValueKind.Op when n.Type == T.F && a.Length == 2 && (n.Op == "min" || n.Op == "max"): return $"{n.Op}({a[0]}, {a[1]})";
                default: throw Fail($"Again: {Name(n)} is not float arithmetic of add, mul, div, neg, abs, saturate, min or max");
            }
        }
        return Text(v);
    }

    private static string Name(Node n) => $"{n.Kind}{(n.Op.Length > 0 ? " " + n.Op : "")} #{n.Id}";

    // The float with exactly these bits.
    private static string ConstantText(uint bits)
    {
        float f = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
        if (float.IsNaN(f) || float.IsInfinity(f))
        {
            return $"asfloat(0x{bits:x8}u)";
        }
        string t = f.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        return t.IndexOfAny(new[] { '.', 'E' }) >= 0 ? t : t + ".0";
    }

    internal bool Live(Node n) => !Plan.IsZeroed(n);

    internal List<Node> Leaf(string name) =>
        G.Nodes.Where(n => (n.Kind == ValueKind.Input || n.Kind == ValueKind.Interpolant) && n.Name == name && Live(n)).ToList();

    // ---- Queries

    // Every value of this kind.
    public Found<Value> Values(ValueKind kind) => new Found<Value>(this, $"Values({kind})", G.Nodes.Where(n => n.Kind == kind && Live(n)).Select(n => Wrap(n)));

    // The stage input of this semantic (case ignored), all its components: also one the game's code does not read, such
    // as SV_POSITION. Throws when the program has no such input.
    public Value Interpolant(string semantic)
    {
        var element = Code.InputOf(semantic);
        if (element == null)
        {
            throw Fail($"Interpolant(\"{semantic}\"): the program has no such stage input");
        }
        var nodes = new List<Node>();
        for (int comp = 0; comp < 4; comp++)
        {
            if ((element.Mask >> comp & 1) == 0)
            {
                continue;
            }
            Node n = G.Nodes.FirstOrDefault(x => x.Kind == ValueKind.Interpolant && x.Name == element.Semantic && x.Comp == comp);
            if (n == null && !G.Unread.TryGetValue((element.Semantic, comp), out n))
            {
                n = new Node
                {
                    Id = G.Nodes.Count + G.Unread.Count,
                    Kind = ValueKind.Interpolant,
                    Name = element.Semantic,
                    Comp = comp,
                    Inst = -1,
                    Type = element.SysValue == 9 || element.Format == 1 ? DxbcToHlsl.T.U : element.Format == 2 ? DxbcToHlsl.T.I : DxbcToHlsl.T.F,
                };
                n.Homes.Add(new Home { Inst = -1, Kind = 'v', Reg = element.Register, Comp = comp });
                G.Unread[(element.Semantic, comp)] = n;
            }
            nodes.Add(n);
        }
        return Wrap(nodes.ToArray());
    }

    // The number of scalar values of the graph.
    public int ValueCount => G.Nodes.Count;

    // Every dot product with input as one side.
    public Found<DotMatch> Dots(string input)
    {
        var found = new List<DotMatch>();
        foreach (Node d in G.Nodes.Where(n => n.Kind == ValueKind.Dot))
        {
            Node[] a = d.Args.Take(d.ArgsA).ToArray(), b = d.Args.Skip(d.ArgsA).ToArray();
            Node[] other = a.All(n => IsInput(n, input)) ? b : b.All(n => IsInput(n, input)) ? a : null;
            if (other != null)
            {
                found.Add(new DotMatch(this, d, StoredOf(d), other));
            }
        }
        return new Found<DotMatch>(this, $"Dots(\"{input}\")", found);
    }

    // Every value multiplied by input (a product that has one of its reads as an operand).
    public Found<Value> Factors(string input)
    {
        var found = new List<Node>();
        foreach (Node m in G.Nodes.Where(n => n.Kind == ValueKind.Mul && n.Args.Length == 2))
        {
            for (int i = 0; i < 2; i++)
            {
                Node arg = m.Args[i].Kind == ValueKind.Neg ? m.Args[i].Args[0] : m.Args[i];
                if (IsInput(arg, input) && !found.Contains(m.Args[1 - i]))
                {
                    found.Add(m.Args[1 - i]);
                }
            }
        }
        return new Found<Value>(this, $"Factors(\"{input}\")", found.Select(n => Wrap(n)));
    }

    private bool IsInput(Node n, string name) => n.Kind == ValueKind.Input && n.Name == name && Live(n);

    // The value an instruction stores of a dot: after its sign and saturation.
    private static Node StoredOf(Node dot)
    {
        Node n = dot;
        while (n.Uses.Count == 1 && n.Uses[0].To != null && n.Uses[0].Site.Kind == SiteKind.Stage
            && (n.Uses[0].To.Kind == ValueKind.Neg || n.Uses[0].To.Kind == ValueKind.Saturate))
        {
            n = n.Uses[0].To;
        }
        return n;
    }

    internal IReadOnlyList<string> LeavesOf(IEnumerable<Node> nodes)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<Node>();
        var stack = new Stack<Node>(nodes);
        while (stack.Count > 0)
        {
            Node n = stack.Pop();
            if (!seen.Add(n) || !Live(n))
            {
                continue;
            }
            if (n.Name.Length > 0 && n.Kind != ValueKind.Constant)
            {
                names.Add(n.Name);
            }
            foreach (Node a in n.Args)
            {
                stack.Push(a);
            }
        }
        return names.ToList();
    }

    internal bool IsInterpolant(Node n) =>
        n.Kind == ValueKind.Interpolant || (n.Kind == ValueKind.Neg && IsInterpolant(n.Args[0]));

    private HashSet<Node> Downstream(IEnumerable<Node> from)
    {
        var seen = new HashSet<Node>();
        var stack = new Stack<Node>(from);
        while (stack.Count > 0)
        {
            Node n = stack.Pop();
            if (!seen.Add(n))
            {
                continue;
            }
            foreach (Edge e in n.Uses)
            {
                if (e.To != null)
                {
                    stack.Push(e.To);
                }
            }
        }
        return seen;
    }

    // Whether every value of to is, or is computed from, a value of from.
    internal bool Reaches(IEnumerable<Node> from, IEnumerable<Node> to) => to.All(Downstream(from).Contains);

    // The first values that depend on both sets of values, and how they combine them.
    internal Found<Join> Joins(IEnumerable<Node> a, IEnumerable<Node> b, string query)
    {
        var both = Downstream(a);
        both.IntersectWith(Downstream(b));
        var first = both.Where(n => !n.Args.Any(both.Contains)).OrderBy(n => n.Id);
        return new Found<Join>(this, query, first.Select(n => new Join
        {
            Value = Wrap(n),
            How = n.Kind == ValueKind.Mul || n.Kind == ValueKind.Div ? JoinKind.Scale : JoinKind.Mix,
        }));
    }

    // All first joins are products or quotients; false when there are none. Throws when some are and some are not.
    internal bool Scales(Found<Join> joins)
    {
        int scale = joins.Count(j => j.How == JoinKind.Scale);
        if (scale > 0 && scale < joins.Count)
        {
            throw Fail($"{joins.Query}: {scale} of {joins.Count} joins scale, the others do not");
        }
        return scale > 0;
    }

    // ---- Replacements

    // Every read of a constant buffer member gives expr.
    public void Read(string input, string expr) => Plan.ReadMember(input, expr);

    // Members read zero and textures sample zero; a name the program lacks is skipped.
    public void Zero(params string[] names) => Plan.Zero(names);

    // main() runs this statement instead of run().
    public void Entry(string hlsl) => Plan.SetEntry(hlsl);

    // Throws unless every path from these inputs to an output or a discard passes a replaced value.
    public void Covers(params string[] inputs)
    {
        var seeds = inputs.SelectMany(Leaf).Where(n => !Plan.IsReplaced(n)).ToList();
        var seen = new HashSet<Node>(seeds);
        var stack = new Stack<Node>(seeds);
        int outputs = 0, discards = 0;
        while (stack.Count > 0)
        {
            Node n = stack.Pop();
            foreach (Edge e in n.Uses)
            {
                if (Plan.IsReplaced(e))
                {
                    continue;
                }
                if (e.To == null)
                {
                    if (e.Sink == SinkKind.Discard)
                    {
                        discards++;
                    }
                    else
                    {
                        outputs++;
                    }
                }
                else if (!Plan.IsReplaced(e.To) && seen.Add(e.To))
                {
                    stack.Push(e.To);
                }
            }
        }
        if (outputs + discards > 0)
        {
            throw Fail($"Covers({string.Join(", ", inputs.Select(i => "\"" + i + "\""))}): {outputs} output components and {discards} discards still depend on them without a replaced value");
        }
    }
}
