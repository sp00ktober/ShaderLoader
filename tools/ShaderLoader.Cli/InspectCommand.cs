using AssetRipper.Primitives;
using AssetsTools.NET;
using USCSandbox.Processor;

namespace ShaderLoader;

// inspect <game data dir or bundle> [shader name] [--fields]: without a name lists the shaders; with one prints the sub-programs
// of its passes and then the blob's entries: programs (header, keywords, DXBC hash, resource definitions) and parameter
// blobs. --fields first prints the serialized fields (the compressed blob aside), to diff two shaders.
internal static class InspectCommand
{
    public static int Run(string[] args)
    {
        bool fields = args.Contains("--fields");
        var positional = args.Skip(1).Where(argument => argument != "--fields").ToList();
        if (positional.Count < 1 || positional.Count > 2)
        {
            Console.Error.WriteLine("usage: ShaderLoader.Cli inspect <game data dir or bundle> [shader name] [--fields]");
            return 2;
        }
        using var source = ShaderSource.Open(positional[0]);
        if (positional.Count == 1)
        {
            foreach (string name in source.Names())
                Console.WriteLine(name);
            return 0;
        }
        try
        {
            var (file, shader) = source.Read(positional[1]);
            if (fields)
                PrintFields(shader, 0);
            PrintSubPrograms(shader);
            PrintEntries(shader, ShaderBuilder.VersionOf(file));
            return 0;
        }
        catch (KeyNotFoundException e)
        {
            Console.WriteLine(e.Message);
            return 1;
        }
    }

    private static void PrintEntries(AssetTypeValueField shader, UnityVersion version)
    {
        var blob = new ShaderBlob(shader);
        Console.WriteLine($"== blob: {blob.Count} entries");
        var programs = blob.Programs();
        var parameterEntries = new HashSet<int>(programs.Where(p => p.ParamBlob >= 0).Select(p => p.ParamBlob));
        for (int index = 0; index < blob.Count; index++)
        {
            byte[] entry = blob.ReadEntry(index);
            var program = programs.FirstOrDefault(p => p.Index == index);
            if (program != null)
                PrintProgram(index, entry, program);
            else if (parameterEntries.Contains(index))
                PrintParameters(index, entry, version);
            else
                Console.WriteLine($"entry {index} other size {entry.Length}: {Convert.ToHexString(entry, 0, Math.Min(64, entry.Length))}");
        }
    }

    private static void PrintProgram(int index, byte[] entry, ShaderProgram program)
    {
        var reader = new BinaryReader(new MemoryStream(entry));
        var header = Enumerable.Range(0, 6).Select(_ => reader.ReadInt32()).ToArray();
        Console.WriteLine($"entry {index} program {program.Stage} pass {program.Pass} {program.LightMode} [{string.Join(" ", program.Keywords)}] " +
            $"header {string.Join(",", header)} size {entry.Length} dxbc {program.Hash} {program.Target} params {program.ParamBlob} tiers {string.Join(",", program.Tiers)}");
        if (Bytecode.Chunk(program.Dxbc, "RDEF").Offset >= 0)
            PrintResources(ResourceDefinitions.Read(program.Dxbc));
        Console.WriteLine($"  tail after dxbc: {Convert.ToHexString(entry, entry.Length - 16, 16)}");
    }

    private static void PrintResources(ResourceDefinitions definitions)
    {
        foreach (var buffer in definitions.Buffers)
        {
            var variables = buffer.Variables.Select(v => $"{v.Name}(class {v.Class} type {v.Type} {v.Rows}x{v.Columns} el {v.Elements} at {v.Offset} size {v.Size})");
            Console.WriteLine($"  rdef cb '{buffer.Name}' size {buffer.Size} b{buffer.BindPoint}: " + string.Join(" ", variables));
        }
        foreach (var resource in definitions.Resources.Where(r => r.Type != InputType.ConstantBuffer))
            Console.WriteLine($"  rdef res '{resource.Name}' type {resource.Type} dim {resource.Dimension} slot {resource.BindPoint} count {resource.BindCount}");
    }

    private static void PrintParameters(int index, byte[] entry, UnityVersion version)
    {
        Console.WriteLine($"entry {index} params size {entry.Length}");
        var parameters = new ShaderParams(new AssetsFileReader(new MemoryStream(entry)), version, true);
        if (parameters.BaseConstantBuffer != null)
            Console.WriteLine($"  base cb '{parameters.BaseConstantBuffer.Name}' size {parameters.BaseConstantBuffer.UsedSize}: {MembersOf(parameters.BaseConstantBuffer)}");
        foreach (var buffer in parameters.ConstantBuffers)
            Console.WriteLine($"  cb '{buffer.Name}' size {buffer.UsedSize} structs {buffer.StructParams.Count}: {MembersOf(buffer)}");
        foreach (var binding in parameters.ConstBindings)
            Console.WriteLine($"  cbuffer binding '{binding.Name}' slot {binding.Index} arr {binding.ArraySize}");
        foreach (var buffer in parameters.Buffers)
            Console.WriteLine($"  buffer '{buffer.Name}' slot {buffer.Index} arr {buffer.ArraySize}");
        foreach (var texture in parameters.TextureParameters)
            Console.WriteLine($"  texture '{texture.Name}' slot {texture.Index} sampler {texture.SamplerIndex} ms {texture.MultiSampled} dim {texture.Dim}");
        foreach (var uav in parameters.UAVs)
            Console.WriteLine($"  uav '{uav.Name}' slot {uav.Index} orig {uav.OriginalIndex}");
        foreach (var sampler in parameters.Samplers)
            Console.WriteLine($"  sampler slot {sampler.BindPoint} {sampler.Sampler}");
    }

