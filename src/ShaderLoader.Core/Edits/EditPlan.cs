using System.Text;
using System.Text.RegularExpressions;
using ShaderLoader.Decompile;
using T = ShaderLoader.Decompile.DxbcToHlsl.T;

namespace ShaderLoader.Edits;

// What an edit set adds to every program it changes: the mod's functions and its own inputs.
internal sealed class SetParts
{
    public string Id = "";
    public readonly List<string> Prelude = new List<string>();
    public readonly List<(string Type, string Name, int Count)> Inputs = new List<(string, string, int)>();
    public readonly List<(string Type, string Name)> Textures = new List<(string, string)>();
}

// The edits of one program, and what the printer asks of them (IWriteHooks). Replacements are checked when made, so the
// edit that is wrong throws; Seal turns them into the tables the printer reads.
//
// A value replaced for all its uses is written back to the register that holds it, right after its instruction (or the
// join, or main()'s start for stage inputs); one inside an instruction (the product of a mad, an operand's modifier or
// read) is replaced there. A replaced use is replaced at its operand. Arguments are copies assigned where they are
// computed, since registers are reused.
internal sealed class EditPlan : IWriteHooks
{
    private sealed class Repl
    {
        public string Expr;
        public Node[][] Args;
    }

    private struct Place
    {
        public (int, int, int, int) Key;
        public int Inst;
        public Region Region;
        public Site Site;
        public bool Inline;
    }

    private readonly SetParts _set;
    private readonly Dictionary<Node, Repl> _all = new Dictionary<Node, Repl>();
    private readonly Dictionary<Edge, Repl> _uses = new Dictionary<Edge, Repl>();
    private readonly Dictionary<string, string> _members = new Dictionary<string, string>();
    private readonly HashSet<string> _zero = new HashSet<string>();
    private readonly HashSet<(int, int, int, int)> _claimed = new HashSet<(int, int, int, int)>();
    private readonly HashSet<Node> _copies = new HashSet<Node>();
    private string _entry;

    // Tables for the printer.
    private readonly Dictionary<(int Inst, int Op, int Position), Repl[]> _reads = new Dictionary<(int, int, int), Repl[]>();
    private readonly HashSet<(int Inst, int Op)> _touchedOperands = new HashSet<(int, int)>();
    private readonly Dictionary<(int Inst, int Comp, StageRole Role), (Node Node, Repl Repl)> _stages = new Dictionary<(int, int, StageRole), (Node, Repl)>();
    private readonly HashSet<(int Inst, int Comp)> _touchedStages = new HashSet<(int, int)>();
    private readonly Dictionary<int, List<string>> _after = new Dictionary<int, List<string>>();

    public Program Owner;

    public EditPlan(SetParts set)
    {
        _set = set;
    }

    public EditPlan Clone()
    {
        var c = new EditPlan(_set) { _entry = _entry };
        foreach (var kv in _all) c._all[kv.Key] = kv.Value;
        foreach (var kv in _uses) c._uses[kv.Key] = kv.Value;
        foreach (var kv in _members) c._members[kv.Key] = kv.Value;
        c._zero.UnionWith(_zero);
        c._claimed.UnionWith(_claimed);
        c._copies.UnionWith(_copies);
        return c;
    }

    public bool IsReplaced(Node n) => _all.ContainsKey(n);

    public bool IsReplaced(Edge e) => _uses.ContainsKey(e);

    public bool IsZeroed(Node n) => (n.Kind == ValueKind.Input || n.Kind == ValueKind.Texture) && _zero.Contains(n.Name);

    // ---- Edits

    public void ReadMember(string name, string expr)
    {
        if (!Owner.Code.HasMember(name))
        {
            throw Owner.Fail($"Read(\"{name}\"): the program has no such input");
        }
        _members[name] = expr;
    }

    public void Zero(IEnumerable<string> names) => _zero.UnionWith(names);

    public void SetEntry(string hlsl) => _entry = hlsl;

    public void ReplaceAll(Node n, string expr, Value[] args)
    {
        RequireFloat(n);
        if (_all.ContainsKey(n))
        {
            throw Owner.Fail($"the {n.Kind} value is replaced twice");
        }
        Place place = PlaceOf(n);
        var repl = new Repl { Expr = expr, Args = Check(args, place) };
        Claim(place);
        _all[n] = repl;
    }

