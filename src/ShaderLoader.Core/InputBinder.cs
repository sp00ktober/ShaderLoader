using ShaderLoader.Decompile;
using USCSandbox.Processor;

namespace ShaderLoader;

// Finds what a compiled program binds and its parameters lack, and adds it to the parameter entry, the way Unity binds
// an input by name: members of constant buffers, textures with their sampler, buffers, and constant buffers by register.
internal static class InputBinder
{
    // known: the program's parameters with the pass's common ones merged in (what the decompiler read). Returns whether
    // anything was added to parameters. Throws NotSupportedException for an input of a kind Unity's metadata here cannot describe.
    public static bool AddMissing(ParamBlob parameters, ShaderParams known, ResourceDefinitions definitions)
    {
        bool changed = false;
        foreach (var buffer in definitions.Buffers)
            changed |= AddBuffer(parameters, known, buffer);
        foreach (var resource in definitions.Resources)
            changed |= AddResource(parameters, known, definitions, resource);
        return changed;
    }

    private static bool AddBuffer(ParamBlob parameters, ShaderParams known, ResourceDefinitions.ConstantBuffer buffer)
    {
        // The decompiled code declares a Unity buffer as <name without $>_ at its register, so the register says which one it is.
        var bound = known.ConstBindings.FirstOrDefault(b => b.Index == buffer.BindPoint);
        string name = bound != null ? bound.Name : buffer.Name;
        if (bound == null && buffer.Name == DxbcToHlsl.UnlistedBuffer(buffer.BindPoint))
            return false;
        if (bound == null)
            RequireNewBufferFits(known, buffer, name);
        var unity = known.ConstantBuffers.FirstOrDefault(c => c.Name == name);
        var record = parameters.Buffers.Skip(1).FirstOrDefault(b => b.Name == name);
        bool changed = false;
        foreach (var variable in buffer.Variables)
        {
            // The decompiled code declares the game's members at their offsets, so an offset the game's metadata has is theirs.
            if (unity != null && unity.CBParams.Any(m => m.Index == variable.Offset))
                continue;
            if (unity != null && unity.CBParams.Any(m => m.ParamName == variable.Name))
                throw new InvalidOperationException($"'{variable.Name}' of '{name}' is at offset {variable.Offset}, the game's metadata has it elsewhere");
            if (record == null)
            {
                record = new ParamBlob.BufferRecord { Name = name };
                parameters.Buffers.Add(record);
            }
            record.Members.Add(MemberOf(name, variable));
            changed = true;
        }
        if (record != null && record.Size < buffer.Size)
        {
            record.Size = buffer.Size;
            changed = true;
        }
        if (changed && bound == null && !parameters.Bindings.Any(b => b.Kind == BindingKind.ConstantBuffer && b.Name == name))
            parameters.Bindings.Add(new ParamBlob.Binding { Name = name, Kind = BindingKind.ConstantBuffer, Slot = buffer.BindPoint });
        return changed;
    }

    private static void RequireNewBufferFits(ShaderParams known, ResourceDefinitions.ConstantBuffer buffer, string name)
    {
        if (known.ConstBindings.Any(b => b.Name == name))
            throw new NotSupportedException($"constant buffer '{name}' is bound at another register; give new inputs a cbuffer of their own");
        if (buffer.Name == "$Globals" && known.ConstantBuffers.Any(c => c.Name == "$Globals"))
            throw new NotSupportedException("new inputs outside a cbuffer land in $Globals, which the program has already; declare them in a cbuffer of their own");
    }

    private static ParamBlob.Member MemberOf(string buffer, ResourceDefinitions.Variable variable)
    {
        var member = new ParamBlob.Member { Name = variable.Name, ArraySize = variable.Elements, Offset = variable.Offset };
        string what = $"'{variable.Name}' in '{buffer}'";
        if (variable.Class == VariableClass.Scalar || variable.Class == VariableClass.Vector)
        {
            if (variable.Type != VariableType.Float && variable.Type != VariableType.Int && variable.Type != VariableType.UInt)
                throw new NotSupportedException($"{what}: variable type {variable.Type} (float, int and uint are supported)");
            member.Type = variable.Type == VariableType.Float ? 0 : 1;
            member.Rows = 1;
            member.Columns = variable.Columns;
        }
        else if (variable.Class == VariableClass.MatrixRows || variable.Class == VariableClass.MatrixColumns)
        {
            if (variable.Type != VariableType.Float || variable.Rows != 4 || variable.Columns != 4 || variable.Elements > 0)
                throw new NotSupportedException($"{what}: only a float4x4 matrix is supported");
            member.Rows = member.Columns = 4;
            member.IsMatrix = 1;
        }
        else
        {
            throw new NotSupportedException($"{what}: variable class {variable.Class} (structs and objects are not supported)");
        }
        return member;
    }

