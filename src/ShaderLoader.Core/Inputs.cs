using System;
using System.Collections.Generic;
using System.Linq;
using USCSandbox.Processor;

namespace ShaderLoader;

// Finds what a compiled program binds and its parameters lack, and adds it to the parameter entry, the way Unity binds
// an input by name: members of constant buffers, textures with their sampler, buffers, and constant buffers by register.
public static class Inputs
{
    // known: the program's parameters with the pass's common ones merged in (what the decompiler read). Returns whether
    // anything was added to own. Throws NotSupportedException for an input of a kind Unity's metadata here cannot describe.
    public static bool Add(ParamBlob own, ShaderParams known, Rdef rdef)
    {
        bool changed = false;
        foreach (var cb in rdef.Buffers)
            changed |= AddBuffer(own, known, cb);
        foreach (var r in rdef.Resources)
            changed |= AddResource(own, known, rdef, r);
        return changed;
    }

    private static bool AddBuffer(ParamBlob own, ShaderParams known, Rdef.ConstantBuffer cb)
    {
        // The decompiled code declares a Unity buffer as <name without $>_ at its register, so the register says which one it is.
        var bound = known.ConstBindings.FirstOrDefault(b => b.Index == cb.BindPoint);
        string name = bound != null ? bound.Name : cb.Name;
        if (bound == null && cb.Name == $"CB{cb.BindPoint}")
            return false; // the decompiler's name for a buffer the game's metadata does not list: the game's own, unbound
        if (bound == null)
        {
            if (known.ConstBindings.Any(b => b.Name == name))
                throw new NotSupportedException($"constant buffer '{name}' is bound at another register; give new inputs a cbuffer of their own");
            if (cb.Name == "$Globals" && known.ConstantBuffers.Any(c => c.Name == "$Globals"))
                throw new NotSupportedException("new inputs outside a cbuffer land in $Globals, which the program has already; declare them in a cbuffer of their own");
        }
        var unity = known.ConstantBuffers.FirstOrDefault(c => c.Name == name);
        var record = own.Buffers.Skip(1).FirstOrDefault(b => b.Name == name);
        bool changed = false;
        foreach (var v in cb.Variables)
        {
            // The decompiled code declares the game's members at their offsets, so an offset the game's metadata has is theirs.
            if (unity != null && unity.CBParams.Any(m => m.Index == v.Offset))
                continue;
            if (unity != null && unity.CBParams.Any(m => m.ParamName == v.Name))
                throw new InvalidOperationException($"'{v.Name}' of '{name}' is at offset {v.Offset}, the game's metadata has it elsewhere");
            if (record == null)
            {
                record = new ParamBlob.Buf { Name = name };
                own.Buffers.Add(record);
            }
            record.Members.Add(Convert(name, v));
            changed = true;
        }
        if (record != null && record.Size < cb.Size)
        {
            record.Size = cb.Size;
            changed = true;
        }
        if (changed && bound == null && !own.Bindings.Any(b => b.Kind == ParamBlob.ConstantBuffer && b.Name == name))
            own.Bindings.Add(new ParamBlob.Binding { Name = name, Kind = ParamBlob.ConstantBuffer, A = cb.BindPoint });
        return changed;
    }

    private static ParamBlob.Member Convert(string buffer, Rdef.Variable v)
    {
        var m = new ParamBlob.Member { Name = v.Name, ArraySize = v.Elements, Index = v.Offset };
        string what = $"'{v.Name}' in '{buffer}'";
        if (v.Class == Rdef.ClassScalar || v.Class == Rdef.ClassVector)
        {
            if (v.Type != Rdef.TypeFloat && v.Type != Rdef.TypeInt && v.Type != Rdef.TypeUInt)
                throw new NotSupportedException($"{what}: variable type {v.Type} (float, int and uint are supported)");
            m.Type = v.Type == Rdef.TypeFloat ? 0 : 1;
            m.Rows = 1;
            m.Columns = v.Columns;
        }
        else if (v.Class == Rdef.ClassMatrixRows || v.Class == Rdef.ClassMatrixColumns)
        {
            if (v.Type != Rdef.TypeFloat || v.Rows != 4 || v.Columns != 4 || v.Elements > 0)
                throw new NotSupportedException($"{what}: only a float4x4 matrix is supported");
            m.Rows = m.Columns = 4;
            m.IsMatrix = 1;
        }
        else
            throw new NotSupportedException($"{what}: variable class {v.Class} (structs and objects are not supported)");
        return m;
    }

