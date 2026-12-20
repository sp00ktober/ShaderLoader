using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using ShaderLoader.Decompile;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Edits;

// The values of each instruction.
internal sealed partial class GraphBuilder
{
    private void AddInstruction(bool isLast)
    {
        SHDRInstruction instruction = _instruction;
        bool saturate = instruction.saturated;
        if (ComponentOperation.All.TryGetValue(instruction.opcode, out ComponentOperation operation))
        {
            AddComponentOperation(operation);
            return;
        }
        switch (instruction.opcode)
        {
            case Opcode.mov:
                AddMove(saturate);
                break;
            case Opcode.movc:
                AddMoveConditional(saturate);
                break;
            case Opcode.mad:
                AddMultiplyAdd(saturate);
                break;
            case Opcode.dp2:
                AddDot(2, saturate);
                break;
            case Opcode.dp3:
                AddDot(3, saturate);
                break;
            case Opcode.dp4:
                AddDot(4, saturate);
                break;
            case Opcode.sincos:
                StoreEach(0, saturate, component => AddNode(ValueKind.Op, Float, "sin", new[] { ReadOperand(2, component, Float).Shared() }));
                StoreEach(1, saturate, component => AddNode(ValueKind.Op, Float, "cos", new[] { ReadOperand(2, component, Float).Shared() }), InnerRole.SecondResult);
                break;
            case Opcode.udiv:
                StoreEach(0, false, component => AddDivision("udiv", component));
                StoreEach(1, false, component => AddDivision("umod", component));
                break;
            case Opcode.sample:
            case Opcode.sample_l:
            case Opcode.sample_b:
            case Opcode.sample_d:
            case Opcode.sample_c:
            case Opcode.sample_c_lz:
            case Opcode.gather4:
                AddSample();
                break;
            case Opcode.ld:
            case Opcode.ldms:
                AddLoad();
                break;
            case Opcode.ld_structured:
                AddBufferRead("ld_structured", 3, new[] { (1, 0), (2, 0) });
                break;
            case Opcode.ld_raw:
                AddBufferRead("ld_raw", 2, new[] { (1, 0) });
                break;
            case Opcode.resinfo:
                AddResourceInfo();
                break;
            case Opcode.discard:
                AddDiscard();
                break;
            case Opcode.@if:
                AddIf();
                break;
            case Opcode.@else:
                AddElse();
                break;
            case Opcode.endif:
                EndIf();
                break;
            case Opcode.ret:
                if (!isLast || _branches.Count > 0)
                {
                    throw new NotSupportedException("return before the end");
                }
                break;
            case Opcode.nop:
                break;
            case Opcode.loop:
            case Opcode.endloop:
                throw new NotSupportedException("loop");
            default:
                throw new NotSupportedException($"instruction {instruction.opcode}");
        }
    }

    // Stores the value of each component of the destination operand; nothing happens when it is Null.
    private void StoreEach(int operandIndex, bool saturate, Func<int, Node> value, InnerRole role = InnerRole.Result)
    {
        Destination destination = DestinationOf(_instruction.operands[operandIndex]);
        if (destination == null)
        {
            return;
        }
        foreach (int component in destination.Components)
        {
            StoreLater(destination, component, StoredResult(value(component), component, role, saturate));
        }
    }

    // Stores one value, computed once, in all components of the destination operand (dot, sample_c).
    private void StoreShared(int operandIndex, bool saturate, Func<Node> value)
    {
        Destination destination = DestinationOf(_instruction.operands[operandIndex]);
        if (destination == null)
        {
            return;
        }
        Node stored = StoredResult(value(), -1, InnerRole.Result, saturate);
        foreach (int component in destination.Components)
        {
            StoreLater(destination, component, stored);
        }
    }

    private Node AddDivision(string name, int component) =>
        AddNode(ValueKind.Op, UInt, name, new[] { ReadOperand(2, component, UInt).Shared(), ReadOperand(3, component, UInt).Shared() });

