using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using ShaderLoader.Decompile;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Edits;

public enum ValueKind { Input, Interpolant, Constant, Add, Mul, Div, Neg, Abs, Saturate, Dot, Select, Texture, Op }

// Where a value goes besides other values.
public enum SinkKind { None, Output, Discard }

internal enum SiteKind { None, Read, Stage, Join, Exit }

// Where a value is consumed in the printed code. Read: operand Op of instruction Inst at position Comp, after the
// read (Slot 0), abs (1) or negation (2). Stage: a value inside the instruction. Shared: another value is consumed
// at the same place, so this one alone can't be replaced there.
internal struct Site
{
    public SiteKind Kind;
    public int Inst, Op, Comp, Slot;
    public InnerRole Role;
    public bool Shared;

    public static Site Read(int inst, int op, int comp, int slot) => new Site { Kind = SiteKind.Read, Inst = inst, Op = op, Comp = comp, Slot = slot };

    public static Site Stage(int inst, int comp, InnerRole role) => new Site { Kind = SiteKind.Stage, Inst = inst, Comp = comp, Role = role };
}

// A register component that holds a value after instruction Inst (-1: the program's entry).
internal sealed class Home
{
    public int Inst;
    public char Kind; // r temp, o output, d depth, x indexable temp, v stage input
    public int Reg, Elem, Comp;
    public Region Region;
}

internal sealed class Region
{
    public readonly Region Parent;

    public Region(Region parent)
    {
        Parent = parent;
    }

    // Whether code in other runs after code here has run (same or an enclosing branch).
    public bool Encloses(Region other)
    {
        for (Region r = other; r != null; r = r.Parent)
        {
            if (r == this)
            {
                return true;
            }
        }
        return false;
    }
}

// An operand of a value: the value used, who uses it, and where.
internal sealed class Edge
{
    public Node From, To; // To is null for a sink
    public SinkKind Sink;
    public string SinkName = "";
    public int Operand;
    public Site Site;
    public ScalarType Required;
    public Region Region;   // where the use runs
    public Home Out;        // an output sink: the register component it reads
}

internal sealed class Node
{
    public int Id;
    public ValueKind Kind;
    public string Op = "";        // the instruction of an Op or Texture value
    public string Name = "";      // an input member, a stage input's semantic or a texture
    public int Comp;              // the leaf's component, or the texture component read
    public uint Bits;             // a constant
    public ScalarType? Type;               // null: bits of no known type (a constant)
    public Node[] Args = new Node[0];
    public Edge[] In = new Edge[0];
    public int ArgsA;             // a dot: the first ArgsA args are one side, the rest the other
    public int Sign = 1;          // a dot: the sign of its operands' negations
    public int Inst = -1;         // computed by this instruction; -1: at hand everywhere
    public Region Region;
    public List<Edge> Uses = new List<Edge>();
    public List<Home> Homes = new List<Home>();
    public bool Staged;           // computed inside instruction Inst, as role Role of component StageComp
    public int StageComp;
    public InnerRole Role;
    public bool HasRead;          // read at ReadSite (a leaf or modifier of an operand)
    public Site ReadSite;
    public LeafSource Source;

    public bool Global => Kind == ValueKind.Input || Kind == ValueKind.Interpolant || Kind == ValueKind.Constant;
    // Computed as a float; bits of no known type (constants) only when everything reads them as floats.
    public bool Float => Type == ScalarType.Float || (Type == null && Uses.Count > 0 && Uses.All(e => e.Required == ScalarType.Float));
}

// The operand and source component of a leaf read, to print it again.
internal struct LeafSource
{
    public SHDRInstructionOperand Op;
    public int Position;
}

internal sealed class Graph
{
    public readonly List<Node> Nodes = new List<Node>();
    public readonly List<Edge> Sinks = new List<Edge>();
    // Stage input components the program's code never reads, made by Program.Interpolant; they have no uses.
    public readonly Dictionary<(string, int), Node> Unread = new Dictionary<(string, int), Node>();
}