    private static bool AddResource(ParamBlob own, ShaderParams known, Rdef rdef, Rdef.Resource r)
    {
        switch (r.Type)
        {
            case Rdef.InputCBuffer:
                return false;
            case Rdef.InputTexture when r.Dimension != Rdef.DimBuffer:
            {
                if (known.TextureParameters.Any(t => t.Index == r.BindPoint) || r.Name == $"t{r.BindPoint}") // t#: as the decompiler names an unlisted one
                    return false;
                if (known.TextureParameters.Any(t => t.Name == r.Name))
                    throw new InvalidOperationException($"texture '{r.Name}' is at t{r.BindPoint}, the game's metadata has it elsewhere");
                var (dim, multisampled) = Dimension(r);
                var sampler = rdef.Resources.FirstOrDefault(s => s.Type == Rdef.InputSampler && s.Name == "sampler" + r.Name);
                own.Bindings.Add(new ParamBlob.Binding
                {
                    Name = r.Name, Kind = ParamBlob.Texture, A = r.BindPoint, B = sampler?.BindPoint ?? -1, C = (uint)(dim << 1 | (multisampled ? 1 : 0)),
                });
                return true;
            }
            case Rdef.InputTexture:      // a typed buffer
            case Rdef.InputStructured:
            case Rdef.InputByteAddress:
            {
                if (known.Buffers.Any(b => b.Index == r.BindPoint) || r.Name == $"t{r.BindPoint}")
                    return false;
                if (known.Buffers.Any(b => b.Name == r.Name))
                    throw new InvalidOperationException($"buffer '{r.Name}' is at t{r.BindPoint}, the game's metadata has it elsewhere");
                own.Bindings.Add(new ParamBlob.Binding { Name = r.Name, Kind = ParamBlob.Buffer, A = r.BindPoint, B = 1 });
                return true;
            }
            case Rdef.InputSampler:
            {
                bool paired = rdef.Resources.Any(t => t.Type == Rdef.InputTexture && "sampler" + t.Name == r.Name) || r.Name == $"s{r.BindPoint}";
                if (!paired && !known.TextureParameters.Any(t => t.SamplerIndex == r.BindPoint) && !known.Samplers.Any(s => s.BindPoint == r.BindPoint))
                    throw new NotSupportedException($"sampler '{r.Name}': only samplers named sampler<texture> are supported for new inputs");
                return false;
            }
            default:
                if (known.UAVs.Any(u => u.Index == r.BindPoint))
                    return false;
                throw new NotSupportedException($"resource '{r.Name}' of input type {r.Type} is not supported");
        }
    }

    // Unity's texture dimension (2D 2, 3D 3, cube 4, 2D array 5, cube array 6) and whether the texture is multisampled.
    private static (int, bool) Dimension(Rdef.Resource r)
    {
        switch (r.Dimension)
        {
            case Rdef.Dim2D: return (2, false);
            case Rdef.Dim2DMS: return (2, true);
            case Rdef.Dim3D: return (3, false);
            case Rdef.DimCube: return (4, false);
            case Rdef.Dim2DArray: return (5, false);
            case Rdef.DimCubeArray: return (6, false);
            default: throw new NotSupportedException($"texture '{r.Name}': dimension {r.Dimension} is not supported");
        }
    }
}