    private void AddComponentOperation(ComponentOperation operation)
    {
        int destinationOperand = operation.DestinationOperand;
        ValueKind kind = _instruction.opcode switch
        {
            Opcode.add => ValueKind.Add,
            Opcode.mul => ValueKind.Mul,
            Opcode.div => ValueKind.Div,
            _ => ValueKind.Op,
        };
        StoreEach(destinationOperand, operation.Saturates(_instruction), component =>
        {
            var arguments = new List<Argument>();
            for (int i = 0; i < operation.Sources.Length; i++)
            {
                arguments.Add(ReadOperand(destinationOperand + 1 + i, component, operation.Sources[i]));
            }
            return AddNode(kind, operation.Result, _instruction.opcode.ToString(), arguments);
        });
    }

    private void AddMove(bool saturate)
    {
        var operands = _instruction.operands;
        Destination destination = DestinationOf(operands[0]);
        if (destination == null)
        {
            return;
        }
        ScalarType type = saturate || DxbcToHlsl.HasModifier(operands[1]) ? Float : UInt;
        foreach (int component in destination.Components)
        {
            Argument source = ReadOperand(1, component, type);
            StoreLater(destination, component, saturate ? AddNode(ValueKind.Saturate, Float, "", new[] { source }) : source.Node);
        }
    }

    private void AddMoveConditional(bool saturate)
    {
        var operands = _instruction.operands;
        ScalarType type = saturate || DxbcToHlsl.HasModifier(operands[2]) || DxbcToHlsl.HasModifier(operands[3]) ? Float : UInt;
        StoreEach(0, saturate, component =>
        {
            Argument condition = ReadOperand(1, component, UInt), whenSet = ReadOperand(2, component, type), whenClear = ReadOperand(3, component, type);
            return AddNode(ValueKind.Select, CommonType(whenSet.Node.Type, whenClear.Node.Type), "movc", new[] { condition, whenSet, whenClear });
        });
    }

    private void AddMultiplyAdd(bool saturate)
    {
        StoreEach(0, saturate, component =>
        {
            Node product = AddNode(ValueKind.Mul, Float, "mad", new[] { ReadOperand(1, component, Float), ReadOperand(2, component, Float) });
            product.IsInner = true;
            product.InnerComponent = component;
            product.InnerRole = InnerRole.Product;
            var productArgument = new Argument(product, Site.Inner(_instructionIndex, component, InnerRole.Product), Float);
            return AddNode(ValueKind.Add, Float, "mad", new[] { productArgument, ReadOperand(3, component, Float) });
        });
    }

    // The dot product is the unsigned value; the negations of its operands make Sign and a Neg value after it.
    private void AddDot(int count, bool saturate)
    {
        var operands = _instruction.operands;
        StoreShared(0, saturate, () =>
        {
            var arguments = new List<Argument>();
            for (int side = 1; side <= 2; side++)
            {
                for (int i = 0; i < count; i++)
                {
                    arguments.Add(ReadOperand(side, i, Float, skipNegation: true));
                }
            }
            Node dot = AddNode(ValueKind.Dot, Float, "dp" + count, arguments);
            dot.FirstSideCount = count;
            dot.Sign = IsNegated(operands[1]) ^ IsNegated(operands[2]) ? -1 : 1;
            if (dot.Sign > 0)
            {
                return dot;
            }
            dot.IsInner = true;
            dot.InnerComponent = -1;
            dot.InnerRole = InnerRole.Dot;
            return AddNode(ValueKind.Neg, Float, "", new[] { new Argument(dot, Site.Inner(_instructionIndex, -1, InnerRole.Dot), Float) });
        });
    }

