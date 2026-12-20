using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShaderLoader.Decompile;
using static ShaderLoader.Decompile.HlslText;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Edits;

// The edits of one program, and what the printer asks of them (IWriteHooks). Replacements are checked when made, so the
// edit that is wrong throws; Seal turns them into the tables the printer reads.
//
// A value replaced for all its uses is written back to the register that holds it, right after its instruction (or the
// join, or main()'s start for stage inputs); one inside an instruction (the product of a mad, an operand's modifier or
// read) is replaced there. A replaced use is replaced at its operand. Arguments are copies assigned where they are
// computed, since registers are reused.
internal sealed class EditPlan : IWriteHooks
{
    // An expression with its arguments: the values {1}, {2} ... stand for, each one scalar or a vector.
    private sealed class Replacement
    {
        public string Expression;
        public Node[][] Arguments;
    }

    // Where a replacement goes. Claimed is the read or inner site it takes: no other replacement may take it.
    private record struct Place(int InstructionIndex, Region Region, Site? Claimed = null);

    private static readonly Regex Placeholder = new Regex(@"\{(\d+)\}");

    private readonly SetAdditions _additions;
    private readonly Dictionary<Node, Replacement> _replacedValues = new Dictionary<Node, Replacement>();
    private readonly Dictionary<Edge, Replacement> _replacedUses = new Dictionary<Edge, Replacement>();
    private readonly Dictionary<string, string> _inputExpressions = new Dictionary<string, string>();
    private readonly HashSet<string> _zeroed = new HashSet<string>();
    private readonly HashSet<Site> _claimed = new HashSet<Site>();
    private readonly HashSet<Node> _copiedArguments = new HashSet<Node>();
    private string _entryStatement;

    // Tables for the printer, made by Seal.
    private readonly Dictionary<Site, Replacement> _reads = new Dictionary<Site, Replacement>();
    private readonly HashSet<(int InstructionIndex, int OperandIndex)> _editedOperands = new HashSet<(int, int)>();
    private readonly HashSet<(int InstructionIndex, int OperandIndex, ReadStep Step)> _editedSteps = new HashSet<(int, int, ReadStep)>();
    private readonly Dictionary<Site, (Node Node, Replacement Replacement)> _innerReplacements = new Dictionary<Site, (Node, Replacement)>();
    private readonly Dictionary<int, List<string>> _statementsAfter = new Dictionary<int, List<string>>();

    public Program Owner;

    public EditPlan(SetAdditions additions)
    {
        _additions = additions;
    }

    public EditPlan Clone()
    {
        var clone = new EditPlan(_additions) { _entryStatement = _entryStatement };
        foreach (var pair in _replacedValues) clone._replacedValues.Add(pair.Key, pair.Value);
        foreach (var pair in _replacedUses) clone._replacedUses.Add(pair.Key, pair.Value);
        foreach (var pair in _inputExpressions) clone._inputExpressions.Add(pair.Key, pair.Value);
        clone._zeroed.UnionWith(_zeroed);
        clone._claimed.UnionWith(_claimed);
        clone._copiedArguments.UnionWith(_copiedArguments);
        return clone;
    }

    public bool IsReplaced(Node node) => _replacedValues.ContainsKey(node);

    public bool IsReplaced(Edge edge) => _replacedUses.ContainsKey(edge);

    public bool IsZeroed(Node node) => (node.Kind == ValueKind.Input || node.Kind == ValueKind.Texture) && _zeroed.Contains(node.Name);

    // ---- Edits

    public void ReplaceInput(string name, string expression)
    {
        if (!Owner.Code.HasMember(name))
        {
            throw Owner.Fail($"ReplaceInput(\"{name}\"): the program has no such input");
        }
        _inputExpressions[name] = expression;
    }

