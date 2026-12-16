using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using ShaderLoader.Decompile;
using T = ShaderLoader.Decompile.DxbcToHlsl.T;

namespace ShaderLoader.Edits;

// The scalar SSA graph of a program's instruction list. Throws NotSupportedException for an instruction it does not know
// and for loops. Where an instruction's value is printed (DxbcToHlsl.Emit) is recorded as Site, Home and Role, so the
// printer and the edits agree on it.
internal sealed class GraphBuilder
{
    private struct Arg
    {
        public Node N;
        public Site S;
        public T Req;
    }

    private sealed class Dest
    {
        public char Kind; // r, o, d, x
        public int Reg, Elem;
        public Node Dynamic; // x: the index when not an immediate
        public int[] Comps;
    }

    private sealed class Frame
    {
        public Node Cond;
        public bool IfZero;
        public Dictionary<(char, int, int, int), Node> Before, Then;
        public Region Outer;
    }

    // Instructions with fixed operand types: name, result, the destination operand and the sources after it. Their
    // printing is in DxbcToHlsl.Emit.
    private static readonly Dictionary<Opcode, (string Name, T Result, int Dst, T[] Src)> Typed = new Dictionary<Opcode, (string, T, int, T[])>
    {
        [Opcode.imad] = ("imad", T.I, 0, new[] { T.I, T.I, T.I }),
        [Opcode.umad] = ("umad", T.U, 0, new[] { T.U, T.U, T.U }),
        [Opcode.imul] = ("imul", T.I, 1, new[] { T.I, T.I }),
        [Opcode.umul] = ("umul", T.U, 1, new[] { T.U, T.U }),
        [Opcode.ineg] = ("ineg", T.I, 0, new[] { T.I }),
        [Opcode.not] = ("not", T.U, 0, new[] { T.U }),
        [Opcode.ishl] = ("ishl", T.I, 0, new[] { T.I, T.U }),
        [Opcode.ishr] = ("ishr", T.I, 0, new[] { T.I, T.U }),
        [Opcode.ushr] = ("ushr", T.U, 0, new[] { T.U, T.U }),
        [Opcode.firstbit_shi] = ("firstbit_shi", T.U, 0, new[] { T.I }),
        [Opcode.ubfe] = ("ubfe", T.U, 0, new[] { T.U, T.U, T.U }),
        [Opcode.ibfe] = ("ibfe", T.I, 0, new[] { T.U, T.U, T.I }),
        [Opcode.bfi] = ("bfi", T.U, 0, new[] { T.U, T.U, T.U, T.U }),
        [Opcode.itof] = ("itof", T.F, 0, new[] { T.I }),
        [Opcode.utof] = ("utof", T.F, 0, new[] { T.U }),
        [Opcode.ftoi] = ("ftoi", T.I, 0, new[] { T.F }),
        [Opcode.ftou] = ("ftou", T.U, 0, new[] { T.F }),
        [Opcode.f16tof32] = ("f16tof32", T.F, 0, new[] { T.U }),
    };

    private readonly DxbcToHlsl _c;
    private readonly Graph _g = new Graph();
    private Dictionary<(char, int, int, int), Node> _state = new Dictionary<(char, int, int, int), Node>();
    private readonly Dictionary<(int, int), Node> _stageInputs = new Dictionary<(int, int), Node>();
    private readonly Dictionary<string, Node> _systemInputs = new Dictionary<string, Node>();
    private readonly Stack<Frame> _frames = new Stack<Frame>();
    private Region _region;
    private int _ord;
    private SHDRInstruction _inst;

    private GraphBuilder(DxbcToHlsl code)
    {
        _c = code;
    }

    public static Graph Build(DxbcToHlsl code)
    {
        code.Prepare();
        var b = new GraphBuilder(code);
        b.Run();
        return b._g;
    }

