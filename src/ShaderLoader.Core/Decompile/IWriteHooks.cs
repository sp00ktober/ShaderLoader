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

    // Whether an operand has a replaced read, and its float text with the operand's modifiers applied, or null when the
    // read at this position (the destination component the printer asks for) is not replaced. game is the unmodified read.
    bool Touches(int inst, int operand);
    string Read(int inst, int operand, int position, string game, bool abs, bool neg);

    // Whether a value computed inside the instruction is replaced; comp is -1 for a result shared by all components.
    bool Touched(int inst, int comp);
    string Stage(int inst, int comp, StageRole role, string game);

    // Statements after an instruction (or Entry, Exit): write-backs of replaced values and copies for arguments.
    IEnumerable<string> After(int pos);

    // Variables declared at the top of run().
    IEnumerable<string> Locals(DxbcToHlsl code);
}
