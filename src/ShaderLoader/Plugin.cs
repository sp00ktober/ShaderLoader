using System;
using System.Collections;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace ShaderLoader;

// Mods that change game shaders depend on this plugin ([BepInDependency(ShaderLoader.Plugin.Guid)]), register edit sets with
// Shaders.Add in Awake and take the built shaders from Shaders.Built once Shaders.Ready is raised. NewBuilder and Load are
// for tools that build a shader by hand.
[BepInPlugin(Guid, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "shaderloader";

    internal static ManualLogSource Log;
    internal static string Dir;
    internal static ConfigEntry<string> CompilerFile;
    internal static ConfigEntry<int> Threads;

    internal void Awake() // called by Unity
    {
        Log = Logger;
        Dir = Path.GetDirectoryName(Info.Location);
        CompilerFile = Config.Bind("General", "Compiler", "", "A d3dcompiler DLL to compile with, instead of the d3dcompiler_47.dll the process finds. For tests.");
        Threads = Config.Bind("General", "Threads", 0, "Worker threads for building shaders; 0 picks one from the processor count.");
        try
        {
            var original = AccessTools.Method(AccessTools.TypeByName("VFPreload"), "PreloadThread");
            new Harmony(Guid).Patch(original, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterPreloadThread)));
        }
        catch (Exception e)
        {
            Log.LogError("ShaderLoader cannot hook the game's loading, so every shader stays the game's own: " + e.Message);
            StartCoroutine(Loader.GiveUp("the game's loading could not be hooked"));
        }
    }

    // The loader's coroutine runs first, then the game's own loading.
    private static void AfterPreloadThread(object __instance, ref IEnumerator __result) =>
        __result = Loader.Then(__instance, __result);

    // A builder reading the running game's shaders.
    public static ShaderBuilder NewBuilder() => new ShaderBuilder(Application.dataPath, File.ReadAllBytes(Path.Combine(Dir, "shaderloader-template.bundle")));

    // The shader in a bundle that ShaderBuilder.Build made. The bundle is unloaded at once, since every bundle has the
    // template's name and Unity keeps no two of one name; the shader stays.
    public static Shader Load(byte[] bundle)
    {
        var loaded = AssetBundle.LoadFromMemory(bundle);
        if (loaded == null)
            throw new InvalidOperationException("the shader bundle did not load");
        try
        {
            return loaded.LoadAllAssets<Shader>().FirstOrDefault();
        }
        finally
        {
            loaded.Unload(false);
        }
    }
}
