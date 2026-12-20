using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderLoader;

// The shaders of a game's data folder or of one bundle, as the verbs read them.
internal sealed class ShaderSource : IDisposable
{
    private readonly string _path;
    private readonly ShaderBuilder _builder;        // set for a data folder
    private readonly AssetsManager _manager;        // set for a bundle
    private readonly AssetsFileInstance _bundleAssets;

    private ShaderSource(string path, ShaderBuilder builder, AssetsManager manager, AssetsFileInstance bundleAssets)
    {
        _path = path;
        _builder = builder;
        _manager = manager;
        _bundleAssets = bundleAssets;
    }

    public static ShaderSource Open(string path)
    {
        if (Directory.Exists(path))
            return new ShaderSource(path, NewBuilder(path), null, null);
        var manager = new AssetsManager();
        var bundle = manager.LoadBundleFile(path, true);
        return new ShaderSource(path, null, manager, manager.LoadAssetsFileFromBundle(bundle, 0, false));
    }

    public static ShaderBuilder NewBuilder(string dataDir) =>
        new ShaderBuilder(dataDir, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaderloader-template.bundle")));

    // The name of the folder a shader's files go to.
    public static string Folder(string shader) => shader.Replace('/', '_');

    public IEnumerable<string> Names()
    {
        if (_builder != null)
            return _builder.Names();
        return _bundleAssets.file.GetAssetsOfType(AssetClassID.Shader)
            .Select(info => NameOf(_manager.GetBaseField(_bundleAssets, info))).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    // The shader's file and serialized fields. Throws KeyNotFoundException when there is no such shader.
    public (AssetsFileInstance File, AssetTypeValueField Shader) Read(string name)
    {
        if (_builder != null)
            return _builder.Read(name);
        foreach (var info in _bundleAssets.file.GetAssetsOfType(AssetClassID.Shader))
        {
            var shader = _manager.GetBaseField(_bundleAssets, info);
            if (NameOf(shader) == name)
                return (_bundleAssets, shader);
        }
        throw new KeyNotFoundException($"no shader '{name}' in {_path}");
    }

    public void Dispose()
    {
        _builder?.Dispose();
        _manager?.UnloadAll(true);
    }

    private static string NameOf(AssetTypeValueField shader) => shader["m_ParsedForm"]["m_Name"].AsString;
}