    private void AddSample()
    {
        var operands = _instruction.operands;
        BoundResource resource = _code.ResourceAt(operands[2]);
        bool compares = _instruction.opcode == Opcode.sample_c || _instruction.opcode == Opcode.sample_c_lz;
        int[] selection = DxbcToHlsl.SourceComponents(operands[2], new[] { 0, 1, 2, 3 });
        bool saturate = _instruction.saturated && resource.ReturnType == Float;
        Node SampledComponent(int component)
        {
            var arguments = new List<Argument>();
            for (int i = 0; i < DxbcToHlsl.CoordinateCount(resource.Dimension); i++)
            {
                arguments.Add(ReadOperand(1, i, Float).Shared());
            }
            switch (_instruction.opcode)
            {
                case Opcode.sample_l:
                case Opcode.sample_b:
                case Opcode.sample_c:
                case Opcode.sample_c_lz:
                    arguments.Add(ReadOperand(4, 0, Float).Shared());
                    break;
                case Opcode.sample_d:
                    for (int gradient = 4; gradient <= 5; gradient++)
                    {
                        for (int i = 0; i < DxbcToHlsl.DerivativeCount(resource.Dimension); i++)
                        {
                            arguments.Add(ReadOperand(gradient, i, Float).Shared());
                        }
                    }
                    break;
            }
            Node sample = AddNode(ValueKind.Texture, resource.ReturnType, _instruction.opcode.ToString(), arguments, resource.Name);
            sample.Component = compares ? 0 : selection[component];
            return sample;
        }
        if (compares)
        {
            StoreShared(0, saturate, () => SampledComponent(0));
        }
        else
        {
            StoreEach(0, saturate, SampledComponent);
        }
    }

    private void AddLoad()
    {
        var operands = _instruction.operands;
        BoundResource resource = _code.ResourceAt(operands[2]);
        int[] selection = DxbcToHlsl.SourceComponents(operands[2], new[] { 0, 1, 2, 3 });
        int coordinateCount = DxbcToHlsl.CoordinateCount(resource.Dimension);
        StoreEach(0, false, component =>
        {
            var arguments = new List<Argument>();
            if (resource.Dimension == ResourceDimension.buffer)
            {
                arguments.Add(ReadOperand(1, 0, Int).Shared());
            }
            else
            {
                for (int i = 0; i < coordinateCount; i++)
                {
                    arguments.Add(ReadOperand(1, i, Int).Shared());
                }
                arguments.Add((_instruction.opcode == Opcode.ldms ? ReadOperand(3, 0, Int) : ReadOperand(1, 3, Int)).Shared());
            }
            Node load = AddNode(ValueKind.Texture, resource.ReturnType, _instruction.opcode.ToString(), arguments, resource.Name);
            load.Component = selection[component];
            return load;
        });
    }

    // A read of a structured or raw buffer: its value depends on the index operands (operand, position).
    private void AddBufferRead(string name, int resourceOperand, (int Operand, int Position)[] sources)
    {
        string buffer = _code.ResourceAt(_instruction.operands[resourceOperand]).Name;
        StoreEach(0, false, component =>
        {
            var arguments = sources.Select(source => ReadOperand(source.Operand, source.Position, UInt).Shared()).ToList();
            return AddNode(ValueKind.Op, UInt, name, arguments, buffer);
        });
    }

    private void AddResourceInfo()
    {
        var operands = _instruction.operands;
        ScalarType type = (int)((_instruction.tokens[0] >> 11) & 3) == 2 ? UInt : Float;
        string resource = _code.ResourceAt(operands[2]).Name;
        StoreEach(0, _instruction.saturated && type == Float, component =>
            AddNode(ValueKind.Op, type, "resinfo", new[] { ReadOperand(1, 0, UInt).Shared() }, resource));
    }

    private void AddDiscard()
    {
        Argument condition = ReadOperand(0, 0, UInt);
        AddSink(condition.Node, SinkKind.Discard, DxbcToHlsl.TestsNonZero(_instruction) ? "nz" : "z", condition.Site, UInt);
        foreach (Branch branch in _branches)
        {
            AddSink(branch.Condition, SinkKind.Discard, "if", Site.AtJoin, UInt);
        }
    }
}
