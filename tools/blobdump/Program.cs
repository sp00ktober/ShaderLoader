using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderLoader;
using USCSandbox.Processor;

// Usage: BlobDump <bundle> [shader name]: without a name lists the shaders; with one prints its serialized fields
// (compressedBlob aside) and then the blob's entries: programs (header, keywords, DXBC hash) and parameter blobs.
// With --game <game data dir> <shader name>: the shader's sub-programs and entries, from the game's data files.
if (args.Length == 3 && args[0] == "--game")
{
    using var builder = new ShaderBuilder(args[1], File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));
    Dump(builder.Read(args[2]).Shader, false);
    return;
}
// With --rdef <file.dxbc>: prints the file's resource definitions.
if (args.Length == 2 && args[0] == "--rdef")
{
    PrintRdef(Rdef.Read(File.ReadAllBytes(args[1])), "");
    return;
}
// With --dxbc <out dir> (then bundle and shader name): writes each program's DXBC to <blob index>.dxbc and programs.tsv
// (blob, pass, light mode, stage, keywords).
// With --hlsl <out dir> as the first arguments (then bundle and shader name): writes each program's decompiled HLSL to <blob index>.hlsl.
bool hlsl = args.Length > 0 && args[0] == "--hlsl";
bool dxbc = args.Length > 0 && args[0] == "--dxbc";
string outDir = hlsl || dxbc ? args[1] : null;
if (hlsl || dxbc)
    args = args.Skip(2).ToArray();
var manager = new AssetsManager();
var bundle = manager.LoadBundleFile(args[0], true);
var file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader))
{
    var shader = manager.GetBaseField(file, info);
    string name = shader["m_ParsedForm"]["m_Name"].AsString;
    if (args.Length < 2)
    {
        Console.WriteLine(name);
        continue;
    }
    if (name == args[1] && dxbc)
    {
        Directory.CreateDirectory(outDir);
        var rows = new List<string> { "blob\tpass\tlight_mode\tstage\tkeywords" };
        foreach (var p in new ShaderBlob(shader).Programs())
        {
            File.WriteAllBytes(Path.Combine(outDir, p.Index + ".dxbc"), p.Dxbc);
            rows.Add($"{p.Index}\t{p.Pass}\t{p.LightMode}\t{p.Stage}\t{string.Join(" ", p.Keywords)}");
        }
        File.WriteAllLines(Path.Combine(outDir, "programs.tsv"), rows);
    }
    else if (name == args[1] && hlsl)
    {
        Directory.CreateDirectory(outDir);
        var blob = new ShaderBlob(shader);
        foreach (var kv in ShaderLoader.Decompile.VariantWriter.Hlsl(shader, blob, "2022.3.62f3"))
            File.WriteAllText(Path.Combine(outDir, kv.Key + ".hlsl"), kv.Value);
    }
    else if (name == args[1])
        Dump(shader);
}

static void Dump(AssetTypeValueField shader, bool all = true)
{
    if (all)
        Print(shader, 0, "");
    Summary(shader);
    var blob = new ShaderBlob(shader);
    Console.WriteLine($"== blob: {blob.Count} entries");
    var programs = blob.Programs();
    var paramBlobs = new HashSet<int>(programs.Where(p => p.ParamBlob >= 0).Select(p => p.ParamBlob));
    for (int i = 0; i < blob.Count; i++)
    {
        var e = blob.Entry(i);
        var program = programs.FirstOrDefault(p => p.Index == i);
        if (program != null)
        {
            var r = new BinaryReader(new MemoryStream(e));
            var head = Enumerable.Range(0, 6).Select(_ => r.ReadInt32()).ToArray();
            Console.WriteLine($"entry {i} program {program.Stage} pass {program.Pass} {program.LightMode} [{string.Join(" ", program.Keywords)}] " +
                $"header {string.Join(",", head)} size {e.Length} dxbc {program.Hash} {program.Target} params {program.ParamBlob} tiers {string.Join(",", program.Tiers)}");
            if (Bytecode.Chunk(program.Dxbc, "RDEF").Offset >= 0)
                PrintRdef(Rdef.Read(program.Dxbc), "  ");
            Console.WriteLine($"  tail after dxbc: {Convert.ToHexString(e, e.Length - 16, 16)}");
        }
        else if (paramBlobs.Contains(i))
            Params(i, e);
        else
            Console.WriteLine($"entry {i} other size {e.Length}: {Convert.ToHexString(e, 0, Math.Min(64, e.Length))}");
    }
}

// Per pass and stage: each tier's sub-programs with the parallel arrays side by side.
static void Summary(AssetTypeValueField shader)
{
    var names = shader["m_ParsedForm"]["m_KeywordNames.Array"].Children.Select(c => c.AsString).ToList();
    Console.WriteLine("== sub-programs");
    var subshaders = shader["m_ParsedForm"]["m_SubShaders.Array"].Children;
    for (int s = 0; s < subshaders.Count; s++)
    {
        var passes = subshaders[s]["m_Passes.Array"].Children;
        for (int p = 0; p < passes.Count; p++)
        {
            foreach (var stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                var prog = passes[p][stage];
                var tiers = prog["m_PlayerSubPrograms.Array"].Children;
                var paramTiers = prog["m_ParameterBlobIndices.Array"].Children;
                var mask = prog["m_SerializedKeywordStateMask.Array"].Children.Select(c => c.AsInt).ToList();
                if (tiers.Count == 0 && mask.Count == 0)
                    continue;
                Console.WriteLine($"subshader {s} pass {p} {stage}: {tiers.Count} tiers, keywordStateMask [{string.Join(" ", mask)}]");
                for (int t = 0; t < tiers.Count; t++)
                {
                    var subs = tiers[t]["Array"].Children;
                    for (int i = 0; i < subs.Count; i++)
                    {
                        var kw = subs[i]["m_KeywordIndices.Array"].Children.Select(c => c.AsInt).ToList();
                        string param = t < paramTiers.Count && i < paramTiers[t]["Array"].Children.Count ? paramTiers[t]["Array"][i].AsUInt.ToString() : "-";
                        Console.WriteLine($"  tier {t} [{i}] blob {subs[i]["m_BlobIndex"].AsUInt} params {param} req {subs[i]["m_ShaderRequirements"].AsLong} " +
                            $"type {subs[i]["m_GpuProgramType"].AsInt} keywords [{string.Join(" ", kw)}] {string.Join(" ", kw.Select(k => names[k]))}");
                    }
                }
            }
        }
    }
}

