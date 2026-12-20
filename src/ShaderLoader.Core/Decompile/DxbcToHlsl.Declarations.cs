using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using USCSandbox.Processor;
using static ShaderLoader.Decompile.HlslText;
using static ShaderLoader.Decompile.ScalarType;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;

namespace ShaderLoader.Decompile;

// Reads the declarations and signatures.
public partial class DxbcToHlsl
{
    private void ReadDeclarations()
    {
        foreach (SHDRInstruction instruction in _code.shaderInstructions)
        {
            uint firstToken = instruction.tokens.Length > 0 ? instruction.tokens[0] : 0;
            switch (instruction.opcode)
            {
                case Opcode.dcl_globalFlags:
                    _globalFlags = (int)((firstToken >> 11) & 0x1fff);
                    break;
                case Opcode.dcl_temps:
                    _tempCount = (int)instruction.tokens[1];
                    break;
                case Opcode.dcl_indexableTemp:
                    _indexableTemps[(int)instruction.tokens[1]] = ((int)instruction.tokens[2], (int)instruction.tokens[3]);
                    break;
                case Opcode.dcl_constantbuffer:
                {
                    var operand = instruction.declData!.operands[0];
                    AddCBuffer(operand.arraySizes[0], operand.arraySizes[1]);
                    break;
                }
                case Opcode.dcl_sampler:
                {
                    int slot = instruction.declData!.samplerIndex;
                    bool comparison = ((firstToken >> 11) & 0xf) == 1;
                    _samplers[slot] = (SamplerName(slot), comparison);
                    break;
                }
                case Opcode.dcl_resource:
                {
                    uint returnType = instruction.tokens[instruction.tokens.Length - 1] & 0xf;
                    BoundResource texture = AddResource(instruction, (ResourceDimension)((firstToken >> 11) & 0x1f));
                    texture.ReturnType = returnType == 3 ? Int : returnType == 4 ? UInt : Float;
                    texture.Samples = (int)((firstToken >> 16) & 0x7f);
                    break;
                }
                case Opcode.dcl_resource_structured:
                    AddResource(instruction, ResourceDimension.structured_buffer).Stride = instruction.declData!.structuredStride;
                    break;
                case Opcode.dcl_resource_raw:
                    AddResource(instruction, ResourceDimension.raw_buffer, (int)instruction.tokens[2]); // the parser reads no operand
                    break;
                case Opcode.dcl_input_ps:
                case Opcode.dcl_input_ps_siv:
                case Opcode.dcl_input_ps_sgv:
                {
                    var operand = instruction.declData!.operands.Length > 0 ? instruction.declData.operands[0] : null;
                    int register = operand != null ? operand.arraySizes[0] : (int)instruction.tokens[2];
                    _interpolations[register] = Interpolation((int)((firstToken >> 11) & 0xf));
                    break;
                }
                case Opcode.customdata:
                    if ((firstToken >> 11) == 3) // immediate constant buffer
                    {
                        _immediateConstants = instruction.tokens.Skip(2).ToArray();
                    }
                    break;
            }
        }
    }

    private BoundResource AddResource(SHDRInstruction declaration, ResourceDimension dimension, int? rawSlot = null)
    {
        int slot = rawSlot ?? declaration.declData!.operands[0].arraySizes[0];
        return _resources[slot] = new BoundResource { Slot = slot, Name = ResourceName(slot), Dimension = dimension };
    }

    private static string Interpolation(int mode) => mode switch
    {
        1 => "nointerpolation ",
        3 => "centroid ",
        4 => "noperspective ",
        5 => "noperspective centroid ",
        6 => "sample ",
        7 => "noperspective sample ",
        _ => "",
    };

    // The names of what the program binds but Unity's parameters do not list. InputBinder leaves those to the game.
    internal static string UnlistedBuffer(int slot) => $"CB{slot}";

    internal static string UnlistedTexture(int slot) => $"t{slot}";

    internal static string UnlistedSampler(int slot) => $"s{slot}";

