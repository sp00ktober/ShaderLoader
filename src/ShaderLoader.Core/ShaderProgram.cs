using USCSandbox.Processor;

namespace ShaderLoader;

// One place a program is listed: a sub-program slot of a pass's stage in one graphics tier.
public sealed class ProgramUse
{
    public int SubShader, Pass, Tier, Position;
    public string Stage;                // vs or ps
    public int ParamBlob = -1;          // the slot's parameter entry, -1 if the tier lists none
    public SerializedProgramInfo Info;  // the pass's stage program: its common parameters and names
}

// One D3D11 vertex or pixel program of a shader: its blob entry and where the shader uses it. Identical programs of
// different passes share an entry; the fields below are those of the first place that lists it, Uses has them all.
public sealed class ShaderProgram
{
    public int Index;          // the blob entry
    public int SubShader, Pass;
    public string PassName, LightMode, Stage; // Stage: vs or ps
    public string[] Keywords;
    public byte[] Dxbc;
    public int ParamBlob = -1; // the entry with this program's parameters, if its tier lists one
    public List<int> Tiers = new List<int>(); // the graphics tiers that use the program
    public List<ProgramUse> Uses = new List<ProgramUse>();
    public SerializedProgramInfo Info; // the pass's stage program: its bindings and names
    public string Target => Bytecode.Target(Dxbc);
    public bool Strict => Bytecode.Strict(Dxbc);
    public string Hash => Bytecode.Hash(Dxbc);
}