    private static bool AddResource(ParamBlob parameters, ShaderParams known, ResourceDefinitions definitions, ResourceDefinitions.Resource resource)
    {
        switch (resource.Type)
        {
            case InputType.ConstantBuffer:
                return false;
            case InputType.Texture when resource.Dimension != ViewDimension.Buffer:
                return AddTexture(parameters, known, definitions, resource);
            case InputType.Texture: // a typed buffer
            case InputType.Structured:
            case InputType.ByteAddress:
                return AddBufferResource(parameters, known, resource);
            case InputType.Sampler:
                RequireSupportedSampler(known, definitions, resource);
                return false;
            default:
                if (known.UAVs.Any(u => u.Index == resource.BindPoint))
                    return false;
                throw new NotSupportedException($"resource '{resource.Name}' of input type {resource.Type} is not supported");
        }
    }

    private static bool AddTexture(ParamBlob parameters, ShaderParams known, ResourceDefinitions definitions, ResourceDefinitions.Resource texture)
    {
        if (known.TextureParameters.Any(t => t.Index == texture.BindPoint) || texture.Name == DxbcToHlsl.UnlistedTexture(texture.BindPoint))
            return false;
        if (known.TextureParameters.Any(t => t.Name == texture.Name))
            throw new InvalidOperationException($"texture '{texture.Name}' is at t{texture.BindPoint}, the game's metadata has it elsewhere");
        var (dimension, multisampled) = UnityDimension(texture);
        var sampler = definitions.Resources.FirstOrDefault(s => s.Type == InputType.Sampler && s.Name == "sampler" + texture.Name);
        parameters.Bindings.Add(new ParamBlob.Binding
        {
            Name = texture.Name,
            Kind = BindingKind.Texture,
            Slot = texture.BindPoint,
            Detail = sampler?.BindPoint ?? -1,
            Dimension = (uint)(dimension << 1 | (multisampled ? 1 : 0)),
        });
        return true;
    }

    private static bool AddBufferResource(ParamBlob parameters, ShaderParams known, ResourceDefinitions.Resource buffer)
    {
        if (known.Buffers.Any(b => b.Index == buffer.BindPoint) || buffer.Name == DxbcToHlsl.UnlistedTexture(buffer.BindPoint))
            return false;
        if (known.Buffers.Any(b => b.Name == buffer.Name))
            throw new InvalidOperationException($"buffer '{buffer.Name}' is at t{buffer.BindPoint}, the game's metadata has it elsewhere");
        parameters.Bindings.Add(new ParamBlob.Binding { Name = buffer.Name, Kind = BindingKind.Buffer, Slot = buffer.BindPoint, Detail = 1 });
        return true;
    }

    private static void RequireSupportedSampler(ShaderParams known, ResourceDefinitions definitions, ResourceDefinitions.Resource sampler)
    {
        bool paired = definitions.Resources.Any(t => t.Type == InputType.Texture && "sampler" + t.Name == sampler.Name)
            || sampler.Name == DxbcToHlsl.UnlistedSampler(sampler.BindPoint);
        if (!paired && !known.TextureParameters.Any(t => t.SamplerIndex == sampler.BindPoint) && !known.Samplers.Any(s => s.BindPoint == sampler.BindPoint))
            throw new NotSupportedException($"sampler '{sampler.Name}': only samplers named sampler<texture> are supported for new inputs");
    }

    // Unity's texture dimension (2D 2, 3D 3, cube 4, 2D array 5, cube array 6) and whether the texture is multisampled.
    private static (int Dimension, bool Multisampled) UnityDimension(ResourceDefinitions.Resource texture)
    {
        switch (texture.Dimension)
        {
            case ViewDimension.Texture2D: return (2, false);
            case ViewDimension.Texture2DMultisampled: return (2, true);
            case ViewDimension.Texture3D: return (3, false);
            case ViewDimension.Cube: return (4, false);
            case ViewDimension.Texture2DArray: return (5, false);
            case ViewDimension.CubeArray: return (6, false);
            default: throw new NotSupportedException($"texture '{texture.Name}': dimension {texture.Dimension} is not supported");
        }
    }
}
