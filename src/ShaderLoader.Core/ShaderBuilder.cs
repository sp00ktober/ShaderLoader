using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderLoader.Decompile;
using ShaderLoader.Edits;
using USCSandbox.Processor;
using UnityVersion = AssetRipper.Primitives.UnityVersion;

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
    private Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)> _shadersByName;
    private string _templateHash;
    private readonly List<AssetsFileExternal> _templateExternals;

    internal BuildTimings Timings { get; } = new BuildTimings();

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
    internal string DataFingerprint()
    {
        var text = new StringBuilder();
        foreach (var path in Directory.GetFiles(_dataDir, "*.assets").OrderBy(p => p, StringComparer.Ordinal))
        {
            var info = new FileInfo(path);
            text.Append(info.Name).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
        }
        return text.ToString();
    }

    // Null when the data files are of the Unity line (major.minor) the template is built by, else what to tell the player:
    // the template's type tree and the blob layout are of one line, and another one would be misread.
    internal string UnityMismatch()
    {
        lock (_gate)
        {
            string first = Directory.GetFiles(_dataDir, "*.assets").OrderBy(p => p, StringComparer.Ordinal).FirstOrDefault();
            if (first == null)
                return null;
            string game = Line(_manager.LoadAssetsFile(first, false).file.Metadata.UnityVersion);
            string template = Line(_template.file.Metadata.UnityVersion);
            return game == null || template == null || game == template
                ? null
                : $"ShaderLoader needs an update for Unity {game} (this ShaderLoader is built for Unity {template})";
        }
    }

    private static string Line(string version)
    {
        var match = Regex.Match(version ?? "", @"^\d+\.\d+");
        return match.Success ? match.Value : null;
    }

    // A hash of the template bundle.
    internal string TemplateHash => _templateHash ??= Hashing.Hex(Hashing.Sha256(_templateBytes));

    private Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)> ShadersByName()
    {
        if (_shadersByName == null)
        {
            _shadersByName = new Dictionary<string, (AssetsFileInstance, AssetFileInfo)>();
            foreach (var path in Directory.GetFiles(_dataDir, "*.assets").OrderBy(p => p, StringComparer.Ordinal))
            {
                var file = _manager.LoadAssetsFile(path, false);
                foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader))
                    _shadersByName[ReadShader(file, info)["m_ParsedForm"]["m_Name"].AsString] = (file, info);
            }
        }
        return _shadersByName;
    }

    // The names of all shaders in the data files.
    internal IEnumerable<string> Names() => ShadersByName().Keys.OrderBy(n => n, StringComparer.Ordinal);

    // The game shader named name: its file and serialized fields.
    internal (AssetsFileInstance File, AssetTypeValueField Shader) Read(string name)
    {
        lock (_gate)
        {
            var clock = Stopwatch.StartNew();
            if (!ShadersByName().TryGetValue(name, out var found))
                throw new KeyNotFoundException($"no shader '{name}' in {_dataDir}");
            var read = (found.File, ReadShader(found.File, found.Info));
            Timings.Add(name, BuildStep.Read, clock.Elapsed.TotalMilliseconds);
            return read;
        }
    }

    private AssetTypeValueField ReadShader(AssetsFileInstance file, AssetFileInfo info) =>
        _shaderType.MakeValue(file.file.Reader, info.GetAbsoluteByteOffset(file.file));

    // The game's Unity version without its trailing build, e.g. 2022.3.62f3.
    internal static UnityVersion VersionOf(AssetsFileInstance file) =>
        UnityVersion.Parse(Regex.Match(file.file.Metadata.UnityVersion, @"^\d+\.\d+\.\d+[a-z]+\d+").Value);

    private Dictionary<int, string> Decompile(string name, AssetsFileInstance file, AssetTypeValueField shader, ShaderBlob blob)
    {
        var clock = Stopwatch.StartNew();
        var hlsl = VariantWriter.Hlsl(shader, blob, VersionOf(file));
        Timings.Add(name, BuildStep.Decompile, clock.Elapsed.TotalMilliseconds);
        return hlsl;
    }

    // Writes the shader's programs to dir (VariantFiles); returns the rows.
    internal List<VariantRow> Dump(string name, string dir)
    {
        var (file, shader) = Read(name);
        return VariantFiles.Write(shader, new ShaderBlob(shader), VersionOf(file), dir);
    }

    // A bundle of the game shader named name. Without edits every D3D11 program is compiled from its decompile; with them
    // only the programs they change, and the rest keep the game's code. An edited program replaces its source or, with added
    // keywords, becomes a new variant next to it; inputs the compiled code binds and the program's parameters lack are added
    // (see Inputs). Throws when an edit does not fit or a program does not compile, so a shader is either all rebuilt or not
    // at all. The same call gives the same bytes.
    public byte[] Build(string name, IHlslCompiler compiler, IShaderEdits edits = null) =>
        Build(name, p => Compile(name, compiler, p), edits);

    // The same, with compile turning an edited program's HLSL into DXBC.
    internal byte[] Build(string name, Func<EditedProgram, byte[]> compile, IShaderEdits edits = null)
    {
        var (file, shader) = Read(name);
        var blob = new ShaderBlob(shader);
        var version = VersionOf(file);
        foreach (var program in edits == null ? Unedited(name, file, shader, blob) : Edited(name, file, blob, edits))
            Apply(blob, program, compile(program), version, edits != null);
        if (edits != null)
        {
            foreach (var (tag, value) in edits.Tags)
                blob.SetTag(tag, value);
        }
        blob.Write();
        return WriteBundle(file, shader);
    }

    private static void Apply(ShaderBlob blob, EditedProgram program, byte[] dxbc, UnityVersion version, bool edited)
    {
        var definitions = edited ? ResourceDefinitions.Read(dxbc) : null;
        var entryFor = new Dictionary<(int, SerializedProgramInfo), int>();
        // The parameter entry for a place of the program: its own, or a copy with what the compiled code binds extra.
        int ParameterEntryFor(ProgramUse use)
        {
            if (definitions == null || use.ParamBlob < 0)
                return use.ParamBlob;
            if (!entryFor.TryGetValue((use.ParamBlob, use.Info), out int entry))
            {
                byte[] bytes = blob.ReadEntry(use.ParamBlob);
                var known = new ShaderParams(new AssetsFileReader(new MemoryStream(bytes)), version, true);
                known.CombineCommon(use.Info);
                var parameters = ParamBlob.Read(bytes);
                entry = InputBinder.AddMissing(parameters, known, definitions) ? blob.AddEntry(parameters.Write(), use.ParamBlob) : use.ParamBlob;
                entryFor[(use.ParamBlob, use.Info)] = entry;
            }
            return entry;
        }
        if (program.AddedKeywords.Length > 0)
        {
            blob.AddVariant(program.Source, program.AddedKeywords, dxbc, ParameterEntryFor);
            return;
        }
        if (!edited)
            blob.Replace(program.Source.Index, dxbc);
        else
            blob.Replace(program.Source, dxbc);
        foreach (var use in blob.UsesOf(program.Source))
        {
            int entry = ParameterEntryFor(use);
            if (entry != use.ParamBlob)
                blob.SetParams(use, entry);
        }
    }

    private IEnumerable<EditedProgram> Unedited(string name, AssetsFileInstance file, AssetTypeValueField shader, ShaderBlob blob)
    {
        var hlsl = Decompile(name, file, shader, blob);
        return blob.Programs().Select(program => new EditedProgram(program, hlsl[program.Index]));
    }

    // The programs the edits change, as Build would compile them, without compiling. Throws EditException as Build does.
    public List<EditedProgram> Edit(string name, IShaderEdits edits)
    {
        var (file, shader) = Read(name);
        return Edited(name, file, new ShaderBlob(shader), edits);
    }

    private List<EditedProgram> Edited(string name, AssetsFileInstance file, ShaderBlob blob, IShaderEdits edits)
    {
        var clock = Stopwatch.StartNew();
        var version = VersionOf(file);
        var sources = blob.PassPrograms().Select(program => new SourceProgram(program, VariantWriter.OpenProgram(program, blob.ReadEntry, version), name)).ToList();
        var edited = edits.Apply(sources).ToList();
        Timings.Add(name, BuildStep.Edit, clock.Elapsed.TotalMilliseconds);
        return edited;
    }

    private byte[] Compile(string name, IHlslCompiler compiler, EditedProgram program)
    {
        uint flags = HlslCompiler.OptimizationLevel3 | (program.Source.Strict ? HlslCompiler.IeeeStrictness : 0);
        var clock = Stopwatch.StartNew();
        var code = compiler.Compile(program.Hlsl, "main", program.Source.Target, flags, out var errors);
        Timings.Add(name, BuildStep.Compile, clock.Elapsed.TotalMilliseconds);
        return code ?? throw new InvalidOperationException($"{name} program {program.Source.Index} ({program.Source.Stage}): {errors}");
    }

    // The template bundle with the shader, read from file, in its place.
    private byte[] WriteBundle(AssetsFileInstance file, AssetTypeValueField shader)
    {
        lock (_gate)
        {
            var clock = Stopwatch.StartNew();
            // Each bundle starts from the template's own externals, so its bytes do not depend on what was built before it.
            _template.file.Metadata.Externals.Clear();
            _template.file.Metadata.Externals.AddRange(_templateExternals);
            foreach (var dependency in shader["m_Dependencies.Array"].Children)
                Relink(file, dependency);
            foreach (var texture in shader["m_NonModifiableTextures.Array"].Children)
                Relink(file, texture["second"]);
            _template.file.GetAssetsOfType(AssetClassID.Shader)[0].SetNewData(shader);
            _bundle.file.BlockAndDirInfo.DirectoryInfos[0].SetNewData(_template.file);
            var stream = new MemoryStream();
            _bundle.file.Write(new AssetsFileWriter(stream), 0);
            Timings.Add(shader["m_ParsedForm"]["m_Name"].AsString, BuildStep.Bundle, clock.Elapsed.TotalMilliseconds);
            return stream.ToArray();
        }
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
