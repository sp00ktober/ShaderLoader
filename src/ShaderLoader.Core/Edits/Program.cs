using ShaderLoader.Decompile;

namespace ShaderLoader.Edits;

public enum Stage { Vertex, Pixel }

// Which program of a shader: what an edit's filter looks at.
public class ProgramInfo
{
    internal ProgramInfo(string shader, ShaderProgram program)
    {
        Shader = shader;
        PassIndex = program.Pass;
        PassName = program.PassName ?? "";
        LightMode = program.LightMode ?? "";
        Stage = program.Stage == "vs" ? Stage.Vertex : Stage.Pixel;
        Keywords = program.Keywords ?? Array.Empty<string>();
    }

    public string Shader { get; }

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
    internal string Description => $"shader '{Shader}', pass {PassIndex} '{PassName}' ({LightMode}), {(Stage == Stage.Pixel ? "pixel" : "vertex")}, keywords [{string.Join(" ", Keywords)}]";
}

// One program of a game shader as a graph of scalar values: what an edit queries and replaces.
public sealed class Program : ProgramInfo
{
    internal readonly Graph Graph;
    internal readonly DxbcToHlsl Code;
    internal readonly EditPlan Plan;
    internal readonly ShaderProgram Source;

    private Program(ProgramInfo info, ShaderProgram source, Graph graph, DxbcToHlsl code, EditPlan plan)
        : base(info.Shader, source)
    {
        Source = source;
        Graph = graph;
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
            throw new EditException($"{info.Description}: no graph: {e.Message}");
        }
        return new Program(info, source.Program, graph, source.Code, plan);
    }

    // A copy with the same edits so far, to edit further.
    internal Program Clone() => new Program(this, Source, Graph, Code, Plan.Clone());

    // The exception to throw for an edit that does not fit: the message says which program it was.
    public EditException Fail(string message) => new EditException($"{Description}: {message}");

    // The HLSL of the program with its edits.
    internal string Write()
    {
        Plan.Seal();
        return Code.Write(Plan);
    }

    internal Value ValueOf(params Node[] nodes) => new Value(this, nodes);

    internal void RequireScalar(Value value, string what)
    {
        if (value.Count != 1)
        {
            throw Fail($"{what} takes one scalar, the value has {value.Count} (index it first)");
        }
    }

    internal bool IsLive(Node node) => !Plan.IsZeroed(node);

    internal List<Node> LeavesNamed(string name) =>
        Graph.Nodes.Where(n => (n.Kind == ValueKind.Input || n.Kind == ValueKind.Interpolant) && n.Name == name && IsLive(n)).ToList();

    // ---- Queries

    // Every value of this kind.
    public Found<Value> Values(ValueKind kind) => new Found<Value>(this, $"Values({kind})", Graph.Nodes.Where(n => n.Kind == kind && IsLive(n)).Select(n => ValueOf(n)));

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
        for (int component = 0; component < 4; component++)
        {
            if (!element.HasComponent(component))
            {
                continue;
            }
            Node node = Graph.Nodes.FirstOrDefault(x => x.Kind == ValueKind.Interpolant && x.Name == element.Semantic && x.Component == component);
            if (node == null && !Graph.Unread.TryGetValue((element.Semantic, component), out node))
            {
                node = GraphBuilder.StageInputNode(Graph.Nodes.Count + Graph.Unread.Count, element, component);
                Graph.Unread[(element.Semantic, component)] = node;
            }
            nodes.Add(node);
        }
        return ValueOf(nodes.ToArray());
    }

    // The number of scalar values of the graph.
    public int ValueCount => Graph.Nodes.Count;

    // Every dot product with input as one side.
    public Found<DotMatch> Dots(string input)
    {
        var found = new List<DotMatch>();
        foreach (Node dot in Graph.Nodes.Where(n => n.Kind == ValueKind.Dot))
        {
            Node[] firstSide = dot.Args.Take(dot.FirstSideCount).ToArray(), secondSide = dot.Args.Skip(dot.FirstSideCount).ToArray();
            Node[] other = firstSide.All(n => IsInput(n, input)) ? secondSide : secondSide.All(n => IsInput(n, input)) ? firstSide : null;
            if (other != null)
            {
                found.Add(new DotMatch(this, dot, StoredOf(dot), other));
            }
        }
        return new Found<DotMatch>(this, $"Dots(\"{input}\")", found);
    }

    // Every value multiplied by input (a product that has one of its reads as an operand).
    public Found<Value> Factors(string input)
    {
        var found = new List<Node>();
        foreach (Node product in Graph.Nodes.Where(n => n.Kind == ValueKind.Mul && n.Args.Length == 2))
        {
            for (int i = 0; i < 2; i++)
            {
                Node factor = product.Args[i].Kind == ValueKind.Neg ? product.Args[i].Args[0] : product.Args[i];
                if (IsInput(factor, input) && !found.Contains(product.Args[1 - i]))
                {
                    found.Add(product.Args[1 - i]);
                }
            }
        }
        return new Found<Value>(this, $"Factors(\"{input}\")", found.Select(n => ValueOf(n)));
    }

    private bool IsInput(Node node, string name) => node.Kind == ValueKind.Input && node.Name == name && IsLive(node);

    // The value an instruction stores of a dot: after its sign and saturation.
    private static Node StoredOf(Node dot)
    {
        Node stored = dot;
        while (stored.Uses.Count == 1 && stored.Uses[0].To != null && stored.Uses[0].Site.Kind == SiteKind.Inner
            && (stored.Uses[0].To.Kind == ValueKind.Neg || stored.Uses[0].To.Kind == ValueKind.Saturate))
        {
            stored = stored.Uses[0].To;
        }
        return stored;
    }

    internal IReadOnlyList<string> LeavesOf(IEnumerable<Node> nodes)
    {
        var reached = Reachable(nodes, node => IsLive(node) ? node.Args : Array.Empty<Node>());
        return reached.Where(node => IsLive(node) && node.Name.Length > 0 && node.Kind != ValueKind.Constant)
            .Select(node => node.Name).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToList();
    }

    internal static bool IsInterpolant(Node node) =>
        node.Kind == ValueKind.Interpolant || (node.Kind == ValueKind.Neg && IsInterpolant(node.Args[0]));

    private static HashSet<Node> Downstream(IEnumerable<Node> from) =>
        Reachable(from, node => node.Uses.Where(edge => edge.To != null).Select(edge => edge.To));

    // The nodes that can be reached from the start by following next, the start included.
    private static HashSet<Node> Reachable(IEnumerable<Node> start, Func<Node, IEnumerable<Node>> next)
    {
        var seen = new HashSet<Node>();
        var pending = new Stack<Node>(start);
        while (pending.Count > 0)
        {
            Node node = pending.Pop();
            if (!seen.Add(node))
            {
                continue;
            }
            foreach (Node following in next(node))
            {
                pending.Push(following);
            }
        }
        return seen;
    }

    // Whether every value of to is, or is computed from, a value of from.
    internal static bool Reaches(IEnumerable<Node> from, IEnumerable<Node> to) => to.All(Downstream(from).Contains);

    // The first values that depend on both sets of values, and how they combine them.
    internal Found<Join> Joins(IEnumerable<Node> a, IEnumerable<Node> b, string query)
    {
        var both = Downstream(a);
        both.IntersectWith(Downstream(b));
        var first = both.Where(n => !n.Args.Any(both.Contains)).OrderBy(n => n.Id);
        return new Found<Join>(this, query, first.Select(n => new Join
        {
            Value = ValueOf(n),
            Kind = n.Kind == ValueKind.Mul || n.Kind == ValueKind.Div ? JoinKind.Scale : JoinKind.Mix,
        }));
    }

    // All first joins are products or quotients; false when there are none. Throws when some are and some are not.
    internal bool Scales(Found<Join> joins)
    {
        int scale = joins.Count(j => j.Kind == JoinKind.Scale);
        if (scale > 0 && scale < joins.Count)
        {
            throw Fail($"{joins.Query}: {scale} of {joins.Count} joins scale, the others do not");
        }
        return scale > 0;
    }

    // ---- Replacements

    // Every read of a constant buffer member gives expr.
    public void ReplaceInput(string input, string expr) => Plan.ReplaceInput(input, expr);

    // Members read zero and textures sample zero; a name the program lacks is skipped; a structured or raw buffer throws.
    public void Zero(params string[] names) => Plan.Zero(names);

    // main() runs this statement instead of run().
    public void Entry(string hlsl) => Plan.SetEntry(hlsl);

    // Throws unless every path from these inputs to an output or a discard passes a replaced value.
    public void RequireCovered(params string[] inputs)
    {
        var seeds = inputs.SelectMany(LeavesNamed).Where(n => !Plan.IsReplaced(n)).ToList();
        var seen = new HashSet<Node>(seeds);
        var stack = new Stack<Node>(seeds);
        int outputs = 0, discards = 0;
        while (stack.Count > 0)
        {
            Node node = stack.Pop();
            foreach (Edge edge in node.Uses)
            {
                if (Plan.IsReplaced(edge))
                {
                    continue;
                }
                if (edge.To == null)
                {
                    if (edge.Sink == SinkKind.Discard)
                    {
                        discards++;
                    }
                    else
                    {
                        outputs++;
                    }
                }
                else if (!Plan.IsReplaced(edge.To) && seen.Add(edge.To))
                {
                    stack.Push(edge.To);
                }
            }
        }
        if (outputs + discards > 0)
        {
            throw Fail($"RequireCovered({string.Join(", ", inputs.Select(i => "\"" + i + "\""))}): {outputs} output components and {discards} discards still depend on them without a replaced value");
        }
    }
}
