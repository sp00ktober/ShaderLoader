using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using ShaderLoader.Decompile;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Edits;

// The scalar SSA graph of a program's instruction list. Throws NotSupportedException for an instruction it does not know
// and for loops. Where an instruction's value is printed (DxbcToHlsl.WriteInstruction) is recorded as Site, Home and
// InnerRole, so the printer and the edits agree on it. The order in which nodes are made decides their ids, which are
// part of the generated text.
internal sealed partial class GraphBuilder
{
    private readonly struct Argument
    {
        public Argument(Node node, Site site, ScalarType required)
        {
            Node = node;
            Site = site;
            Required = required;
        }

        public Node Node { get; }
        public Site Site { get; }
        public ScalarType Required { get; }

        // Another value is read at the same place.
        public Argument Shared() => new Argument(Node, Site with { Shared = true }, Required);
    }

    private sealed class Destination
    {
        public RegisterFile File;
        public int Register, ArrayIndex;
        public Node DynamicIndex; // an indexable temp: the index when it is not an immediate
        public int[] Components;
    }

    // An open if: the state before it and, once else is reached, the state at the end of the then branch.
    private sealed class Branch
    {
        public Node Condition;
        public bool RunsWhenZero;
        public Dictionary<RegisterComponent, Node> StateBefore, StateAfterThen;
        public Region OuterRegion;
    }

    // A store waits for the end of the instruction: an instruction reads all its operands before it writes.
    private record struct PendingStore(Destination Destination, int Component, Node Node);

    private readonly DxbcToHlsl _code;
    private readonly Graph _graph = new Graph();
    private readonly Dictionary<(int, int), Node> _stageInputs = new Dictionary<(int, int), Node>();
    private readonly Dictionary<string, Node> _systemInputs = new Dictionary<string, Node>();
    private readonly Stack<Branch> _branches = new Stack<Branch>();
    private readonly List<PendingStore> _pending = new List<PendingStore>();
    private Dictionary<RegisterComponent, Node> _registers = new Dictionary<RegisterComponent, Node>();
    private Region _region;
    private int _instructionIndex;
    private SHDRInstruction _instruction;

    private GraphBuilder(DxbcToHlsl code)
    {
        _code = code;
    }

    public static Graph Build(DxbcToHlsl code)
    {
        code.Prepare();
        var builder = new GraphBuilder(code);
        builder.Run();
        return builder._graph;
    }

    private void Run()
    {
        var instructions = _code.Instructions;
        int last = instructions.Count - 1;
        while (last >= 0 && SHDRInstruction.IsDeclaration(instructions[last].opcode))
        {
            last--;
        }
        for (int i = 0; i < instructions.Count; i++)
        {
            if (SHDRInstruction.IsDeclaration(instructions[i].opcode))
            {
                continue;
            }
            _instructionIndex = i;
            _instruction = instructions[i];
            AddInstruction(i == last);
            FlushStores();
        }
        if (_branches.Count > 0)
        {
            throw new NotSupportedException("unbalanced if");
        }
        _instructionIndex = instructions.Count;
        AddOutputSinks();
        PruneSelects();
    }

    // ---- Nodes and edges

    private Node AddNode(ValueKind kind, ScalarType? type, string operation, IList<Argument> arguments, string name = "")
    {
        var node = new Node { Id = _graph.Nodes.Count, Kind = kind, Type = type, Operation = operation, Name = name, InstructionIndex = _instructionIndex, Region = _region };
        node.Args = new Node[arguments.Count];
        node.Operands = new Edge[arguments.Count];
        for (int i = 0; i < arguments.Count; i++)
        {
            node.Args[i] = arguments[i].Node;
            node.Operands[i] = new Edge
            {
                From = arguments[i].Node,
                To = node,
                OperandIndex = i,
                Site = arguments[i].Site,
                Required = arguments[i].Required,
                Region = _region,
            };
            arguments[i].Node.Uses.Add(node.Operands[i]);
        }
        _graph.Nodes.Add(node);
        return node;
    }

    private Node AddLeaf(ValueKind kind, ScalarType? type, string name, int component, uint bits = 0)
    {
        var node = new Node { Id = _graph.Nodes.Count, Kind = kind, Type = type, Name = name, Component = component, Bits = bits };
        _graph.Nodes.Add(node);
        return node;
    }

    private static ScalarType? CommonType(ScalarType? a, ScalarType? b) => a == null ? b : b == null ? a : a == b ? a : UInt;

    // What a register holds that nothing stored in.
    private Node Undefined() => AddLeaf(ValueKind.Constant, null, "", 0);

    private void AddSink(Node from, SinkKind kind, string name, Site site, ScalarType required, Home output = null)
    {
        var edge = new Edge { From = from, Sink = kind, SinkName = name, OperandIndex = 0, Site = site, Required = required, Region = _region, OutputRegister = output };
        from.Uses.Add(edge);
        _graph.Sinks.Add(edge);
    }

