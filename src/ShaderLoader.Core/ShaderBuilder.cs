using System.Diagnostics;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using USCSandbox.Processor;
using ShaderLoader.Decompile;
using ShaderLoader.Edits;

namespace ShaderLoader;

// Rebuilds game shaders: reads one from the game's data files with the type tree of a Unity-built template bundle (the
// data files have none), decompiles each of its D3D11 programs, compiles the HLSL and writes the result as a bundle made
// from the template. Loading the bundle is the game's side (Plugin.Load). Safe to share between threads: reading a shader
// and writing a bundle (one AssetsManager and one template) go one at a time, decompiling, editing and compiling do not.
public sealed class ShaderBuilder : IDisposable
{
    private readonly object _gate = new object();
    private readonly byte[] _templateBytes;
    private readonly AssetsManager _manager = new AssetsManager();
    private readonly BundleFileInstance _bundle;
    private readonly AssetsFileInstance _template;
    private readonly AssetTypeTemplateField _shaderType;
    private readonly string _dataDir;
    private Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)> _byName;
    private string _templateHash;
    private readonly List<AssetsFileExternal> _templateExternals;

    // Per step: the shader, blob index (-1 for the decompile of all of it), stage, compiler DLL ("decompile", "edit") and time.
    public readonly List<(string Shader, int Index, string Stage, string Compiler, double Ms)> Timings =
        new List<(string, int, string, string, double)>();

    // dataDir: the game's <Name>_Data; template: a bundle with one shader, built by the game's Unity version.
    public ShaderBuilder(string dataDir, byte[] template)
    {
        _dataDir = dataDir;
        _templateBytes = template;
        _bundle = _manager.LoadBundleFile(new MemoryStream(template), "template", true);
        _template = _manager.LoadAssetsFileFromBundle(_bundle, 0, false);
        _templateExternals = _template.file.Metadata.Externals.ToList();
        _shaderType = new AssetTypeTemplateField();
        _shaderType.FromTypeTree(_template.file.Metadata.FindTypeTreeTypeByID((int)AssetClassID.Shader));
    }

    // The game's data files (name, size, time) the shaders are read from, without opening them: what the result depends on.
    public string DataFingerprint()
    {
        var text = new System.Text.StringBuilder();
        foreach (var path in Directory.GetFiles(_dataDir, "*.assets").OrderBy(p => p, StringComparer.Ordinal))
        {
            var info = new FileInfo(path);
            text.Append(info.Name).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
        }
        return text.ToString();
    }

    // A hash of the template bundle.
    public string TemplateHash => _templateHash ??= Hashing.Hex(Hashing.Sha256(_templateBytes));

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
        lock (_gate)
        {
            var sw = Stopwatch.StartNew();
            if (!Index().TryGetValue(name, out var at))
                throw new KeyNotFoundException($"no shader '{name}' in {_dataDir}");
            var read = (at.File, Value(at.File, at.Info));
            Time(name, -1, "all", "read", sw);
            return read;
        }
    }

    private void Time(string shader, int index, string stage, string step, Stopwatch sw)
    {
        lock (Timings)
            Timings.Add((shader, index, stage, step, sw.Elapsed.TotalMilliseconds));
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
        Time(name, -1, "all", "decompile", sw);
        return hlsl;
    }

    // Writes the shader's programs to dir (VariantFiles); returns the rows.
    public List<string> Dump(string name, string dir)
    {
        var (file, shader) = Read(name);
        return VariantFiles.Write(shader, new ShaderBlob(shader), UnityVersion(file), dir);
    }

    // A bundle of the game shader named name. Without edits every D3D11 program is compiled from its decompile; with them
    // only the programs they change, and the rest keep the game's code. An edited program replaces its source or, with added
    // keywords, becomes a new variant next to it; inputs the compiled code binds and the program's parameters lack are added
    // (see Inputs). Throws when an edit does not fit or a program does not compile, so a shader is either all rebuilt or not
    // at all. The same call gives the same bytes.
    public byte[] Build(string name, IHlslCompiler compiler, IShaderEdits edits = null) =>
        Build(name, p => Compile(name, compiler, p), edits);

    // The same, with compile turning an edited program's HLSL into DXBC.
    public byte[] Build(string name, Func<EditedProgram, byte[]> compile, IShaderEdits edits = null)
    {
        var (file, shader) = Read(name);
        var blob = new ShaderBlob(shader);
        var version = AssetRipper.Primitives.UnityVersion.Parse(UnityVersion(file));
        foreach (var p in edits == null ? Unedited(name, file, shader, blob) : Edited(name, file, blob, edits))
            Apply(blob, p, compile(p), version, edits != null);
        if (edits != null)
        {
            foreach (var (tag, value) in edits.Tags)
                blob.SetTag(tag, value);
        }
        blob.Write();
        return Bundle(file, shader);
    }

    private static void Apply(ShaderBlob blob, EditedProgram p, byte[] dxbc, AssetRipper.Primitives.UnityVersion version, bool edited)
    {
        var rdef = edited ? Rdef.Read(dxbc) : null;
        var made = new Dictionary<(int, SerializedProgramInfo), int>();
        // The parameter entry for a place of the program: its own, or a copy with what the compiled code binds extra.
        int ParamsFor(ProgramUse use)
        {
            if (rdef == null || use.ParamBlob < 0)
                return use.ParamBlob;
            if (!made.TryGetValue((use.ParamBlob, use.Info), out int index))
            {
                var bytes = blob.Entry(use.ParamBlob);
                var known = new ShaderParams(new AssetsFileReader(new MemoryStream(bytes)), version, true);
                known.CombineCommon(use.Info);
                var own = ParamBlob.Read(bytes);
                index = Inputs.Add(own, known, rdef) ? blob.AddEntry(own.Write(), use.ParamBlob) : use.ParamBlob;
                made[(use.ParamBlob, use.Info)] = index;
            }
            return index;
        }
        if (p.AddedKeywords.Length > 0)
        {
            blob.AddVariant(p.Source, p.AddedKeywords, dxbc, ParamsFor);
            return;
        }
        if (!edited)
            blob.Replace(p.Source.Index, dxbc);
        else
            blob.Replace(p.Source, dxbc);
        foreach (var use in blob.UsesOf(p.Source))
        {
            int index = ParamsFor(use);
            if (index != use.ParamBlob)
                blob.SetParams(use, index);
        }
    }

    private IEnumerable<EditedProgram> Unedited(string name, AssetsFileInstance file, AssetTypeValueField shader, ShaderBlob blob)
    {
        var hlsl = Decompile(name, file, shader, blob);
        return blob.Programs().Select(p => new EditedProgram(p, hlsl[p.Index]));
    }

    // The programs the edits change, as Build would compile them, without compiling. Throws EditException as Build does.
    public List<EditedProgram> Edit(string name, IShaderEdits edits)
    {
        var (file, shader) = Read(name);
        return Edited(name, file, new ShaderBlob(shader), edits);
    }

    private List<EditedProgram> Edited(string name, AssetsFileInstance file, ShaderBlob blob, IShaderEdits edits)
    {
        var sw = Stopwatch.StartNew();
        var version = AssetRipper.Primitives.UnityVersion.Parse(UnityVersion(file));
        var edited = edits.Apply(blob.PassPrograms().Select(p => new SourceProgram(p, VariantWriter.Open(p, blob.Entry, version), name)).ToList()).ToList();
        Time(name, -1, "all", "edit", sw);
        return edited;
    }

    private byte[] Compile(string name, IHlslCompiler compiler, EditedProgram p)
    {
        uint flags = HlslCompiler.OptimizationLevel3 | (p.Source.Strict ? HlslCompiler.IeeeStrictness : 0);
        var sw = Stopwatch.StartNew();
        var code = compiler.Compile(p.Hlsl, "main", p.Source.Target, flags, out var errors);
        Time(name, p.Source.Index, p.Source.Stage, compiler.Dll, sw);
        return code ?? throw new InvalidOperationException($"{name} program {p.Source.Index} ({p.Source.Stage}): {errors}");
    }

    // The template bundle with shader, read from file, in its place.
    public byte[] Bundle(AssetsFileInstance file, AssetTypeValueField shader)
    {
        lock (_gate)
        {
            var sw = Stopwatch.StartNew();
            var bytes = WriteBundle(file, shader);
            Time(shader["m_ParsedForm"]["m_Name"].AsString, -1, "all", "bundle", sw);
            return bytes;
        }
    }

    private byte[] WriteBundle(AssetsFileInstance file, AssetTypeValueField shader)
    {
        // Each bundle starts from the template's own externals, so its bytes do not depend on what was built before it.
        _template.file.Metadata.Externals.Clear();
        _template.file.Metadata.Externals.AddRange(_templateExternals);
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