    private void Run()
    {
        var list = _c.Instructions;
        int last = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (!SHDRInstruction.IsDeclaration(list[i].opcode))
            {
                last = i;
            }
        }
        for (int i = 0; i < list.Count; i++)
        {
            if (SHDRInstruction.IsDeclaration(list[i].opcode))
            {
                continue;
            }
            _ord = i;
            _inst = list[i];
            Handle(i == last);
            Flush();
        }
        if (_frames.Count > 0)
        {
            throw new NotSupportedException("unbalanced if");
        }
        _ord = list.Count;
        Sinks();
        PruneSelects();
    }

    // ---- Nodes and edges

    private Node Make(ValueKind kind, T? type, string op, IList<Arg> args, string name = "")
    {
        var n = new Node { Id = _g.Nodes.Count, Kind = kind, Type = type, Op = op, Name = name, Inst = _ord, Region = _region };
        n.Args = new Node[args.Count];
        n.In = new Edge[args.Count];
        for (int i = 0; i < args.Count; i++)
        {
            n.Args[i] = args[i].N;
            n.In[i] = new Edge { From = args[i].N, To = n, Operand = i, Site = args[i].S, Required = args[i].Req, Region = _region };
            args[i].N.Uses.Add(n.In[i]);
        }
        _g.Nodes.Add(n);
        return n;
    }

    private Node Leaf(ValueKind kind, T? type, string name, int comp, uint bits = 0)
    {
        var n = new Node { Id = _g.Nodes.Count, Kind = kind, Type = type, Name = name, Comp = comp, Bits = bits };
        _g.Nodes.Add(n);
        return n;
    }

    private static Arg A(Node n, Site s, T req) => new Arg { N = n, S = s, Req = req };

    private static Arg Shared(Arg a)
    {
        a.S.Shared = true;
        return a;
    }

    private static T? Merge(T? a, T? b) => a == null ? b : b == null ? a : a == b ? a : T.U;

    // What a register holds that nothing stored in.
    private Node Undefined() => Leaf(ValueKind.Constant, null, "", 0);

    private void Sink(Node from, SinkKind kind, string name, Site site, T req, Home output = null)
    {
        var e = new Edge { From = from, Sink = kind, SinkName = name, Operand = 0, Site = site, Required = req, Region = _region, Out = output };
        from.Uses.Add(e);
        _g.Sinks.Add(e);
    }

    // ---- Operands

    private Arg Read(int opIdx, int position, T req, bool foldNegation = false)
    {
        SHDRInstructionOperand op = _inst.operands[opIdx];
        int sc = DxbcToHlsl.Select(op, new[] { position })[0];
        Site site = Site.Read(_ord, opIdx, position, 0);
        Node n = Base(op, position, sc, site);
        (bool abs, bool neg) = DxbcToHlsl.Modifiers(op);
        if (abs)
        {
            n = Modifier(ValueKind.Abs, n, site, req, opIdx, position, 1);
            site = Site.Read(_ord, opIdx, position, 1);
        }
        if (neg && !foldNegation)
        {
            n = Modifier(ValueKind.Neg, n, site, req, opIdx, position, 2);
            site = Site.Read(_ord, opIdx, position, 2);
        }
        return A(n, site, req);
    }

    private Node Modifier(ValueKind kind, Node of, Site site, T req, int opIdx, int position, int slot)
    {
        Node m = Make(kind, req, "", new[] { A(of, site, req) });
        m.HasRead = true;
        m.ReadSite = Site.Read(_ord, opIdx, position, slot);
        return m;
    }

    private static bool Negated(SHDRInstructionOperand op) => DxbcToHlsl.Modifiers(op).Neg;

    // The value an operand component reads before its modifiers. Reads of registers give the stored value; the others a
    // leaf of their own (a constant buffer member, a constant), or the program's shared leaf for a stage input.
    private Node Base(SHDRInstructionOperand op, int position, int sc, Site site)
    {
        Node leaf;
        switch (op.operand)
        {
            case Operand.Immediate32:
                leaf = Leaf(ValueKind.Constant, null, "", 0, op.immBits.Length == 1 ? op.immBits[0] : op.immBits[position]);
                break;
            case Operand.ConstantBuffer:
                leaf = ConstantBufferLeaf(op, sc);
                break;
            case Operand.ImmediateConstantBuffer:
                if (op.subOperands.Length > 0 && op.subOperands[0] != null)
                {
                    leaf = Make(ValueKind.Op, T.U, "icb", new[] { A(Register(op.subOperands[0], 0), new Site(), T.I) });
                    leaf.Inst = -1;
                    leaf.Region = null;
                }
                else
                {
                    leaf = Leaf(ValueKind.Constant, null, "", 0, _c.Icb[op.arraySizes[0] * 4 + sc]);
                }
                break;
            case Operand.Input:
                return StageInput(_c.InputRegisterOf(op), sc);
            case Operand.InputPrimitiveID:
                return SystemInput("SV_PrimitiveID");
            case Operand.InputCoverageMask:
                return SystemInput("SV_Coverage");
            default:
                return Register(op, sc);
        }
        leaf.HasRead = true;
        leaf.ReadSite = site;
        leaf.Region = _region;
        leaf.Source = new LeafSource { Op = op, Position = position };
        return leaf;
    }

    private Node ConstantBufferLeaf(SHDRInstructionOperand op, int sc)
    {
        int row = DxbcToHlsl.CBufferRow(op, out bool relative);
        if (_c.IsRawCBuffer(op))
        {
            return InputLeaf(op, $"cb{op.arraySizes[0]}", relative ? -1 : row * 4 + sc, T.F, relative);
        }
        DxbcToHlsl.CBufferSlot slot = _c.CBufferSlotOf(op, sc);
        if (slot.Member == null)
        {
            return Leaf(ValueKind.Constant, null, "", 0, 0);
        }
        return InputLeaf(op, slot.Member.Name, slot.Index, slot.Type, relative);
    }

    // An input leaf; with a register in its index, that register's value is its operand.
    private Node InputLeaf(SHDRInstructionOperand op, string name, int comp, T type, bool relative)
    {
        if (!relative)
        {
            return Leaf(ValueKind.Input, type, name, comp);
        }
        Node index = Register(op.subOperands[1], 0);
        Node n = Make(ValueKind.Input, type, "", new[] { A(index, new Site(), T.I) }, name);
        n.Comp = -1;
        n.Inst = -1;
        n.Region = null;
        return n;
    }

    private Node StageInput(int reg, int comp)
    {
        if (_stageInputs.TryGetValue((reg, comp), out Node cached))
        {
            return cached;
        }
        DxbcToHlsl.Element e = _c.InputAt(reg, comp);
        Node n;
        if (e == null)
        {
            n = Leaf(ValueKind.Constant, null, "", 0);
        }
        else
        {
            n = Leaf(ValueKind.Interpolant, e.SysValue == 9 || e.Format == 1 ? T.U : e.Format == 2 ? T.I : T.F, e.Semantic, comp);
            n.Homes.Add(new Home { Inst = -1, Kind = 'v', Reg = reg, Comp = comp });
        }
        return _stageInputs[(reg, comp)] = n;
    }

    private Node SystemInput(string name)
    {
        if (!_systemInputs.TryGetValue(name, out Node n))
        {
            _systemInputs[name] = n = Leaf(ValueKind.Interpolant, T.U, name, 0);
        }
        return n;
    }

    // The stored value of a register component (temps, outputs, indexable temps).
    private Node Register(SHDRInstructionOperand op, int sc)
    {
        switch (op.operand)
        {
            case Operand.Temp:
                return State('r', op.arraySizes[0], 0, sc);
            case Operand.Output:
                return State('o', op.arraySizes[0], 0, sc);
            case Operand.IndexableTemp:
            {
                int x = op.arraySizes[0];
                if (op.subOperands.Length > 1 && op.subOperands[1] != null)
                {
                    var args = new List<Arg> { A(Register(op.subOperands[1], 0), new Site(), T.I) };
                    for (int e = 0; e < _c.IndexableTemps[x].Count; e++)
                    {
                        args.Add(A(State('x', x, e, sc), new Site(), T.U));
                    }
                    return Make(ValueKind.Op, T.U, "xload", args);
                }
                return State('x', x, op.arraySizes[1], sc);
            }
            default:
                throw new NotSupportedException($"source operand {op.operand}");
        }
    }

    private Node State(char kind, int reg, int elem, int comp) =>
        _state.TryGetValue((kind, reg, elem, comp), out Node n) ? n : Undefined();

    // ---- Destinations

    private Dest Dst(SHDRInstructionOperand op)
    {
        int[] comps = op.components == 4 && op.componentMode == 0 ? op.swizzle : new[] { 0 };
        switch (op.operand)
        {
            case Operand.Null:
                return null;
            case Operand.OutputDepth:
            case Operand.OutputDepthGreaterEqual:
            case Operand.OutputDepthLessEqual:
                return new Dest { Kind = 'd', Comps = new[] { 0 } };
            case Operand.Temp:
                return new Dest { Kind = 'r', Reg = op.arraySizes[0], Comps = comps };
            case Operand.Output:
                return new Dest { Kind = 'o', Reg = op.arraySizes[0], Comps = comps };
            case Operand.IndexableTemp:
            {
                var d = new Dest { Kind = 'x', Reg = op.arraySizes[0], Comps = comps };
                if (op.subOperands.Length > 1 && op.subOperands[1] != null)
                {
                    d.Dynamic = Register(op.subOperands[1], 0);
                }
                else
                {
                    d.Elem = op.arraySizes[1];
                }
                return d;
            }
            default:
                throw new NotSupportedException($"destination operand {op.operand}");
        }
    }

    // An instruction reads all its operands before it writes: stores wait for the end of the instruction.
    private void Store(Dest d, int comp, Node n) => _pending.Add((d, comp, n));

    private readonly List<(Dest, int, Node)> _pending = new List<(Dest, int, Node)>();

    private void Flush()
    {
        foreach (var (d, comp, n) in _pending)
        {
            StoreNow(d, comp, n);
        }
        _pending.Clear();
    }

    private void StoreNow(Dest d, int comp, Node n)
    {
        if (d.Kind == 'x' && d.Dynamic != null)
        {
            // Any element may be the one written.
            for (int e = 0; e < _c.IndexableTemps[d.Reg].Count; e++)
            {
                var args = new[] { A(State('x', d.Reg, e, comp), new Site(), T.U), A(n, new Site(), T.U), A(d.Dynamic, new Site(), T.I) };
                Node store = Make(ValueKind.Op, T.U, "xstore", args);
                store.Comp = e;
                _state[('x', d.Reg, e, comp)] = store;
            }
            return;
        }
        _state[(d.Kind, d.Reg, d.Elem, comp)] = n;
        if (n.Homes.Count == 0 || n.Homes[0].Inst == _ord)
        {
            n.Homes.Add(new Home { Inst = _ord, Kind = d.Kind, Reg = d.Reg, Elem = d.Elem, Comp = comp, Region = _region });
        }
    }

    // A computed value r of component comp (-1: shared by the destination's components), as stored: saturated or not.
    private Node Finish(Node r, int comp, StageRole role, bool sat)
    {
        r.Staged = true;
        r.StageComp = comp;
        r.Role = role;
        if (sat && r.Type == T.F)
        {
            return Make(ValueKind.Saturate, T.F, "", new[] { A(r, Site.Stage(_ord, comp, role), T.F) });
        }
        return r;
    }

    // ---- Instructions

    private void Handle(bool last)
    {
        SHDRInstruction inst = _inst;
        var ops = inst.operands;
        bool sat = inst.saturated;
        if (DxbcToHlsl.Simples.TryGetValue(inst.opcode, out DxbcToHlsl.Simple simple))
        {
            Simple(simple);
            return;
        }
        if (Typed.TryGetValue(inst.opcode, out var typed))
        {
            bool saturates = inst.opcode == Opcode.itof || inst.opcode == Opcode.utof || inst.opcode == Opcode.f16tof32;
            TypedOp(typed.Name, typed.Result, typed.Dst, typed.Src, saturates && sat);
            return;
        }
        switch (inst.opcode)
        {
            case Opcode.mov:
                Move(sat);
                break;
            case Opcode.movc:
                MoveConditional(sat);
                break;
            case Opcode.mad:
                MultiplyAdd(sat);
                break;
            case Opcode.dp2:
                Dot(2, sat);
                break;
            case Opcode.dp3:
                Dot(3, sat);
                break;
            case Opcode.dp4:
                Dot(4, sat);
                break;
            case Opcode.sincos:
                foreach (var (index, name, role) in new[] { (0, "sin", StageRole.Pre), (1, "cos", StageRole.Pre2) })
                {
                    Dest d = Dst(ops[index]);
                    if (d == null)
                    {
                        continue;
                    }
                    foreach (int c in d.Comps)
                    {
                        Store(d, c, Finish(Make(ValueKind.Op, T.F, name, new[] { Shared(Read(2, c, T.F)) }), c, role, sat));
                    }
                }
                break;
            case Opcode.udiv:
                foreach (var (index, name) in new[] { (0, "udiv"), (1, "umod") })
                {
                    Dest d = Dst(ops[index]);
                    if (d == null)
                    {
                        continue;
                    }
                    foreach (int c in d.Comps)
                    {
                        Store(d, c, Finish(Make(ValueKind.Op, T.U, name, new[] { Shared(Read(2, c, T.U)), Shared(Read(3, c, T.U)) }), c, StageRole.Pre, false));
                    }
                }
                break;
            case Opcode.sample:
            case Opcode.sample_l:
            case Opcode.sample_b:
            case Opcode.sample_d:
            case Opcode.sample_c:
            case Opcode.sample_c_lz:
            case Opcode.gather4:
                Sample();
                break;
            case Opcode.ld:
            case Opcode.ldms:
                Load();
                break;
            case Opcode.ld_structured:
                BufferRead("ld_structured", 3, new[] { (1, 0), (2, 0) });
                break;
            case Opcode.ld_raw:
                BufferRead("ld_raw", 2, new[] { (1, 0) });
                break;
            case Opcode.resinfo:
                ResourceInfo();
                break;
            case Opcode.discard:
            {
                Arg cond = Read(0, 0, T.U);
                Sink(cond.N, SinkKind.Discard, DxbcToHlsl.Test(inst) ? "nz" : "z", cond.S, T.U);
                foreach (Frame f in _frames)
                {
                    Sink(f.Cond, SinkKind.Discard, "if", new Site { Kind = SiteKind.Join }, T.U);
                }
                break;
            }
            case Opcode.@if:
            {
                Arg cond = Read(0, 0, T.U);
                _frames.Push(new Frame { Cond = cond.N, IfZero = !DxbcToHlsl.Test(inst), Before = new Dictionary<(char, int, int, int), Node>(_state), Outer = _region });
                _region = new Region(_region);
                break;
            }
            case Opcode.@else:
            {
                Frame f = _frames.Peek();
                f.Then = _state;
                _state = new Dictionary<(char, int, int, int), Node>(f.Before);
                _region = new Region(f.Outer);
                break;
            }
            case Opcode.endif:
                Join();
                break;
            case Opcode.ret:
                if (!last || _frames.Count > 0)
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
                throw new NotSupportedException($"instruction {inst.opcode}");
        }
    }

    private void Simple(DxbcToHlsl.Simple s)
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        T stored = s.Stored;
        bool sat = _inst.saturated && stored == T.F && s.Shape != DxbcToHlsl.Shape.Cmp;
        ValueKind kind = ValueKind.Op;
        if (s.Shape == DxbcToHlsl.Shape.Bin && s.Type == T.F)
        {
            kind = s.Hlsl == "+" ? ValueKind.Add : s.Hlsl == "*" ? ValueKind.Mul : ValueKind.Div;
        }
        foreach (int c in d.Comps)
        {
            var args = new List<Arg>();
            for (int j = 1; j < ops.Count; j++)
            {
                args.Add(Read(j, c, s.Type));
            }
            Store(d, c, Finish(Make(kind, stored, _inst.opcode.ToString(), args), c, StageRole.Pre, sat));
        }
    }

    private void TypedOp(string name, T result, int dst, T[] src, bool sat)
    {
        Dest d = Dst(_inst.operands[dst]);
        if (d == null)
        {
            return;
        }
        foreach (int c in d.Comps)
        {
            var args = new List<Arg>();
            for (int j = 0; j < src.Length; j++)
            {
                args.Add(Read(dst + 1 + j, c, src[j]));
            }
            Store(d, c, Finish(Make(ValueKind.Op, result, name, args), c, StageRole.Pre, sat));
        }
    }

    private void Move(bool sat)
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        T t = sat || DxbcToHlsl.Modified(ops[1]) ? T.F : T.U;
        foreach (int c in d.Comps)
        {
            Arg a = Read(1, c, t);
            Store(d, c, sat ? Make(ValueKind.Saturate, T.F, "", new[] { a }) : a.N);
        }
    }

    private void MoveConditional(bool sat)
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        T t = sat || DxbcToHlsl.Modified(ops[2]) || DxbcToHlsl.Modified(ops[3]) ? T.F : T.U;
        foreach (int c in d.Comps)
        {
            Arg cond = Read(1, c, T.U), a = Read(2, c, t), b = Read(3, c, t);
            Node n = Make(ValueKind.Select, Merge(a.N.Type, b.N.Type), "movc", new[] { cond, a, b });
            Store(d, c, Finish(n, c, StageRole.Pre, sat));
        }
    }

    private void MultiplyAdd(bool sat)
    {
        Dest d = Dst(_inst.operands[0]);
        if (d == null)
        {
            return;
        }
        foreach (int c in d.Comps)
        {
            Node product = Make(ValueKind.Mul, T.F, "mad", new[] { Read(1, c, T.F), Read(2, c, T.F) });
            product.Staged = true;
            product.StageComp = c;
            product.Role = StageRole.Mul;
            Node sum = Make(ValueKind.Add, T.F, "mad", new[] { A(product, Site.Stage(_ord, c, StageRole.Mul), T.F), Read(3, c, T.F) });
            Store(d, c, Finish(sum, c, StageRole.Pre, sat));
        }
    }

    // The dot product is the unsigned value; the negations of its operands make Sign and a Neg value after it.
    private void Dot(int n, bool sat)
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        var args = new List<Arg>();
        for (int i = 0; i < n; i++)
        {
            args.Add(Read(1, i, T.F, true));
        }
        for (int i = 0; i < n; i++)
        {
            args.Add(Read(2, i, T.F, true));
        }
        Node dot = Make(ValueKind.Dot, T.F, "dp" + n, args);
        dot.ArgsA = n;
        dot.Sign = Negated(ops[1]) ^ Negated(ops[2]) ? -1 : 1;
        Node result = dot;
        if (dot.Sign < 0)
        {
            dot.Staged = true;
            dot.StageComp = -1;
            dot.Role = StageRole.Dot;
            result = Make(ValueKind.Neg, T.F, "", new[] { A(dot, Site.Stage(_ord, -1, StageRole.Dot), T.F) });
        }
        Node stored = Finish(result, -1, StageRole.Pre, sat);
        foreach (int c in d.Comps)
        {
            Store(d, c, stored);
        }
    }

    private void Sample()
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        DxbcToHlsl.Resource r = _c.ResourceAt(ops[2]);
        bool scalar = _inst.opcode == Opcode.sample_c || _inst.opcode == Opcode.sample_c_lz;
        int[] swz = DxbcToHlsl.Select(ops[2], new[] { 0, 1, 2, 3 });
        bool sat = _inst.saturated && r.Return == T.F;
        Node One(int comp)
        {
            var args = new List<Arg>();
            for (int i = 0; i < DxbcToHlsl.Coords(r.Dim); i++)
            {
                args.Add(Shared(Read(1, i, T.F)));
            }
            switch (_inst.opcode)
            {
                case Opcode.sample_l:
                case Opcode.sample_b:
                case Opcode.sample_c:
                case Opcode.sample_c_lz:
                    args.Add(Shared(Read(4, 0, T.F)));
                    break;
                case Opcode.sample_d:
                    for (int j = 4; j <= 5; j++)
                    {
                        for (int i = 0; i < DxbcToHlsl.DerivCoords(r.Dim); i++)
                        {
                            args.Add(Shared(Read(j, i, T.F)));
                        }
                    }
                    break;
            }
            Node n = Make(ValueKind.Texture, r.Return, _inst.opcode.ToString(), args, r.Name);
            n.Comp = scalar ? 0 : swz[comp];
            return n;
        }
        if (scalar)
        {
            Node stored = Finish(One(0), -1, StageRole.Pre, sat);
            foreach (int c in d.Comps)
            {
                Store(d, c, stored);
            }
            return;
        }
        foreach (int c in d.Comps)
        {
            Store(d, c, Finish(One(c), c, StageRole.Pre, sat));
        }
    }

    private void Load()
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        DxbcToHlsl.Resource r = _c.ResourceAt(ops[2]);
        int[] swz = DxbcToHlsl.Select(ops[2], new[] { 0, 1, 2, 3 });
        int n = DxbcToHlsl.Coords(r.Dim);
        foreach (int c in d.Comps)
        {
            var args = new List<Arg>();
            if (r.Dim == ResourceDimension.buffer)
            {
                args.Add(Shared(Read(1, 0, T.I)));
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    args.Add(Shared(Read(1, i, T.I)));
                }
                args.Add(Shared(_inst.opcode == Opcode.ldms ? Read(3, 0, T.I) : Read(1, 3, T.I)));
            }
            Node t = Make(ValueKind.Texture, r.Return, _inst.opcode.ToString(), args, r.Name);
            t.Comp = swz[c];
            Store(d, c, Finish(t, c, StageRole.Pre, false));
        }
    }

    // A read of a structured or raw buffer: its value depends on the index operands (operand, position).
    private void BufferRead(string name, int resourceOperand, (int Op, int Position)[] sources)
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        string buffer = _c.ResourceAt(ops[resourceOperand]).Name;
        foreach (int c in d.Comps)
        {
            var args = sources.Select(s => Shared(Read(s.Op, s.Position, T.U))).ToList();
            Store(d, c, Finish(Make(ValueKind.Op, T.U, name, args, buffer), c, StageRole.Pre, false));
        }
    }

    private void ResourceInfo()
    {
        var ops = _inst.operands;
        Dest d = Dst(ops[0]);
        if (d == null)
        {
            return;
        }
        T type = (int)((_inst.tokens[0] >> 11) & 3) == 2 ? T.U : T.F;
        string resource = _c.ResourceAt(ops[2]).Name;
        foreach (int c in d.Comps)
        {
            Node n = Make(ValueKind.Op, type, "resinfo", new[] { Shared(Read(1, 0, T.U)) }, resource);
            Store(d, c, Finish(n, c, StageRole.Pre, _inst.saturated && type == T.F));
        }
    }

    // endif: a register that differs between the branches becomes a Select of the condition and both values.
    private void Join()
    {
        Frame f = _frames.Pop();
        var thenState = f.Then ?? _state;
        var elseState = f.Then == null ? f.Before : _state;
        _region = f.Outer;
        _state = new Dictionary<(char, int, int, int), Node>(elseState);
        var join = new Site { Kind = SiteKind.Join };
        foreach (var key in thenState.Keys.Concat(elseState.Keys).Distinct().ToList())
        {
            thenState.TryGetValue(key, out Node tv);
            elseState.TryGetValue(key, out Node ev);
            if (tv == ev)
            {
                continue;
            }
            tv = tv ?? Undefined();
            ev = ev ?? Undefined();
            // Args: the condition, the value when it is set, the value when it is clear.
            Node select = Make(ValueKind.Select, Merge(tv.Type, ev.Type), "if",
                new[] { A(f.Cond, join, T.U), A(f.IfZero ? ev : tv, join, T.U), A(f.IfZero ? tv : ev, join, T.U) });
            _state[key] = select;
            select.Homes.Add(new Home { Inst = _ord, Kind = key.Item1, Reg = key.Item2, Elem = key.Item3, Comp = key.Item4, Region = _region });
        }
    }

    private void Sinks()
    {
        var exit = new Site { Kind = SiteKind.Exit };
        foreach (DxbcToHlsl.Element e in _c.Outputs)
        {
            if (e.Register < 0)
            {
                Sink(State('d', 0, 0, 0), SinkKind.Output, e.Semantic, exit, T.F, new Home { Inst = _ord, Kind = 'd' });
                continue;
            }
            for (int c = 0; c < 4; c++)
            {
                if ((e.Mask >> c & 1) == 1)
                {
                    Sink(State('o', e.Register, 0, c), SinkKind.Output, e.Semantic, exit, e.Format == 3 ? T.F : T.U, new Home { Inst = _ord, Kind = 'o', Reg = e.Register, Comp = c });
                }
            }
        }
    }

    // Joins nothing reads are no values.
    private void PruneSelects()
    {
        bool removed = true;
        while (removed)
        {
            removed = false;
            foreach (Node n in _g.Nodes.Where(n => n.Kind == ValueKind.Select && n.Uses.Count == 0).ToList())
            {
                foreach (Edge e in n.In)
                {
                    e.From.Uses.Remove(e);
                }
                _g.Nodes.Remove(n);
                removed = true;
            }
        }
        for (int i = 0; i < _g.Nodes.Count; i++)
        {
            _g.Nodes[i].Id = i;
        }
    }
}