    // ---- Operands

    private Argument ReadOperand(int operandIndex, int position, ScalarType required, bool skipNegation = false)
    {
        SHDRInstructionOperand operand = _instruction.operands[operandIndex];
        int sourceComponent = DxbcToHlsl.SourceComponents(operand, new[] { position })[0];
        Site site = Site.Read(_instructionIndex, operandIndex, position, ReadStep.Loaded);
        Node node = OperandValue(operand, position, sourceComponent, site);
        (bool abs, bool negate) = DxbcToHlsl.Modifiers(operand);
        if (abs)
        {
            node = AddModifier(ValueKind.Abs, node, site, required, operandIndex, position, ReadStep.AfterAbs);
            site = Site.Read(_instructionIndex, operandIndex, position, ReadStep.AfterAbs);
        }
        if (negate && !skipNegation)
        {
            node = AddModifier(ValueKind.Neg, node, site, required, operandIndex, position, ReadStep.AfterNegation);
            site = Site.Read(_instructionIndex, operandIndex, position, ReadStep.AfterNegation);
        }
        return new Argument(node, site, required);
    }

    private Node AddModifier(ValueKind kind, Node of, Site site, ScalarType required, int operandIndex, int position, ReadStep step)
    {
        Node modifier = AddNode(kind, required, "", new[] { new Argument(of, site, required) });
        modifier.HasRead = true;
        modifier.ReadSite = Site.Read(_instructionIndex, operandIndex, position, step);
        return modifier;
    }

    private static bool IsNegated(SHDRInstructionOperand operand) => DxbcToHlsl.Modifiers(operand).Negate;

    // The value an operand component reads before its modifiers. Reads of registers give the stored value; the others a
    // leaf of their own (a constant buffer member, a constant), or the program's shared leaf for a stage input.
    private Node OperandValue(SHDRInstructionOperand operand, int position, int sourceComponent, Site site)
    {
        Node leaf;
        switch (operand.operand)
        {
            case Operand.Immediate32:
                leaf = AddLeaf(ValueKind.Constant, null, "", 0, operand.immBits.Length == 1 ? operand.immBits[0] : operand.immBits[position]);
                break;
            case Operand.ConstantBuffer:
                leaf = ConstantBufferLeaf(operand, sourceComponent);
                break;
            case Operand.ImmediateConstantBuffer:
                leaf = ImmediateConstantLeaf(operand, sourceComponent);
                break;
            case Operand.Input:
                return StageInput(DxbcToHlsl.InputRegisterOf(operand), sourceComponent);
            case Operand.InputPrimitiveID:
                return SystemInput("SV_PrimitiveID");
            case Operand.InputCoverageMask:
                return SystemInput("SV_Coverage");
            default:
                return RegisterValue(operand, sourceComponent);
        }
        leaf.HasRead = true;
        leaf.ReadSite = site;
        leaf.Region = _region;
        leaf.Source = new LeafSource { Operand = operand, Position = position };
        return leaf;
    }

    private Node ImmediateConstantLeaf(SHDRInstructionOperand operand, int sourceComponent)
    {
        if (operand.subOperands.Length > 0 && operand.subOperands[0] != null)
        {
            Node lookup = AddNode(ValueKind.Op, UInt, "icb", new[] { new Argument(RegisterValue(operand.subOperands[0], 0), Site.None, Int) });
            lookup.InstructionIndex = -1;
            lookup.Region = null;
            return lookup;
        }
        return AddLeaf(ValueKind.Constant, null, "", 0, _code.ImmediateConstants[operand.arraySizes[0] * 4 + sourceComponent]);
    }

    private Node ConstantBufferLeaf(SHDRInstructionOperand operand, int sourceComponent)
    {
        int row = DxbcToHlsl.CBufferRow(operand, out bool relative);
        if (_code.IsRawCBuffer(operand))
        {
            return InputLeaf(operand, $"cb{operand.arraySizes[0]}", relative ? -1 : row * 4 + sourceComponent, Float, relative);
        }
        CBufferComponent located = _code.CBufferComponentOf(operand, sourceComponent);
        if (located.Member == null)
        {
            return AddLeaf(ValueKind.Constant, null, "", 0, 0);
        }
        return InputLeaf(operand, located.Member.Name, located.MemberComponent, located.Type, relative);
    }

    // An input leaf; with a register in its index, that register's value is its operand.
    private Node InputLeaf(SHDRInstructionOperand operand, string name, int component, ScalarType type, bool relative)
    {
        if (!relative)
        {
            return AddLeaf(ValueKind.Input, type, name, component);
        }
        Node index = RegisterValue(operand.subOperands[1], 0);
        Node node = AddNode(ValueKind.Input, type, "", new[] { new Argument(index, Site.None, Int) }, name);
        node.Component = -1;
        node.InstructionIndex = -1;
        node.Region = null;
        return node;
    }

