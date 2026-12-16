using System.Diagnostics;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderLoader.Decompile;

namespace ShaderLoader;

// Rebuilds game shaders: reads one from the game's data files with the type tree of a Unity-built template bundle (the
// data files have none), decompiles each of its D3D11 programs, compiles the HLSL and writes the result as a bundle made
// from the template. Loading the bundle is the game's side (ShaderLoader.BundleLoader).
public sealed class ShaderBuilder : IDisposable
{
    private readonly AssetsManager _manager = new AssetsManager();
    private readonly BundleFileInstance _bundle;
    private readonly AssetsFileInstance _template;
    private readonly AssetTypeTemplateField _shaderType;
    private readonly string _dataDir;
    private Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)> _byName;

    // Per step: the shader, blob index (-1 for the decompile of all of it), stage, compiler DLL ("decompile") and time.
    public readonly List<(string Shader, int Index, string Stage, string Compiler, double Ms)> Timings =
        new List<(string, int, string, string, double)>();

    // dataDir: the game's <Name>_Data; template: a bundle with one shader, built by the game's Unity version.
    public ShaderBuilder(string dataDir, byte[] template)
    {
        _dataDir = dataDir;
        _bundle = _manager.LoadBundleFile(new MemoryStream(template), "template", true);
        _template = _manager.LoadAssetsFileFromBundle(_bundle, 0, false);
        _shaderType = new AssetTypeTemplateField();
        _shaderType.FromTypeTree(_template.file.Metadata.FindTypeTreeTypeByID((int)AssetClassID.Shader));
    }

    private Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)> Index()
    {
        if (_byName == null)
        {
            _byName = new Dictionary<string, (AssetsFileInstance, AssetFileInfo)>();
            foreach (var path in Directory.GetFiles(_dataDir, "*.assets").OrderBy(p => p, StringComparer.Ordinal))
            {
                var file = _manager.LoadAssetsFile(path, false);
                foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader))
                    _byName[Value(file, info)["m_ParsedForm"]["m_Name"].AsString] = (file, info);
            }
        }
        return _byName;
    }

    // The names of all shaders in the data files.
    public IEnumerable<string> Names() => Index().Keys.OrderBy(n => n, StringComparer.Ordinal);

    // The game shader named name: its file and serialized fields.
    public (AssetsFileInstance File, AssetTypeValueField Shader) Read(string name)
    {
        if (!Index().TryGetValue(name, out var at))
            throw new KeyNotFoundException($"no shader '{name}' in {_dataDir}");
        return (at.File, Value(at.File, at.Info));
    }

    private AssetTypeValueField Value(AssetsFileInstance file, AssetFileInfo info) =>
        _shaderType.MakeValue(file.file.Reader, info.GetAbsoluteByteOffset(file.file));

    // The game's Unity version without its trailing build, e.g. 2022.3.62f3.
    public static string UnityVersion(AssetsFileInstance file) => Regex.Match(file.file.Metadata.UnityVersion, @"^\d+\.\d+\.\d+[a-z]+\d+").Value;

    // The HLSL of each of the shader's D3D11 programs, by blob index.
    public Dictionary<int, string> Decompile(string name)
    {
        var (file, shader) = Read(name);
        return Decompile(name, file, shader, new ShaderBlob(shader));
    }

    private Dictionary<int, string> Decompile(string name, AssetsFileInstance file, AssetTypeValueField shader, ShaderBlob blob)
    {
        var sw = Stopwatch.StartNew();
        var hlsl = VariantWriter.Hlsl(shader, blob, UnityVersion(file));
        Timings.Add((name, -1, "all", "decompile", sw.Elapsed.TotalMilliseconds));
        return hlsl;
    }

    // Writes the shader's programs to dir (VariantFiles); returns the rows.
    public List<string> Dump(string name, string dir)
    {
        var (file, shader) = Read(name);
        return VariantFiles.Write(shader, new ShaderBlob(shader), UnityVersion(file), dir);
    }

    // A bundle of the game shader named name with each D3D11 program compiled from edit(program, its decompiled HLSL); a
    // null result keeps the game's program, a null edit compiles the decompile as it is. Throws when a program does not
    // compile, so a shader is either all rebuilt or not at all.
    public byte[] Build(string name, HlslCompiler compiler, Func<ShaderProgram, string, string> edit = null)
    {
        var (file, shader) = Read(name);
        var blob = new ShaderBlob(shader);
        var hlsl = Decompile(name, file, shader, blob);
        var sw = new Stopwatch();
        foreach (var p in blob.Programs())
        {
            string source = edit == null ? hlsl[p.Index] : edit(p, hlsl[p.Index]);
            if (source == null)
                continue;
            uint flags = HlslCompiler.OptimizationLevel3 | (p.Strict ? HlslCompiler.IeeeStrictness : 0);
            sw.Restart();
            var code = compiler.Compile(source, "main", p.Target, flags, out var errors);
            Timings.Add((name, p.Index, p.Stage, compiler.Dll, sw.Elapsed.TotalMilliseconds));
            if (code == null)
                throw new InvalidOperationException($"{name} program {p.Index} ({p.Stage}): {errors}");
            blob.Replace(p.Index, code);
        }
        blob.Write();
        return Bundle(file, shader);
    }

    // The template bundle with shader, read from file, in its place.
    public byte[] Bundle(AssetsFileInstance file, AssetTypeValueField shader)
    {
        foreach (var dep in shader["m_Dependencies.Array"].Children)
            Relink(file, dep);
        foreach (var texture in shader["m_NonModifiableTextures.Array"].Children)
            Relink(file, texture["second"]);
        _template.file.GetAssetsOfType(AssetClassID.Shader)[0].SetNewData(shader);
        _bundle.file.BlockAndDirInfo.DirectoryInfos[0].SetNewData(_template.file);
        var stream = new MemoryStream();
        _bundle.file.Write(new AssetsFileWriter(stream), 0);
        return stream.ToArray();
    }

    // Points a PPtr of file's (to the fallback and UsePass shaders, or a texture; all loaded already) at the same object
    // through the template's externals, adding the file there when it lacks it.
    private void Relink(AssetsFileInstance file, AssetTypeValueField pptr)
    {
        int id = pptr["m_FileID"].AsInt;
        var external = id == 0
            ? new AssetsFileExternal { PathName = Path.GetFileName(file.path), VirtualAssetPathName = "", OriginalPathName = "" }
            : file.file.Metadata.Externals[id - 1];
        var externals = _template.file.Metadata.Externals;
        int index = externals.FindIndex(e => e.PathName == external.PathName);
        if (index < 0)
        {
            externals.Add(external);
            index = externals.Count - 1;
        }
        pptr["m_FileID"].AsInt = index + 1;
    }

    public void Dispose() => _manager.UnloadAll(true);
}