    private void AddCBuffer(int slot, int size)
    {
        var buffer = new CBuffer { Slot = slot, Size = size };
        BufferBinding? binding = _parameters.ConstBindings.FirstOrDefault(b => b.Index == slot);
        ConstantBuffer? unityBuffer = binding == null ? null : _parameters.ConstantBuffers.FirstOrDefault(c => c.Name == binding.Name);
        if (unityBuffer == null)
        {
            buffer.Raw = true;
            buffer.Name = UnlistedBuffer(slot);
        }
        else
        {
            buffer.Name = Identifier(unityBuffer.Name.Replace("$", "")) + "_";
            foreach (ConstantBufferParameter parameter in unityBuffer.CBParams)
            {
                buffer.Members.Add(new CBufferMember
                {
                    Name = Identifier(parameter.ParamName),
                    Type = parameter.ParamType == ShaderParamType.Int || parameter.ParamType == ShaderParamType.Short ? Int
                        : parameter.ParamType == ShaderParamType.UInt || parameter.ParamType == ShaderParamType.Bool ? UInt : Float,
                    Matrix = parameter.IsMatrix,
                    Rows = Math.Max(1, parameter.Rows),
                    Columns = Math.Max(1, parameter.Columns),
                    ArraySize = parameter.ArraySize,
                    Start = parameter.Index,
                });
            }
            buffer.Members.Sort((a, b) => a.Start.CompareTo(b.Start));
        }
        _cbuffers[slot] = buffer;
    }

    private string ResourceName(int slot)
    {
        TextureParameter? texture = _parameters.TextureParameters.FirstOrDefault(p => p.Index == slot);
        if (texture != null)
        {
            return Identifier(texture.Name);
        }
        BufferBinding? buffer = _parameters.Buffers.FirstOrDefault(p => p.Index == slot);
        return buffer != null ? Identifier(buffer.Name) : UnlistedTexture(slot);
    }

    private string SamplerName(int slot)
    {
        TextureParameter? texture = _parameters.TextureParameters.FirstOrDefault(p => p.SamplerIndex == slot);
        return texture != null ? Identifier("sampler" + texture.Name) : UnlistedSampler(slot);
    }

    private void ReadSignatures()
    {
        ISGN? inputSignature = _shader.blocks.OfType<ISGN>().FirstOrDefault();
        OSGN? outputSignature = _shader.blocks.OfType<OSGN>().FirstOrDefault();
        if (inputSignature != null)
        {
            foreach (var input in inputSignature.inputs)
            {
                _inputs.Add(MakeElement(input.name, input.index, input.sysValue, input.register, input.mask, input.format, "in_"));
            }
        }
        if (outputSignature != null)
        {
            foreach (var output in outputSignature.outputs)
            {
                _outputs.Add(MakeElement(output.name, output.index, output.sysValue, output.register, output.mask, output.format, "out_"));
            }
        }
        _inputs.Sort(CompareByPlace);
        _outputs.Sort(CompareByPlace);
        if (_code.shaderType == DxType.Pixel)
        {
            foreach (var input in _inputs)
            {
                if (input.SysValue == 0 && _interpolations.TryGetValue(input.Register, out string? mode))
                {
                    input.Interpolation = mode;
                }
            }
        }
    }

    private static int CompareByPlace(SignatureElement a, SignatureElement b) =>
        a.Register != b.Register ? a.Register.CompareTo(b.Register) : a.FirstComponent.CompareTo(b.FirstComponent);

    private static SignatureElement MakeElement(string name, int index, int sysValue, int register, int mask, int format, string prefix)
    {
        bool numbered = !name.StartsWith("SV_", StringComparison.OrdinalIgnoreCase) || index > 0
            || name.Equals("SV_Target", StringComparison.OrdinalIgnoreCase);
        string semantic = numbered ? $"{name}{index}" : name;
        return new SignatureElement
        {
            Semantic = semantic,
            Variable = prefix + Identifier(semantic),
            SysValue = sysValue,
            Register = register,
            Mask = mask & 0xf,
            Format = format,
        };
    }

    private IEnumerable<int> InputRegisters() => _inputs.Where(e => e.Register >= 0).Select(e => e.Register).Distinct().OrderBy(r => r);

    private IEnumerable<int> OutputRegisters() => _outputs.Where(e => e.Register >= 0).Select(e => e.Register).Distinct().OrderBy(r => r);

    // Members a relative index reaches are declared as float4 rows: any element type, any offset.
    private void MarkRawRows()
    {
        foreach (SHDRInstruction instruction in _code.shaderInstructions)
        {
            foreach (var operand in instruction.operands)
            {
                if (operand.operand == Operand.ConstantBuffer && IsRelative(operand)
                    && _cbuffers.TryGetValue(operand.arraySizes[0], out var buffer) && !buffer.Raw)
                {
                    int byteOffset = operand.registerNumber * 16;
                    CBufferMember? member = buffer.Members.FirstOrDefault(m => byteOffset >= m.Start && byteOffset < m.End);
                    if (member != null && (member.Matrix || member.ComponentCount != 4 || member.ArraySize == 0))
                    {
                        member.RawRows = true;
                    }
                }
            }
        }
    }
}