    private Node StageInput(int register, int component)
    {
        if (_stageInputs.TryGetValue((register, component), out Node cached))
        {
            return cached;
        }
        SignatureElement element = _code.InputAt(register, component);
        Node node = element == null ? AddLeaf(ValueKind.Constant, null, "", 0) : StageInputNode(_graph.Nodes.Count, element, component);
        if (element != null)
        {
            _graph.Nodes.Add(node);
        }
        return _stageInputs[(register, component)] = node;
    }

    // The value of one component of a stage input, held in the input's register from the start of the program.
    public static Node StageInputNode(int id, SignatureElement element, int component)
    {
        var node = new Node { Id = id, Kind = ValueKind.Interpolant, Type = element.Type, Name = element.Semantic, Component = component };
        node.Homes.Add(new Home { InstructionIndex = -1, Place = new RegisterComponent(RegisterFile.StageInput, element.Register, 0, component) });
        return node;
    }

    private Node SystemInput(string name)
    {
        if (!_systemInputs.TryGetValue(name, out Node node))
        {
            _systemInputs[name] = node = AddLeaf(ValueKind.Interpolant, UInt, name, 0);
        }
        return node;
    }

    // The stored value of a register component (temps, outputs, indexable temps).
    private Node RegisterValue(SHDRInstructionOperand operand, int sourceComponent)
    {
        switch (operand.operand)
        {
            case Operand.Temp:
                return StoredIn(RegisterFile.Temp, operand.arraySizes[0], 0, sourceComponent);
            case Operand.Output:
                return StoredIn(RegisterFile.Output, operand.arraySizes[0], 0, sourceComponent);
            case Operand.IndexableTemp:
            {
                int register = operand.arraySizes[0];
                if (!DxbcToHlsl.IsRelative(operand))
                {
                    return StoredIn(RegisterFile.IndexableTemp, register, operand.arraySizes[1], sourceComponent);
                }
                var arguments = new List<Argument> { new Argument(RegisterValue(operand.subOperands[1], 0), Site.None, Int) };
                for (int element = 0; element < _code.IndexableTemps[register].Count; element++)
                {
                    arguments.Add(new Argument(StoredIn(RegisterFile.IndexableTemp, register, element, sourceComponent), Site.None, UInt));
                }
                return AddNode(ValueKind.Op, UInt, "xload", arguments);
            }
            default:
                throw new NotSupportedException($"source operand {operand.operand}");
        }
    }

    private Node StoredIn(RegisterFile file, int register, int arrayIndex, int component) =>
        _registers.TryGetValue(new RegisterComponent(file, register, arrayIndex, component), out Node node) ? node : Undefined();

    // ---- Destinations

    private Destination DestinationOf(SHDRInstructionOperand operand)
    {
        if (DxbcToHlsl.IsDepth(operand))
        {
            return new Destination { File = RegisterFile.Depth, Components = new[] { 0 } };
        }
        int[] components = DxbcToHlsl.DestinationComponents(operand);
        switch (operand.operand)
        {
            case Operand.Null:
                return null;
            case Operand.Temp:
                return new Destination { File = RegisterFile.Temp, Register = operand.arraySizes[0], Components = components };
            case Operand.Output:
                return new Destination { File = RegisterFile.Output, Register = operand.arraySizes[0], Components = components };
            case Operand.IndexableTemp:
            {
                var destination = new Destination { File = RegisterFile.IndexableTemp, Register = operand.arraySizes[0], Components = components };
                if (DxbcToHlsl.IsRelative(operand))
                {
                    destination.DynamicIndex = RegisterValue(operand.subOperands[1], 0);
                }
                else
                {
                    destination.ArrayIndex = operand.arraySizes[1];
                }
                return destination;
            }
            default:
                throw new NotSupportedException($"destination operand {operand.operand}");
        }
    }

    private void StoreLater(Destination destination, int component, Node node) => _pending.Add(new PendingStore(destination, component, node));

    private void FlushStores()
    {
        foreach (PendingStore store in _pending)
        {
            StoreNow(store.Destination, store.Component, store.Node);
        }
        _pending.Clear();
    }

