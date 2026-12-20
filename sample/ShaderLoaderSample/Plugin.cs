using System;
using System.Linq;
using BepInEx;
using ShaderLoader;
using ShaderLoader.Edits;

namespace ShaderLoaderSample;

// Tints "VF Shaders/Forward/PBR Standard" red through one edit: the material's color is multiplied in the lit pass. The mod
// swaps no material; with --shaderloader-sample it runs Proof, the loader's own test in the game.
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
[BepInDependency(ShaderLoader.Plugin.Guid)]
public sealed class Plugin : BaseUnityPlugin
{
    private const string Target = "VF Shaders/Forward/PBR Standard";

    internal void Awake() // called by Unity
    {
        Shaders.Add(Tint());
        if (Environment.GetCommandLineArgs().Contains("--shaderloader-sample"))
            Shaders.Ready += () => StartCoroutine(Proof.Run(Logger, Target));
    }

    // The whole mod: the albedo color of the lit pass, times a red.
    public static EditSet Tint() =>
        new EditSet("shaderloader.sample", Target)
            .Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => p.ReplaceInput("_Color", "_Color * float4(1.0, 0.3, 0.3, 1.0)"));
}
