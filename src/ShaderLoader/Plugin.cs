using System;
using System.IO;
using System.Linq;
using BepInEx;
using UnityEngine;

namespace ShaderLoader;

// Mods that change game shaders depend on this plugin ([BepInDependency(ShaderLoader.Plugin.Guid)]) and build them with
// NewBuilder and Load.
[BepInPlugin(Guid, "ShaderLoader", "0.1.0")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "shaderloader";

    private static string _dir;

    private void Awake() => _dir = Path.GetDirectoryName(Info.Location);

    // A builder reading the running game's shaders.
    public static ShaderBuilder NewBuilder() => new ShaderBuilder(Application.dataPath, File.ReadAllBytes(Path.Combine(_dir, "shaderloader-template.bundle")));

    // The shader in a bundle that ShaderBuilder.Build made.
    public static Shader Load(byte[] bundle)
    {
        var loaded = AssetBundle.LoadFromMemory(bundle);
        if (loaded == null)
            throw new InvalidOperationException("the shader bundle did not load");
        var shader = loaded.LoadAllAssets<Shader>().FirstOrDefault();
        loaded.Unload(false); // every bundle has the template's name, so none can stay loaded
        return shader;
    }
}