    public void ReplaceUses(List<Use> uses, string expr, Value[] args)
    {
        if (uses.Count == 0)
        {
            throw Owner.Fail("Replace: no uses to replace");
        }
        foreach (Use use in uses)
        {
            Edge e = use.E;
            RequireFloat(e.From);
            if (_uses.ContainsKey(e))
            {
                throw Owner.Fail("a use is replaced twice");
            }
            Place place = PlaceOf(e);
            var repl = new Repl { Expr = expr, Args = Check(args, place) };
            Claim(place);
            _uses[e] = repl;
        }
    }

    private void RequireFloat(Node n)
    {
        if (!n.Float)
        {
            throw Owner.Fail($"Replace: the value is not a float ({n.Kind}{(n.Type == null ? "" : " of " + n.Type)}): integers and masks stay the game's");
        }
    }

    private void Claim(Place place)
    {
        if (!_claimed.Add(place.Key))
        {
            throw Owner.Fail("a place in the code is replaced twice");
        }
    }

    private Place PlaceOf(Node n)
    {
        if (n.Homes.Count > 0)
        {
            Home h = n.Homes[0];
            return new Place { Key = (0, n.Id, 0, 0), Inst = h.Inst, Region = h.Region };
        }
        if (n.Staged)
        {
            return new Place { Key = (1, n.Inst, n.StageComp, (int)n.Role), Inst = n.Inst, Region = n.Region, Inline = true, Site = Site.Stage(n.Inst, n.StageComp, n.Role) };
        }
        if (n.HasRead)
        {
            return ReadPlace(n.ReadSite, n.Region);
        }
        throw Owner.Fail($"Replace: the {n.Kind} value is not stored anywhere, so there is no place to replace it");
    }

    private Place PlaceOf(Edge e)
    {
        if (e.Site.Shared)
        {
            throw Owner.Fail("Replace: the use shares its read with other values; replace the value instead");
        }
        switch (e.Site.Kind)
        {
            case SiteKind.Read:
                return ReadPlace(e.Site, e.Region);
            case SiteKind.Stage:
                return new Place { Key = (1, e.Site.Inst, e.Site.Comp, (int)e.Site.Role), Inst = e.Site.Inst, Region = e.Region, Inline = true, Site = e.Site };
            case SiteKind.Exit:
                return new Place { Key = (3, _uses.Count + Owner.G.Sinks.IndexOf(e), 0, 0), Inst = int.MaxValue, Region = null, Site = e.Site };
            default:
                throw Owner.Fail("Replace: a use at a join of if/else branches or in an index can't be replaced alone; replace the value instead");
        }
    }

    private static Place ReadPlace(Site s, Region region) =>
        new Place { Key = (2, s.Inst, s.Op, s.Comp * 4 + s.Slot), Inst = s.Inst, Region = region, Inline = true, Site = s };

    // The vectors of the args, each checked to be available at the place.
    private Node[][] Check(Value[] args, Place place)
    {
        var result = new Node[args.Length][];
        for (int i = 0; i < args.Length; i++)
        {
            result[i] = args[i].Nodes;
            foreach (Node a in args[i].Nodes)
            {
                CheckArg(a, place, i + 1);
            }
        }
        foreach (Node[] vec in result)
        {
            _copies.UnionWith(vec.Where(a => a.Kind != ValueKind.Constant));
        }
        return result;
    }

    private void CheckArg(Node a, Place place, int index)
    {
        if (a.Kind == ValueKind.Constant)
        {
            return;
        }
        if (a.Global)
        {
            bool usable = a.Kind == ValueKind.Input ? a.Args.Length == 0 && a.Source.Op != null : a.Homes.Count > 0;
            if (!usable)
            {
                throw Owner.Fail($"Replace: argument {{{index}}} (a {a.Kind}) can't be read at the start of the program");
            }
            return;
        }
        if (a.Homes.Count == 0)
        {
            throw Owner.Fail($"Replace: argument {{{index}}} (a {a.Kind}) lives inside an instruction and has no register to copy");
        }
        Home h = a.Homes[0];
        if (h.Inst >= place.Inst || !(h.Region == null || h.Region.Encloses(place.Region)))
        {
            throw Owner.Fail($"Replace: argument {{{index}}} (a {a.Kind}) is not computed before the place on every path");
        }
    }

    // ---- Tables

