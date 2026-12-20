namespace ShaderLoader.Edits;

// How two values combine where they first meet: a product or quotient, or anything else.
public enum JoinKind { Scale, Mix }

// A set a query found. One and Exactly throw an EditException that names the program and the query when the count is
// not the expected one.
public sealed class Found<T> : IReadOnlyList<T>
{
    private readonly Program _program;
    private readonly List<T> _items;

    internal Found(Program program, string query, IEnumerable<T> items)
    {
        _program = program;
        Query = query;
        _items = items.ToList();
    }

    public string Query { get; }

    public int Count => _items.Count;

    public T this[int index] => _items[index];

    public T One() => Exactly(1)[0];

    public Found<T> Exactly(int count)
    {
        if (_items.Count != count)
        {
            throw _program.Fail($"{Query} found {_items.Count}, expected {count}");
        }
        return this;
    }

    public Found<T> Where(Func<T, bool> predicate) => new Found<T>(_program, Query + ".Where(...)", _items.Where(predicate));

    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

// Where two values first meet: a value that depends on both.
public sealed class Join
{
    public Value Value { get; internal set; }
    public JoinKind Kind { get; internal set; }
}

// An operand of a value or a sink: one value used by another, or by an output or a discard.
public sealed class Use
{
    internal readonly Program Program;
    internal readonly Edge Edge;

    internal Use(Program program, Edge edge)
    {
        Program = program;
        Edge = edge;
    }

    // The value that uses it (null for a sink).
    public Value User => Edge.To == null ? null : Program.ValueOf(Edge.To);

    public SinkKind Sink => Edge.Sink;

    public Found<Join> Joins(string input) => Program.Joins(UserNodes(), Program.LeavesNamed(input), $"use.Joins(\"{input}\")");

    public Found<Join> Joins(Value other) => Program.Joins(UserNodes(), other.Nodes, "use.Joins(value)");

    public bool Meets(string input) => Joins(input).Count > 0;

    public bool Scales(string input) => Program.Scales(Joins(input));

    // The user of this use is, or flows into, the value; a sink reaches nothing.
    public bool Reaches(Value other) => Edge.To != null && Program.Reaches(UserNodes(), other.Nodes);

    internal Node[] UserNodes() => Edge.To == null ? Array.Empty<Node>() : new[] { Edge.To };

    public override string ToString() => Edge.To == null ? $"use by {Edge.Sink}" : $"use {Edge.OperandIndex} of {Edge.To.Kind}";
}

// One scalar or the 2-4 scalars of a vector, in order.
public sealed class Value
{
    internal readonly Program Program;
    internal readonly Node[] Nodes;

    internal Value(Program program, Node[] nodes)
    {
        Program = program;
        Nodes = nodes;
    }

    public int Count => Nodes.Length;

    public Value this[int index] => new Value(Program, new[] { Nodes[index] });

    public ValueKind Kind => Nodes[0].Kind;

    // Where the value comes in the program's order of computation (of its first scalar).
    public int Order => Nodes[0].Id;

    // The game computes it as a float: only such values can be replaced.
    public bool IsFloat => Nodes.All(n => n.IsFloat);

    // The values computed directly from it; one value used twice by another gives two uses.
    public Found<Use> Uses => new Found<Use>(Program, "Uses", Nodes.SelectMany(n => n.Uses).Select(edge => new Use(Program, edge)));

    // The names of the inputs, stage inputs and textures it depends on.
    public IReadOnlyList<string> Leaves => Program.LeavesOf(Nodes);

    // It is a stage input, at most moved or negated.
    public bool IsInterpolant => Nodes.All(Program.IsInterpolant);

    // Follows the only use as long as there is one and a value uses it; with throughConstantsOnly: true only through values that take
    // nothing but constants besides it. Gives the last value reached.
    public Value Chain(bool throughConstantsOnly = false)
    {
        Program.RequireScalar(this, "Chain");
        Node node = Nodes[0];
        while (node.Uses.Count == 1 && node.Uses[0].To != null)
        {
            Node user = node.Uses[0].To;
            Node current = node;
            if (throughConstantsOnly && !user.Args.All(a => a == current || a.Kind == ValueKind.Constant))
            {
                break;
            }
            node = user;
        }
        return Program.ValueOf(node);
    }

    public Found<Join> Joins(string input) => Program.Joins(Nodes, Program.LeavesNamed(input), $"Joins(\"{input}\")");

    public Found<Join> Joins(Value other) => Program.Joins(Nodes, other.Nodes, "Joins(value)");

    public bool Meets(string input) => Joins(input).Count > 0;

    public bool Scales(string input) => Program.Scales(Joins(input));

    // The value is, or flows into, every value of other: a plain data-flow test, unlike Meets, which also holds when the
    // two only join later.
    public bool Reaches(Value other) => Program.Reaches(Nodes, other.Nodes);

    // The value becomes expr for all its uses: {0} is the game's value, {1}... the args. The arguments must be computed
    // before it, on every path.
    public void Replace(string expr, params Value[] args)
    {
        Program.RequireScalar(this, "Replace");
        Program.Plan.ReplaceAll(Nodes[0], expr, args);
    }

    // The same for these uses only; the others keep the game's value.
    public void Replace(IEnumerable<Use> uses, string expr, params Value[] args)
    {
        Program.RequireScalar(this, "Replace");
        Program.Plan.ReplaceUses(uses.ToList(), expr, args);
    }

    // An HLSL expression: this value computed again with expr in place of the value from. Between the two only float
    // arithmetic (add, mul, div, neg, abs, saturate, min, max) with constants is allowed. expr may hold the {n} slots of
    // the Replace call it is used in.
    public string Again(Value from, string expr)
    {
        Program.RequireScalar(this, "Again");
        Program.RequireScalar(from, "Again");
        return AgainExpression.Of(Program, Nodes[0], from.Nodes[0], expr);
    }

    public override string ToString() => string.Join(",", Nodes.Select(n => n.Kind.ToString()));
}

// A dot product with an input as one side. The unsigned dot is what Replace changes; its sign is applied after it.
public sealed class DotMatch
{
    internal readonly Program Program;
    internal readonly Node Dot;

    internal DotMatch(Program program, Node dot, Node result, Node[] other)
    {
        Program = program;
        Dot = dot;
        Result = program.ValueOf(result);
        Other = new Value(program, other);
        Sign = dot.Sign;
    }

    // The dot as the game stores it: with its sign and saturation.
    public Value Result { get; }

    // The other side, without its sign.
    public Value Other { get; }

    public int Sign { get; }

    public void Replace(string expr, params Value[] args) => Program.Plan.ReplaceAll(Dot, expr, args);
}