static void PrintRdef(Rdef rdef, string pad)
{
    foreach (var b in rdef.Buffers)
        Console.WriteLine($"{pad}rdef cb '{b.Name}' size {b.Size} b{b.BindPoint}: " + string.Join(" ", b.Variables.Select(v => $"{v.Name}(class {v.Class} type {v.Type} {v.Rows}x{v.Columns} el {v.Elements} at {v.Offset} size {v.Size})")));
    foreach (var res in rdef.Resources.Where(x => x.Type != Rdef.InputCBuffer))
        Console.WriteLine($"{pad}rdef res '{res.Name}' type {res.Type} dim {res.Dimension} slot {res.BindPoint} count {res.BindCount}");
}

static void Params(int index, byte[] e)
{
    Console.WriteLine($"entry {index} params size {e.Length}");
    var ps = new ShaderParams(new AssetsFileReader(new MemoryStream(e)), AssetRipper.Primitives.UnityVersion.Parse("2022.3.62f3"), true);
    string Members(ConstantBuffer b) => string.Join(" ", b.CBParams.Select(m => $"{m.ParamName}(type {(int)m.ParamType} {m.Rows}x{m.Columns}{(m.IsMatrix ? " mat" : "")} arr {m.ArraySize} at {m.Index})"));
    if (ps.BaseConstantBuffer != null)
        Console.WriteLine($"  base cb '{ps.BaseConstantBuffer.Name}' size {ps.BaseConstantBuffer.UsedSize}: {Members(ps.BaseConstantBuffer)}");
    foreach (var b in ps.ConstantBuffers)
        Console.WriteLine($"  cb '{b.Name}' size {b.UsedSize} structs {b.StructParams.Count}: {Members(b)}");
    foreach (var b in ps.ConstBindings)
        Console.WriteLine($"  cbuffer binding '{b.Name}' slot {b.Index} arr {b.ArraySize}");
    foreach (var b in ps.Buffers)
        Console.WriteLine($"  buffer '{b.Name}' slot {b.Index} arr {b.ArraySize}");
    foreach (var t in ps.TextureParameters)
        Console.WriteLine($"  texture '{t.Name}' slot {t.Index} sampler {t.SamplerIndex} ms {t.MultiSampled} dim {t.Dim}");
    foreach (var u in ps.UAVs)
        Console.WriteLine($"  uav '{u.Name}' slot {u.Index} orig {u.OriginalIndex}");
    foreach (var m in ps.Samplers)
        Console.WriteLine($"  sampler slot {m.BindPoint} {m.Sampler}");
}

static void Print(AssetTypeValueField f, int depth, string path)
{
    string pad = new string(' ', depth * 2);
    var t = f.TemplateField;
    if (t.Name == "compressedBlob")
    {
        Console.WriteLine($"{pad}compressedBlob: {f["Array"].AsByteArray.Length} bytes");
        return;
    }
    if (t.IsArray)
    {
        var a = f;
        int n = a.Children.Count;
        if (a.Value != null && a.Value.ValueType == AssetValueType.ByteArray)
        {
            var bytes = a.AsByteArray;
            Console.WriteLine($"{pad}{t.Name}: bytes[{bytes.Length}] {Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 48))}");
            return;
        }
        if (n > 0 && a.Children.All(c => c.Value != null && c.Children.Count == 0))
        {
            Console.WriteLine($"{pad}{t.Name}[{n}]: " + string.Join(" ", a.Children.Select(c => c.Value.ValueType == AssetValueType.String ? $"\"{c.AsString}\"" : c.Value.AsString)));
            return;
        }
        Console.WriteLine($"{pad}{t.Name}[{n}]");
        for (int i = 0; i < n; i++)
            Print(a.Children[i], depth + 1, path);
        return;
    }
    if (t.Name == "m_State")
    {
        Console.WriteLine($"{pad}m_State: name \"{f["m_Name"].AsString}\" gpuProgramID {f["gpuProgramID"].AsInt} lighting {f["lighting"].AsBool} lod {f["m_LOD"].AsInt}");
        Print(f["m_Tags"], depth + 1, path);
        return;
    }
    if (t.Name == "m_EditorDataHash")
        return;
    if (f.Value != null)
    {
        string v = f.Value.ValueType == AssetValueType.String ? $"\"{f.AsString}\"" : f.Value.AsString;
        Console.WriteLine($"{pad}{t.Name}: {v}");
        return;
    }
    Console.WriteLine($"{pad}{t.Name}");
    foreach (var c in f.Children)
        Print(c, depth + 1, path);
}
