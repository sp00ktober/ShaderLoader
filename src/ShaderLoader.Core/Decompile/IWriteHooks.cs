namespace ShaderLoader.Decompile;

// Where inside one instruction a value is replaced: the product of a mad or the unsigned dot, the result before
// saturation, and the second result of sincos.
public enum StageRole { Mul, Pre, Dot, Pre2 }

// Positions of After lines besides instructions: in main() after the stage inputs are copied, and after run().
public static class HookPosition
{
    public const int Entry = -1;
    public const int Exit = int.MaxValue;
}

// What DxbcToHlsl.Write asks of the edits of one program. Instructions are numbered as in the decoded instruction list;
// See HookPosition.
public interface IWriteHooks
{
    // Declarations placed after the resources and before run(): new inputs and the prelude. May be empty.
    string Header(DxbcToHlsl code);

    // The statement main() runs instead of run(); null keeps it.
    string EntryStatement { get; }

    // The text a read of a constant buffer member gives instead; null keeps the member.
    string ReadMember(string name);
    bool ZeroMember(string name);
    bool ZeroTexture(string name);

    // Whether the operand has a replaced read: at any slot (-1), or after the read (0), abs (1) or negation (2).
    bool Touches(int inst, int operand, int slot);

    // The float text that replaces the read at slot of the operand's component at position (the destination component
    // the printer asks for), or null. game is the value before.
    string Read(int inst, int operand, int position, int slot, string game);

    // Whether the value of role in the instruction is replaced at comp (-1: the result is one value for all components),
    // and its replacement.
    bool Touched(int inst, int comp, StageRole role);

    string Stage(int inst, int comp, StageRole role, string game);

    // Statements after an instruction (or Entry, Exit): write-backs of replaced values and copies for arguments.
    IEnumerable<string> After(int pos);

    // Variables declared at the top of run().
    IEnumerable<string> Locals(DxbcToHlsl code);
}