    private void StoreNow(Destination destination, int component, Node node)
    {
        if (destination.File == RegisterFile.IndexableTemp && destination.DynamicIndex != null)
        {
            // Any element may be the one written.
            for (int element = 0; element < _code.IndexableTemps[destination.Register].Count; element++)
            {
                var arguments = new[]
                {
                    new Argument(StoredIn(RegisterFile.IndexableTemp, destination.Register, element, component), Site.None, UInt),
                    new Argument(node, Site.None, UInt),
                    new Argument(destination.DynamicIndex, Site.None, Int),
                };
                Node store = AddNode(ValueKind.Op, UInt, "xstore", arguments);
                store.Component = element;
                _registers[new RegisterComponent(RegisterFile.IndexableTemp, destination.Register, element, component)] = store;
            }
            return;
        }
        var place = new RegisterComponent(destination.File, destination.Register, destination.ArrayIndex, component);
        _registers[place] = node;
        if (node.Homes.Count == 0 || node.Homes[0].InstructionIndex == _instructionIndex)
        {
            node.Homes.Add(new Home { InstructionIndex = _instructionIndex, Place = place, Region = _region });
        }
    }

    // The computed value of a component (-1: shared by the destination's components), as stored: saturated or not.
    private Node StoredResult(Node result, int component, InnerRole role, bool saturate)
    {
        result.IsInner = true;
        result.InnerComponent = component;
        result.InnerRole = role;
        if (saturate && result.Type == Float)
        {
            return AddNode(ValueKind.Saturate, Float, "", new[] { new Argument(result, Site.Inner(_instructionIndex, component, role), Float) });
        }
        return result;
    }

    // ---- Branches

    private void AddIf()
    {
        Argument condition = ReadOperand(0, 0, UInt);
        _branches.Push(new Branch
        {
            Condition = condition.Node,
            RunsWhenZero = !DxbcToHlsl.TestsNonZero(_instruction),
            StateBefore = new Dictionary<RegisterComponent, Node>(_registers),
            OuterRegion = _region,
        });
        _region = new Region(_region);
    }

    private void AddElse()
    {
        Branch branch = _branches.Peek();
        branch.StateAfterThen = _registers;
        _registers = new Dictionary<RegisterComponent, Node>(branch.StateBefore);
        _region = new Region(branch.OuterRegion);
    }

    // endif: a register that differs between the branches becomes a Select of the condition and both values.
    private void EndIf()
    {
        Branch branch = _branches.Pop();
        var thenState = branch.StateAfterThen ?? _registers;
        var elseState = branch.StateAfterThen == null ? branch.StateBefore : _registers;
        _region = branch.OuterRegion;
        _registers = new Dictionary<RegisterComponent, Node>(elseState);
        foreach (RegisterComponent place in thenState.Keys.Concat(elseState.Keys).Distinct().ToList())
        {
            thenState.TryGetValue(place, out Node thenValue);
            elseState.TryGetValue(place, out Node elseValue);
            if (thenValue == elseValue)
            {
                continue;
            }
            thenValue = thenValue ?? Undefined();
            elseValue = elseValue ?? Undefined();
            // Args: the condition, the value when it is set, the value when it is clear.
            Node select = AddNode(ValueKind.Select, CommonType(thenValue.Type, elseValue.Type), "if", new[]
            {
                new Argument(branch.Condition, Site.AtJoin, UInt),
                new Argument(branch.RunsWhenZero ? elseValue : thenValue, Site.AtJoin, UInt),
                new Argument(branch.RunsWhenZero ? thenValue : elseValue, Site.AtJoin, UInt),
            });
            _registers[place] = select;
            select.Homes.Add(new Home { InstructionIndex = _instructionIndex, Place = place, Region = _region });
        }
    }

    // ---- Sinks

    private void AddOutputSinks()
    {
        foreach (SignatureElement output in _code.Outputs)
        {
            if (output.Register < 0)
            {
                AddSink(StoredIn(RegisterFile.Depth, 0, 0, 0), SinkKind.Output, output.Semantic, Site.AtExit, Float, DepthHome());
                continue;
            }
            foreach (int component in output.Components)
            {
                var place = new RegisterComponent(RegisterFile.Output, output.Register, 0, component);
                AddSink(StoredIn(RegisterFile.Output, output.Register, 0, component), SinkKind.Output, output.Semantic, Site.AtExit,
                    output.Format == 3 ? Float : UInt, new Home { InstructionIndex = _instructionIndex, Place = place });
            }
        }
    }

    private Home DepthHome() => new Home { InstructionIndex = _instructionIndex, Place = new RegisterComponent(RegisterFile.Depth, 0, 0, 0) };

    // Joins nothing reads are no values.
    private void PruneSelects()
    {
        bool removed = true;
        while (removed)
        {
            removed = false;
            foreach (Node node in _graph.Nodes.Where(n => n.Kind == ValueKind.Select && n.Uses.Count == 0).ToList())
            {
                foreach (Edge edge in node.Operands)
                {
                    edge.From.Uses.Remove(edge);
                }
                _graph.Nodes.Remove(node);
                removed = true;
            }
        }
        for (int i = 0; i < _graph.Nodes.Count; i++)
        {
            _graph.Nodes[i].Id = i;
        }
    }
}