    private static string MembersOf(ConstantBuffer buffer) => string.Join(" ", buffer.CBParams.Select(m =>
        $"{m.ParamName}(type {(int)m.ParamType} {m.Rows}x{m.Columns}{(m.IsMatrix ? " mat" : "")} arr {m.ArraySize} at {m.Index})"));

    // Per pass and stage: each tier's sub-programs with the parallel arrays side by side.
    private static void PrintSubPrograms(AssetTypeValueField shader)
    {
        var keywordNames = shader["m_ParsedForm"]["m_KeywordNames.Array"].Children.Select(c => c.AsString).ToList();
        Console.WriteLine("== sub-programs");
        var subShaders = shader["m_ParsedForm"]["m_SubShaders.Array"].Children;
        for (int subShader = 0; subShader < subShaders.Count; subShader++)
        {
            var passes = subShaders[subShader]["m_Passes.Array"].Children;
            for (int pass = 0; pass < passes.Count; pass++)
            {
                foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    PrintStageProgram(passes[pass][stage], $"subshader {subShader} pass {pass} {stage}", keywordNames);
            }
        }
    }

    private static void PrintStageProgram(AssetTypeValueField stageProgram, string label, List<string> keywordNames)
    {
        var tiers = stageProgram["m_PlayerSubPrograms.Array"].Children;
        var parameterTiers = stageProgram["m_ParameterBlobIndices.Array"].Children;
        var mask = stageProgram["m_SerializedKeywordStateMask.Array"].Children.Select(c => c.AsInt).ToList();
        if (tiers.Count == 0 && mask.Count == 0)
            return;
        Console.WriteLine($"{label}: {tiers.Count} tiers, keywordStateMask [{string.Join(" ", mask)}]");
        for (int tier = 0; tier < tiers.Count; tier++)
        {
            var subPrograms = tiers[tier]["Array"].Children;
            for (int position = 0; position < subPrograms.Count; position++)
            {
                var subProgram = subPrograms[position];
                var keywords = subProgram["m_KeywordIndices.Array"].Children.Select(c => c.AsInt).ToList();
                string parameters = tier < parameterTiers.Count && position < parameterTiers[tier]["Array"].Children.Count
                    ? parameterTiers[tier]["Array"][position].AsUInt.ToString() : "-";
                Console.WriteLine($"  tier {tier} [{position}] blob {subProgram["m_BlobIndex"].AsUInt} params {parameters} req {subProgram["m_ShaderRequirements"].AsLong} " +
                    $"type {subProgram["m_GpuProgramType"].AsInt} keywords [{string.Join(" ", keywords)}] {string.Join(" ", keywords.Select(k => keywordNames[k]))}");
            }
        }
    }

    private static void PrintFields(AssetTypeValueField field, int depth)
    {
        string indent = new string(' ', depth * 2);
        var template = field.TemplateField;
        if (template.Name == "m_EditorDataHash")
            return;
        if (template.Name == "compressedBlob")
        {
            Console.WriteLine($"{indent}compressedBlob: {field["Array"].AsByteArray.Length} bytes");
        }
        else if (template.IsArray)
        {
            PrintArray(field, depth, indent);
        }
        else if (template.Name == "m_State")
        {
            Console.WriteLine($"{indent}m_State: name \"{field["m_Name"].AsString}\" gpuProgramID {field["gpuProgramID"].AsInt} lighting {field["lighting"].AsBool} lod {field["m_LOD"].AsInt}");
            PrintFields(field["m_Tags"], depth + 1);
        }
        else if (field.Value != null)
        {
            Console.WriteLine($"{indent}{template.Name}: {ValueText(field)}");
        }
        else
        {
            Console.WriteLine($"{indent}{template.Name}");
            foreach (var child in field.Children)
                PrintFields(child, depth + 1);
        }
    }

    private static void PrintArray(AssetTypeValueField array, int depth, string indent)
    {
        string name = array.TemplateField.Name;
        int count = array.Children.Count;
        if (array.Value != null && array.Value.ValueType == AssetValueType.ByteArray)
        {
            var bytes = array.AsByteArray;
            Console.WriteLine($"{indent}{name}: bytes[{bytes.Length}] {Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 48))}");
        }
        else if (count > 0 && array.Children.All(c => c.Value != null && c.Children.Count == 0))
        {
            Console.WriteLine($"{indent}{name}[{count}]: " + string.Join(" ", array.Children.Select(ValueText)));
        }
        else
        {
            Console.WriteLine($"{indent}{name}[{count}]");
            foreach (var child in array.Children)
                PrintFields(child, depth + 1);
        }
    }

    private static string ValueText(AssetTypeValueField field) =>
        field.Value.ValueType == AssetValueType.String ? $"\"{field.AsString}\"" : field.Value.AsString;
}