    // Checks nothing more; builds what the printer reads. Safe to call again.
    public void Seal()
    {
        _reads.Clear();
        _touchedOperands.Clear();
        _stages.Clear();
        _touchedStages.Clear();
        _after.Clear();
        var writes = new SortedDictionary<int, List<(Node, Repl)>>();
        var exits = new List<string>();
        void AtSite(Node n, Repl r, Site s, bool node)
        {
            if (s.Kind == SiteKind.Read)
            {
                if (!_reads.TryGetValue((s.Inst, s.Op, s.Comp), out Repl[] slots))
                {
                    _reads[(s.Inst, s.Op, s.Comp)] = slots = new Repl[3];
                }
                slots[s.Slot] = r;
                _touchedOperands.Add((s.Inst, s.Op));
            }
            else
            {
                _stages[(s.Inst, s.Comp, s.Role)] = (n, r);
                _touchedStages.Add((s.Inst, s.Comp));
            }
        }
        foreach (var kv in _all.OrderBy(k => k.Key.Id))
        {
            Node n = kv.Key;
            if (n.Homes.Count > 0)
            {
                if (!writes.TryGetValue(n.Homes[0].Inst, out var list))
                {
                    writes[n.Homes[0].Inst] = list = new List<(Node, Repl)>();
                }
                list.Add((n, kv.Value));
            }
            else
            {
                AtSite(n, kv.Value, n.Staged ? Site.Stage(n.Inst, n.StageComp, n.Role) : n.ReadSite, true);
            }
        }
        foreach (var kv in _uses)
        {
            if (kv.Key.Site.Kind == SiteKind.Exit)
            {
                Home o = kv.Key.Out;
                string lhs = o.Kind == 'd' ? "oDepth" : $"o{o.Reg}.{DxbcToHlsl.Components[o.Comp]}";
                string expr = Expand(kv.Value, DxbcToHlsl.Cast(lhs, o.Kind == 'd' ? T.F : T.U, T.F));
                exits.Add($"{lhs} = {DxbcToHlsl.Cast(expr, T.F, o.Kind == 'd' ? T.F : T.U)};");
            }
            else
            {
                AtSite(kv.Key.From, kv.Value, kv.Key.Site, false);
            }
        }
        foreach (var kv in writes)
        {
            foreach (var (n, r) in kv.Value)
            {
                foreach (var group in n.Homes.Where(h => h.Inst == kv.Key).GroupBy(h => (h.Kind, h.Reg, h.Elem)))
                {
                    Home first = group.OrderBy(h => h.Comp).First();
                    T storage = Storage(first);
                    string expr = Expand(r, DxbcToHlsl.Cast(Lhs(first, new[] { first.Comp }), storage, T.F));
                    Add(kv.Key, $"{Lhs(first, group.Select(h => h.Comp).OrderBy(c => c).ToArray())} = {DxbcToHlsl.Cast(expr, T.F, storage)};");
                }
            }
        }
        foreach (Node n in _copies.Where(n => !n.Global).OrderBy(n => n.Id))
        {
            Home h = n.Homes[0];
            Add(h.Inst, $"a{n.Id} = {DxbcToHlsl.Cast(Lhs(h, new[] { h.Comp }), Storage(h), VarType(n))};");
        }
        if (exits.Count > 0)
        {
            _after[HookPosition.Exit] = exits;
        }
    }

    private void Add(int pos, string line)
    {
        if (!_after.TryGetValue(pos, out var list))
        {
            _after[pos] = list = new List<string>();
        }
        list.Add(line);
    }

    private static T Storage(Home h) => h.Kind == 'v' || h.Kind == 'd' ? T.F : T.U;

    private static T VarType(Node n) => n.Type ?? T.F;

    private static string Lhs(Home h, int[] comps)
    {
        string swz = string.Concat(comps.Select(c => DxbcToHlsl.Components[c]));
        switch (h.Kind)
        {
            case 'd':
                return "oDepth";
            case 'x':
                return $"x{h.Reg}[{h.Elem}].{swz}";
            default:
                return $"{h.Kind}{h.Reg}.{swz}";
        }
    }

    // ---- Text

    private static readonly Regex Slot = new Regex(@"\{(\d+)\}");