    public void Zero(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            if (Owner.Code.HasBuffer(name))
            {
                throw Owner.Fail($"Zero(\"{name}\"): loads from a structured or raw buffer never ask the hooks, so it cannot be zeroed");
            }
        }
        _zeroed.UnionWith(names);
    }

    public void SetEntry(string statement) => _entryStatement = statement;

    public void ReplaceAll(Node node, string expression, Value[] arguments)
    {
        RequireFloat(node);
        if (_replacedValues.ContainsKey(node))
        {
            throw Owner.Fail($"the {node.Kind} value is replaced twice");
        }
        Place place = PlaceOf(node);
        var replacement = new Replacement { Expression = expression, Arguments = CheckedArguments(arguments, place) };
        Claim(place);
        _replacedValues[node] = replacement;
    }

    public void ReplaceUses(List<Use> uses, string expression, Value[] arguments)
    {
        if (uses.Count == 0)
        {
            throw Owner.Fail("Replace: no uses to replace");
        }
        foreach (Use use in uses)
        {
            Edge edge = use.Edge;
            RequireFloat(edge.From);
            if (_replacedUses.ContainsKey(edge))
            {
                throw Owner.Fail("a use is replaced twice");
            }
            Place place = PlaceOf(edge);
            var replacement = new Replacement { Expression = expression, Arguments = CheckedArguments(arguments, place) };
            Claim(place);
            _replacedUses[edge] = replacement;
        }
    }

    private void RequireFloat(Node node)
    {
        if (!node.IsFloat)
        {
            throw Owner.Fail($"Replace: the value is not a float ({node.Kind}{(node.Type == null ? "" : " of " + node.Type)}): integers and masks stay the game's");
        }
    }

    private void Claim(Place place)
    {
        if (place.Claimed is Site site && !_claimed.Add(site))
        {
            throw Owner.Fail("a place in the code is replaced twice");
        }
    }

    private Place PlaceOf(Node node)
    {
        if (node.Homes.Count > 0)
        {
            return new Place(node.Homes[0].InstructionIndex, node.Homes[0].Region);
        }
        if (node.IsInner)
        {
            return new Place(node.InstructionIndex, node.Region, Site.Inner(node.InstructionIndex, node.InnerComponent, node.InnerRole));
        }
        if (node.HasRead)
        {
            return new Place(node.ReadSite.InstructionIndex, node.Region, node.ReadSite);
        }
        throw Owner.Fail($"Replace: the {node.Kind} value is not stored anywhere, so there is no place to replace it");
    }

    private Place PlaceOf(Edge edge)
    {
        if (edge.Site.Shared)
        {
            throw Owner.Fail("Replace: the use shares its read with other values; replace the value instead");
        }
        switch (edge.Site.Kind)
        {
            case SiteKind.Read:
            case SiteKind.Inner:
                return new Place(edge.Site.InstructionIndex, edge.Region, edge.Site);
            case SiteKind.Exit:
                return new Place(int.MaxValue, null);
            default:
                throw Owner.Fail("Replace: a use at a join of if/else branches or in an index can't be replaced alone; replace the value instead");
        }
    }

    // The vectors of the arguments, each checked to be available at the place.
    private Node[][] CheckedArguments(Value[] arguments, Place place)
    {
        var vectors = new Node[arguments.Length][];
        for (int i = 0; i < arguments.Length; i++)
        {
            vectors[i] = arguments[i].Nodes;
            foreach (Node node in arguments[i].Nodes)
            {
                CheckArgument(node, place, i + 1);
            }
        }
        foreach (Node[] vector in vectors)
        {
            _copiedArguments.UnionWith(vector.Where(node => node.Kind != ValueKind.Constant));
        }
        return vectors;
    }

    private void CheckArgument(Node argument, Place place, int number)
    {
        if (argument.Kind == ValueKind.Constant)
        {
            return;
        }
        if (argument.IsAvailableEverywhere)
        {
            bool usable = argument.Kind == ValueKind.Input ? argument.Args.Length == 0 && argument.Source.Operand != null : argument.Homes.Count > 0;
            if (!usable)
            {
                throw Owner.Fail($"Replace: argument {{{number}}} (a {argument.Kind}) can't be read at the start of the program");
            }
            return;
        }
        if (argument.Homes.Count == 0)
        {
            throw Owner.Fail($"Replace: argument {{{number}}} (a {argument.Kind}) lives inside an instruction and has no register to copy");
        }
        Home home = argument.Homes[0];
        if (home.InstructionIndex >= place.InstructionIndex || !(home.Region == null || home.Region.Encloses(place.Region)))
        {
            throw Owner.Fail($"Replace: argument {{{number}}} (a {argument.Kind}) is not computed before the place on every path");
        }
    }

    // ---- Tables

    // Checks nothing more; builds what the printer reads. Safe to call again.
    public void Seal()
    {
        _reads.Clear();
        _editedOperands.Clear();
        _editedSteps.Clear();
        _innerReplacements.Clear();
        _statementsAfter.Clear();
        PutReplacements();
        PutWriteBacks();
        PutArgumentCopies();
        PutExits();
    }

    // The replacements that happen inside an instruction: at a read of an operand or of an inner value.
    private void PutReplacements()
    {
        foreach (var pair in _replacedValues.OrderBy(pair => pair.Key.Id).Where(pair => pair.Key.Homes.Count == 0))
        {
            Node node = pair.Key;
            PutAtSite(node, pair.Value, node.IsInner ? Site.Inner(node.InstructionIndex, node.InnerComponent, node.InnerRole) : node.ReadSite);
        }
        foreach (var pair in _replacedUses.Where(pair => pair.Key.Site.Kind != SiteKind.Exit))
        {
            PutAtSite(pair.Key.From, pair.Value, pair.Key.Site);
        }
    }

    private void PutAtSite(Node node, Replacement replacement, Site site)
    {
        if (site.Kind == SiteKind.Read)
        {
            _reads[site] = replacement;
            _editedOperands.Add((site.InstructionIndex, site.OperandIndex));
            _editedSteps.Add((site.InstructionIndex, site.OperandIndex, site.ReadStep));
        }
        else
        {
            _innerReplacements[site] = (node, replacement);
        }
    }

    // A replaced value is assigned back to its registers right after its instruction.
    private void PutWriteBacks()
    {
        foreach (var pair in _replacedValues.OrderBy(pair => pair.Key.Id).Where(pair => pair.Key.Homes.Count > 0))
        {
            Node node = pair.Key;
            int instructionIndex = node.Homes[0].InstructionIndex;
            foreach (var group in node.Homes.Where(home => home.InstructionIndex == instructionIndex).GroupBy(home => (home.Place.File, home.Place.Register, home.Place.ArrayIndex)))
            {
                RegisterComponent first = group.Select(home => home.Place).OrderBy(place => place.Component).First();
                int[] components = group.Select(home => home.Place.Component).OrderBy(component => component).ToArray();
                ScalarType storedType = StoredType(first.File);
                string expression = ExpressionText(pair.Value, Cast(RegisterText(first, new[] { first.Component }), storedType, Float));
                AddStatement(instructionIndex, $"{RegisterText(first, components)} = {Cast(expression, Float, storedType)};");
            }
        }
    }

    // Each argument is copied to a variable where it is computed, since registers are reused.
    private void PutArgumentCopies()
    {
        foreach (Node node in _copiedArguments.Where(node => !node.IsAvailableEverywhere).OrderBy(node => node.Id))
        {
            RegisterComponent place = node.Homes[0].Place;
            AddStatement(node.Homes[0].InstructionIndex, $"a{node.Id} = {Cast(RegisterText(place, new[] { place.Component }), StoredType(place.File), TypeOrFloat(node))};");
        }
    }

    // Replaced stage outputs are assigned after run().
    private void PutExits()
    {
        var exits = new List<string>();
        foreach (var pair in _replacedUses.Where(pair => pair.Key.Site.Kind == SiteKind.Exit))
        {
            RegisterComponent output = pair.Key.OutputRegister.Place;
            ScalarType storedType = StoredType(output.File);
            string text = RegisterText(output, new[] { output.Component });
            string expression = ExpressionText(pair.Value, Cast(text, storedType, Float));
            exits.Add($"{text} = {Cast(expression, Float, storedType)};");
        }
        if (exits.Count > 0)
        {
            _statementsAfter[HookPosition.Exit] = exits;
        }
    }

    private void AddStatement(int instructionIndex, string statement)
    {
        if (!_statementsAfter.TryGetValue(instructionIndex, out var statements))
        {
            _statementsAfter[instructionIndex] = statements = new List<string>();
        }
        statements.Add(statement);
    }

    // Registers hold bits, except the depth output and the stage inputs.
    private static ScalarType StoredType(RegisterFile file) => file == RegisterFile.StageInput || file == RegisterFile.Depth ? Float : UInt;

    private static ScalarType TypeOrFloat(Node node) => node.Type ?? Float;

    private static string RegisterText(RegisterComponent place, int[] components)
    {
        string swizzle = Swizzle(components);
        switch (place.File)
        {
            case RegisterFile.Depth:
                return "oDepth";
            case RegisterFile.IndexableTemp:
                return $"x{place.Register}[{place.ArrayIndex}].{swizzle}";
            default:
                return $"{(place.File == RegisterFile.Output ? 'o' : place.File == RegisterFile.StageInput ? 'v' : 'r')}{place.Register}.{swizzle}";
        }
    }

    // ---- Text

    // The expression as a float, with {0} the game's text and {n} the n-th argument.
    private string ExpressionText(Replacement replacement, string game)
    {
        string text = Placeholder.Replace(replacement.Expression, match =>
        {
            int number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (number == 0)
            {
                return Paren(game);
            }
            if (number > replacement.Arguments.Length)
            {
                throw Owner.Fail($"Replace: the expression uses {{{number}}} but has {replacement.Arguments.Length} args");
            }
            return ArgumentText(replacement.Arguments[number - 1]);
        });
        return $"float({text})";
    }

    private static string ArgumentText(Node[] vector)
    {
        var parts = vector.Select(node => node.Kind == ValueKind.Constant ? Literal(node.Bits, Float) : $"a{node.Id}").ToList();
        return parts.Count == 1 ? parts[0] : $"{TypeName(vector[0].Type ?? Float, parts.Count)}({string.Join(", ", parts)})";
    }

    // ---- IWriteHooks

    public string Header(DxbcToHlsl code)
    {
        var text = new StringBuilder();
        var inputs = _additions.Inputs.Where(input => !code.HasMember(input.Name)).ToList();
        if (inputs.Count > 0)
        {
            text.AppendLine($"cbuffer SL_{Identifier(_additions.Id)} : register(b{code.FreeCBuffer()})");
            text.AppendLine("{");
            foreach (var (type, name, count) in inputs)
            {
                text.AppendLine($"    {type} {name}{(count > 0 ? $"[{count}]" : "")};");
            }
            text.AppendLine("};");
        }
        var takenSlots = new List<int>();
        foreach (var (type, name) in _additions.Textures.Where(texture => !code.HasResource(texture.Name)))
        {
            int slot = code.FreeTexture(takenSlots);
            takenSlots.Add(slot);
            text.AppendLine($"{type} {name} : register(t{slot});");
        }
        foreach (string prelude in _additions.Prelude)
        {
            text.AppendLine(prelude);
        }
        return text.ToString().TrimEnd('\r', '\n');
    }

    public string EntryStatement => _entryStatement;

    public string InputExpression(string name) => _inputExpressions.TryGetValue(name, out string expression) ? expression : null;

    public bool IsZeroed(string name) => _zeroed.Contains(name);

    public bool EditsOperand(int instructionIndex, int operandIndex) => _editedOperands.Contains((instructionIndex, operandIndex));

    public bool EditsOperand(int instructionIndex, int operandIndex, ReadStep step) => _editedSteps.Contains((instructionIndex, operandIndex, step));

    public string EditedRead(int instructionIndex, int operandIndex, int position, ReadStep step, string game) =>
        _reads.TryGetValue(Site.Read(instructionIndex, operandIndex, position, step), out Replacement replacement) ? ExpressionText(replacement, game) : null;

    public bool EditsInner(int instructionIndex, int component, InnerRole role) => _innerReplacements.ContainsKey(Site.Inner(instructionIndex, component, role));

    public string EditedInner(int instructionIndex, int component, InnerRole role, string game)
    {
        var (node, replacement) = _innerReplacements[Site.Inner(instructionIndex, component, role)];
        // The game's text of a negated dot is the negation of the unsigned dot the edit sees.
        if (role == InnerRole.Dot && node.Sign < 0)
        {
            return $"-{Paren(ExpressionText(replacement, $"-{Paren(game)}"))}";
        }
        return ExpressionText(replacement, game);
    }

    public IEnumerable<string> StatementsAfter(int instructionIndex) => _statementsAfter.TryGetValue(instructionIndex, out var statements) ? statements : null;

    public IEnumerable<string> Locals(DxbcToHlsl code)
    {
        foreach (Node node in _copiedArguments.OrderBy(node => node.Id))
        {
            string type = TypeName(TypeOrFloat(node), 1);
            if (!node.IsAvailableEverywhere)
            {
                yield return $"{type} a{node.Id} = 0;";
            }
            else
            {
                string text = node.Kind == ValueKind.Input ? code.ReadText(node.Source.Operand, node.Source.Position) : RegisterText(node.Homes[0].Place, new[] { node.Homes[0].Place.Component });
                yield return $"{type} a{node.Id} = {Cast(text, Float, TypeOrFloat(node))};";
            }
        }
    }
}
