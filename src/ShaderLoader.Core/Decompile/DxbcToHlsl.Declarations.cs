using System.Text;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Blocks;
using USCSandbox.Processor;
using DxType = AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler.Type;
using static ShaderLoader.Decompile.HlslText;

namespace ShaderLoader.Decompile;

// Reads the declarations and signatures.
public partial class DxbcToHlsl
{
    private void ReadDeclarations()
    {
        foreach (SHDRInstruction inst in _code.shaderInstructions)
        {
            uint t0 = inst.tokens.Length > 0 ? inst.tokens[0] : 0;
            switch (inst.opcode)
            {
                case Opcode.dcl_globalFlags:
                    _globalFlags = (int)((t0 >> 11) & 0x1fff);
                    break;
                case Opcode.dcl_temps:
                    _tempCount = (int)inst.tokens[1];
                    break;
                case Opcode.dcl_indexableTemp:
                    _indexableTemps[(int)inst.tokens[1]] = ((int)inst.tokens[2], (int)inst.tokens[3]);
                    break;
                case Opcode.dcl_constantbuffer:
                {
                    var op = inst.declData!.operands[0];
                    AddCBuffer(op.arraySizes[0], op.arraySizes[1]);
                    break;
                }
                case Opcode.dcl_sampler:
                {
                    int slot = inst.declData!.samplerIndex;
                    bool comparison = ((t0 >> 11) & 0xf) == 1;
                    _samplers[slot] = (SamplerName(slot), comparison);
                    break;
                }
                case Opcode.dcl_resource:
                {
                    int slot = inst.declData!.operands[0].arraySizes[0];
                    uint ret = inst.tokens[inst.tokens.Length - 1] & 0xf;
                    _resources[slot] = new BoundResource
                    {
                        Slot = slot,
                        Name = ResourceName(slot),
                        Dimension = (ResourceDimension)((t0 >> 11) & 0x1f),
                        ReturnType = ret == 3 ? ScalarType.Int : ret == 4 ? ScalarType.UInt : ScalarType.Float,
                        Samples = (int)((t0 >> 16) & 0x7f),
                    };
                    break;
                }
                case Opcode.dcl_resource_structured:
                {
                    int slot = inst.declData!.operands[0].arraySizes[0];
                    _resources[slot] = new BoundResource
                    {
                        Slot = slot,
                        Name = ResourceName(slot),
                        Dimension = ResourceDimension.structured_buffer,
                        Stride = inst.declData.structuredStride,
                    };
                    break;
                }
                case Opcode.dcl_resource_raw:
                {
                    int slot = inst.declData!.operands[0].arraySizes[0];
                    _resources[slot] = new BoundResource { Slot = slot, Name = ResourceName(slot), Dimension = ResourceDimension.raw_buffer };
                    break;
                }
                case Opcode.dcl_input_ps:
                case Opcode.dcl_input_ps_siv:
                case Opcode.dcl_input_ps_sgv:
                {
                    var op = inst.declData!.operands.Length > 0 ? inst.declData.operands[0] : null;
                    int reg = op != null ? op.arraySizes[0] : (int)inst.tokens[2];
                    _interpolations[reg] = Interpolation((int)((t0 >> 11) & 0xf));
                    break;
                }
                case Opcode.customdata:
                    if ((t0 >> 11) == 3) // immediate constant buffer
                    {
                        _immediateConstants = inst.tokens.Skip(2).ToArray();
                    }
                    break;
            }
        }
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

    // The names of what the program binds but Unity's parameters do not list. Inputs.Add leaves those to the game.
    public static string UnlistedBuffer(int slot) => $"CB{slot}";

    public static string UnlistedTexture(int slot) => $"t{slot}";

    public static string UnlistedSampler(int slot) => $"s{slot}";

    private void AddCBuffer(int slot, int size)
    {
        var cb = new CBuffer { Slot = slot, Size = size };
        BufferBinding? binding = _parameters.ConstBindings.FirstOrDefault(b => b.Index == slot);
        ConstantBuffer? unity = binding == null ? null : _parameters.ConstantBuffers.FirstOrDefault(c => c.Name == binding.Name);
        if (unity == null)
        {
            cb.Raw = true;
            cb.Name = UnlistedBuffer(slot);
        }
        else
        {
            cb.Name = Identifier(unity.Name.Replace("$", "")) + "_";
            foreach (ConstantBufferParameter p in unity.CBParams)
            {
                cb.Members.Add(new CBufferMember
                {
                    Name = Identifier(p.ParamName),
                    Type = p.ParamType == ShaderParamType.Int || p.ParamType == ShaderParamType.Short ? ScalarType.Int
                        : p.ParamType == ShaderParamType.UInt || p.ParamType == ShaderParamType.Bool ? ScalarType.UInt : ScalarType.Float,
                    Matrix = p.IsMatrix,
                    Rows = Math.Max(1, p.Rows),
                    Columns = Math.Max(1, p.Columns),
                    ArraySize = p.ArraySize,
                    Start = p.Index,
                });
            }
            cb.Members.Sort((a, b) => a.Start.CompareTo(b.Start));
        }
        _cbuffers[slot] = cb;
    }

    private string ResourceName(int slot)
    {
        TextureParameter? tex = _parameters.TextureParameters.FirstOrDefault(p => p.Index == slot);
        if (tex != null)
        {
            return Identifier(tex.Name);
        }
        BufferBinding? buf = _parameters.Buffers.FirstOrDefault(p => p.Index == slot);
        return buf != null ? Identifier(buf.Name) : UnlistedTexture(slot);
    }

    private string SamplerName(int slot)
    {
        TextureParameter? tex = _parameters.TextureParameters.FirstOrDefault(p => p.SamplerIndex == slot);
        return tex != null ? Identifier("sampler" + tex.Name) : UnlistedSampler(slot);
    }

    private void ReadSignatures()
    {
        ISGN? isgn = _shader.blocks.OfType<ISGN>().FirstOrDefault();
        OSGN? osgn = _shader.blocks.OfType<OSGN>().FirstOrDefault();
        if (isgn != null)
        {
            foreach (var e in isgn.inputs)
            {
                _inputs.Add(MakeElement(e.name, e.index, e.sysValue, e.register, e.mask, e.format, "in_"));
            }
        }
        if (osgn != null)
        {
            foreach (var e in osgn.outputs)
            {
                _outputs.Add(MakeElement(e.name, e.index, e.sysValue, e.register, e.mask, e.format, "out_"));
            }
        }
        _inputs.Sort((a, b) => a.Register != b.Register ? a.Register.CompareTo(b.Register) : a.FirstComponent.CompareTo(b.FirstComponent));
        _outputs.Sort((a, b) => a.Register != b.Register ? a.Register.CompareTo(b.Register) : a.FirstComponent.CompareTo(b.FirstComponent));
        if (_code.shaderType == DxType.Pixel)
        {
            foreach (var e in _inputs)
            {
                if (e.SysValue == 0 && _interpolations.TryGetValue(e.Register, out string? mode))
                {
                    e.Interpolation = mode;
                }
            }
        }
    }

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
        foreach (SHDRInstruction inst in _code.shaderInstructions)
        {
            foreach (var op in inst.operands)
            {
                if (op.operand == Operand.ConstantBuffer && op.subOperands.Length > 1 && op.subOperands[1] != null
                    && _cbuffers.TryGetValue(op.arraySizes[0], out var cb) && !cb.Raw)
                {
                    int addr = op.registerNumber * 16;
                    CBufferMember? m = cb.Members.FirstOrDefault(x => addr >= x.Start && addr < x.End);
                    if (m != null && (m.Matrix || m.ComponentCount != 4 || m.ArraySize == 0))
                    {
                        m.RawRows = true;
                    }
                }
            }
        }
    }
}