    // The expression with {0} the game's text and {n} the n-th arg.
    private string Expand(Repl r, string game)
    {
        return Slot.Replace(r.Expr, m =>
        {
            int i = int.Parse(m.Groups[1].Value);
            if (i == 0)
            {
                return DxbcToHlsl.Paren(game);
            }
            if (i > r.Args.Length)
            {
                throw Owner.Fail($"Replace: the expression uses {{{i}}} but has {r.Args.Length} args");
            }
            return ArgText(r.Args[i - 1]);
        });
    }

    private string ArgText(Node[] vec)
    {
        var parts = vec.Select(a => a.Kind == ValueKind.Constant ? DxbcToHlsl.ConstantText(a.Bits, T.F) : $"a{a.Id}").ToList();
        if (parts.Count == 1)
        {
            return parts[0];
        }
        return $"{DxbcToHlsl.TypeOf(vec[0].Type ?? T.F, parts.Count)}({string.Join(", ", parts)})";
    }

    // ---- IWriteHooks

    public string Header(DxbcToHlsl code)
    {
        var sb = new StringBuilder();
        var inputs = _set.Inputs.Where(i => !code.HasMember(i.Name)).ToList();
        if (inputs.Count > 0)
        {
            sb.AppendLine($"cbuffer SL_{DxbcToHlsl.Identifier(_set.Id)} : register(b{code.FreeCBuffer(new int[0])})");
            sb.AppendLine("{");
            foreach (var (type, name, count) in inputs)
            {
                sb.AppendLine($"    {type} {name}{(count > 0 ? $"[{count}]" : "")};");
            }
            sb.AppendLine("};");
        }
        var taken = new List<int>();
        foreach (var (type, name) in _set.Textures.Where(t => !code.HasResource(t.Name)))
        {
            int slot = code.FreeTexture(taken);
            taken.Add(slot);
            sb.AppendLine($"{type} {name} : register(t{slot});");
        }
        foreach (string p in _set.Prelude)
        {
            sb.AppendLine(p);
        }
        return sb.ToString().TrimEnd('\r', '\n');
    }

    public string EntryStatement => _entry;

    public string ReadMember(string name) => _members.TryGetValue(name, out string expr) ? expr : null;

    public bool ZeroMember(string name) => _zero.Contains(name);

    public bool ZeroTexture(string name) => _zero.Contains(name);

    public bool Touches(int inst, int operand) => _touchedOperands.Contains((inst, operand));

    public string Read(int inst, int operand, int position, string game, bool abs, bool neg)
    {
        if (!_reads.TryGetValue((inst, operand, position), out Repl[] slots))
        {
            return null;
        }
        string text = slots[0] != null ? Expand(slots[0], game) : game;
        if (abs)
        {
            text = $"abs({text})";
            if (slots[1] != null)
            {
                text = Expand(slots[1], text);
            }
        }
        if (neg)
        {
            text = $"-{DxbcToHlsl.Paren(text)}";
            if (slots[2] != null)
            {
                text = Expand(slots[2], text);
            }
        }
        return text;
    }

    public bool Touched(int inst, int comp) => _touchedStages.Contains((inst, comp));

    public string Stage(int inst, int comp, StageRole role, string game)
    {
        if (!_stages.TryGetValue((inst, comp, role), out var s))
        {
            return null;
        }
        // The game's text of a negated dot is the negation of the unsigned dot the edit sees.
        if (role == StageRole.Dot && s.Node.Sign < 0)
        {
            return $"-{DxbcToHlsl.Paren(Expand(s.Repl, $"-{DxbcToHlsl.Paren(game)}"))}";
        }
        return Expand(s.Repl, game);
    }

    public IEnumerable<string> After(int pos) => _after.TryGetValue(pos, out var lines) ? lines : null;

    public IEnumerable<string> Locals(DxbcToHlsl code)
    {
        foreach (Node n in _copies.Where(n => n.Kind != ValueKind.Constant).OrderBy(n => n.Id))
        {
            string type = DxbcToHlsl.TypeOf(VarType(n), 1);
            if (!n.Global)
            {
                yield return $"{type} a{n.Id} = 0;";
            }
            else
            {
                string text = n.Kind == ValueKind.Input ? code.ReadText(n.Source.Op, n.Source.Position) : $"v{n.Homes[0].Reg}.{DxbcToHlsl.Components[n.Homes[0].Comp]}";
                yield return $"{type} a{n.Id} = {DxbcToHlsl.Cast(text, T.F, VarType(n))};";
            }
        }
    }
}
