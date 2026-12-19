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
    public JoinKind How { get; internal set; }
}

// An operand of a value or a sink: one value used by another, or by an output or a discard.
public sealed class Use
{
    internal readonly Program P;
    internal readonly Edge E;

    internal Use(Program program, Edge edge)
    {
        P = program;
        E = edge;
    }

    // The value used, and the value that uses it (null for a sink).
    public Value Value => P.Wrap(E.From);

    public Value User => E.To == null ? null : P.Wrap(E.To);

    public SinkKind Sink => E.Sink;

    // The position among the user's operands.
    public int Operand => E.Operand;

    public Found<Join> Joins(string input) => P.Joins(UserNodes(), P.Leaf(input), $"use.Joins(\"{input}\")");

    public Found<Join> Joins(Value other) => P.Joins(UserNodes(), other.Nodes, "use.Joins(value)");

    public bool Meets(string input) => Joins(input).Count > 0;

    public bool Scales(string input) => P.Scales(Joins(input));

    // The user of this use is, or flows into, the value; a sink reaches nothing.
    public bool Reaches(Value other) => E.To != null && P.Reaches(UserNodes(), other.Nodes);

    internal Node[] UserNodes() => E.To == null ? new Node[0] : new[] { E.To };

    public override string ToString() => E.To == null ? $"use by {E.Sink}" : $"use {E.Operand} of {E.To.Kind}";
}

// One scalar or the 2-4 scalars of a vector, in order.
public sealed class Value
{
    internal readonly Program P;
    internal readonly Node[] Nodes;

    internal Value(Program program, Node[] nodes)
    {
        P = program;
        Nodes = nodes;
    }

    public int Count => Nodes.Length;

    public Value this[int index] => new Value(P, new[] { Nodes[index] });

    public ValueKind Kind => Nodes[0].Kind;

    // Where the value comes in the program's order of computation (of its first scalar).
    public int Order => Nodes[0].Id;

    // The game computes it as a float: only such values can be replaced.
    public bool IsFloat => Nodes.All(n => n.Float);

    // The values computed directly from it; one value used twice by another gives two uses.
    public Found<Use> Uses => new Found<Use>(P, "Uses", Nodes.SelectMany(n => n.Uses).Select(e => new Use(P, e)));

    // The names of the inputs, stage inputs and textures it depends on.
    public IReadOnlyList<string> Leaves => P.LeavesOf(Nodes);

    // It is a stage input, at most moved or negated.
    public bool IsInterpolant => Nodes.All(P.IsInterpolant);

    // Follows the only use as long as there is one and a value uses it; with constants: true only through values that take
    // nothing but constants besides it. Gives the last value reached.
    public Value Chain(bool constants = false)
    {
        P.Scalar(this, "Chain");
        Node n = Nodes[0];
        while (n.Uses.Count == 1 && n.Uses[0].To != null)
        {
            Node user = n.Uses[0].To;
            Node current = n;
            if (constants && !user.Args.All(a => a == current || a.Kind == ValueKind.Constant))
            {
                break;
            }
            n = user;
        }
        return P.Wrap(n);
    }

    public Found<Join> Joins(string input) => P.Joins(Nodes, P.Leaf(input), $"Joins(\"{input}\")");

    public Found<Join> Joins(Value other) => P.Joins(Nodes, other.Nodes, "Joins(value)");

    public bool Meets(string input) => Joins(input).Count > 0;

    public bool Scales(string input) => P.Scales(Joins(input));

    // The value is, or flows into, every value of other: a plain data-flow test, unlike Meets, which also holds when the
    // two only join later.
    public bool Reaches(Value other) => P.Reaches(Nodes, other.Nodes);

    // The value becomes expr for all its uses: {0} is the game's value, {1}... the args. The arguments must be computed
    // before it, on every path.
    public void Replace(string expr, params Value[] args)
    {
        P.Scalar(this, "Replace");
        P.Plan.ReplaceAll(Nodes[0], expr, args);
    }

    // The same for these uses only; the others keep the game's value.
    public void Replace(IEnumerable<Use> uses, string expr, params Value[] args)
    {
        P.Scalar(this, "Replace");
        P.Plan.ReplaceUses(uses.ToList(), expr, args);
    }

    // An HLSL expression: this value computed again with expr in place of the value from. Between the two only float
    // arithmetic (add, mul, div, neg, abs, saturate, min, max) with constants is allowed. expr may hold the {n} slots of
    // the Replace call it is used in.
    public string Again(Value from, string expr)
    {
        P.Scalar(this, "Again");
        P.Scalar(from, "Again");
        return P.Again(Nodes[0], from.Nodes[0], expr);
    }

    public override string ToString() => string.Join(",", Nodes.Select(n => n.Kind.ToString()));
}

// A dot product with an input as one side. The unsigned dot is what Replace changes; its sign is applied after it.
public sealed class DotMatch
{
    internal readonly Program P;
    internal readonly Node Dot;

    internal DotMatch(Program program, Node dot, Node result, Node[] other)
    {
        P = program;
        Dot = dot;
        Result = program.Wrap(result);
        Other = new Value(program, other);
        Sign = dot.Sign;
    }

    // The dot as the game stores it: with its sign and saturation.
    public Value Result { get; }

    // The other side, without its sign.
    public Value Other { get; }

    public int Sign { get; }

    public void Replace(string expr, params Value[] args) => P.Plan.ReplaceAll(Dot, expr, args);
}
