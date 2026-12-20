using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using ShaderLoader.Decompile;

namespace ShaderLoader.Edits;

public enum ValueKind { Input, Interpolant, Constant, Add, Mul, Div, Neg, Abs, Saturate, Dot, Select, Texture, Op }

// Where a value goes besides other values.
public enum SinkKind { None, Output, Discard }

internal enum SiteKind { None, Read, Inner, Join, Exit }

// Where a value is consumed in the printed code. Read: operand OperandIndex of instruction InstructionIndex at position
// Component, at a step of the read. Inner: a value inside the instruction. Shared: another value is consumed at the same
// place, so this one alone can't be replaced there.
internal record struct Site(SiteKind Kind, int InstructionIndex, int OperandIndex, int Component, ReadStep ReadStep, InnerRole InnerRole, bool Shared)
{
    public static Site None => default;

    // A use at the join of if/else branches.
    public static Site AtJoin => new Site { Kind = SiteKind.Join };

    // A use by a stage output, after run().
    public static Site AtExit => new Site { Kind = SiteKind.Exit };

    public static Site Read(int instructionIndex, int operandIndex, int component, ReadStep readStep) =>
        new Site { Kind = SiteKind.Read, InstructionIndex = instructionIndex, OperandIndex = operandIndex, Component = component, ReadStep = readStep };

    public static Site Inner(int instructionIndex, int component, InnerRole role) =>
        new Site { Kind = SiteKind.Inner, InstructionIndex = instructionIndex, Component = component, InnerRole = role };
}

// Where the printed code keeps a value: a component of a register (the array element only of indexable temps).
internal enum RegisterFile { Temp, Output, Depth, IndexableTemp, StageInput }

internal record struct RegisterComponent(RegisterFile File, int Register, int ArrayIndex, int Component);

// A register component that holds a value after the instruction (-1: the program's entry).
internal sealed class Home
{
    public int InstructionIndex;
    public RegisterComponent Place;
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
        for (Region region = other; region != null; region = region.Parent)
        {
            if (region == this)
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
    public int OperandIndex;
    public Site Site;
    public ScalarType Required;
    public Region Region;       // where the use runs
    public Home OutputRegister; // an output sink: the register component it reads
}

internal sealed class Node
{
    public int Id;
    public ValueKind Kind;
    public string Operation = ""; // the instruction of an Op or Texture value
    public string Name = "";      // an input member, a stage input's semantic or a texture
    public int Component;         // the leaf's component, or the texture component read
    public uint Bits;             // a constant
    public ScalarType? Type;      // null: bits of no known type (a constant)
    public Node[] Args = Array.Empty<Node>();
    public Edge[] Operands = Array.Empty<Edge>(); // Args[i] is Operands[i].From
    public int FirstSideCount;    // a dot: the first FirstSideCount args are one side, the rest the other
    public int Sign = 1;          // a dot: the sign of its operands' negations
    public int InstructionIndex = -1; // computed by this instruction; -1: at hand everywhere
    public Region Region;
    public List<Edge> Uses = new List<Edge>();
    public List<Home> Homes = new List<Home>();
    public bool IsInner;          // computed inside the instruction, as InnerRole of component InnerComponent
    public int InnerComponent;
    public InnerRole InnerRole;
    public bool HasRead;          // read at ReadSite (a leaf or modifier of an operand)
    public Site ReadSite;
    public LeafSource Source;

    public bool IsAvailableEverywhere => Kind == ValueKind.Input || Kind == ValueKind.Interpolant || Kind == ValueKind.Constant;

    // Computed as a float; bits of no known type (constants) only when everything reads them as floats.
    public bool IsFloat => Type == ScalarType.Float || (Type == null && Uses.Count > 0 && Uses.All(e => e.Required == ScalarType.Float));
}

// The operand and source component of a leaf read, to print it again.
internal struct LeafSource
{
    public SHDRInstructionOperand Operand;
    public int Position;
}

internal sealed class Graph
{
    public readonly List<Node> Nodes = new List<Node>();
    public readonly List<Edge> Sinks = new List<Edge>();

    // Stage input components the program's code never reads, made by Program.Interpolant; they have no uses.
    public readonly Dictionary<(string, int), Node> Unread = new Dictionary<(string, int), Node>();
}
