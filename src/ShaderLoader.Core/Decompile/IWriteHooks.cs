namespace ShaderLoader.Decompile;

// Where inside one instruction a value is replaced: the product of a mad, the unsigned dot, the result before
// saturation, and the second result of sincos.
internal enum InnerRole { Product, Result, Dot, SecondResult }

// Positions of statements besides those after instructions: in main() after the stage inputs are copied, and after run().
internal static class HookPosition
{
    public const int Entry = -1;
    public const int Exit = int.MaxValue;
}

// What DxbcToHlsl.Write asks of the edits of one program. Instructions are numbered as in the decoded instruction list.
internal interface IWriteHooks
{
    // Declarations placed after the resources and before run(): new inputs and the prelude. May be empty.
    string Header(DxbcToHlsl code);

    // The statement main() runs instead of run(); null keeps it.
    string EntryStatement { get; }

    // The text a read of a constant buffer member gives instead; null keeps the member.
    string InputExpression(string name);

    // Whether the named member or texture reads as zero.
    bool IsZeroed(string name);

    // Whether the operand has a replaced read, at any step or at this one.
    bool EditsOperand(int instructionIndex, int operandIndex);

    bool EditsOperand(int instructionIndex, int operandIndex, ReadStep step);

    // The float text that replaces the read at this step of the operand's component at position (the destination
    // component the printer asks for), or null. game is the value before.
    string EditedRead(int instructionIndex, int operandIndex, int position, ReadStep step, string game);

    // Whether the value of role in the instruction is replaced at the component (-1: the result is one value for all
    // components), and its replacement.
    bool EditsInner(int instructionIndex, int component, InnerRole role);

    string EditedInner(int instructionIndex, int component, InnerRole role, string game);

    // Statements after an instruction (or Entry, Exit): write-backs of replaced values and copies for arguments.
    IEnumerable<string> StatementsAfter(int instructionIndex);

    // Variables declared at the top of run().
    IEnumerable<string> Locals(DxbcToHlsl code);
}
