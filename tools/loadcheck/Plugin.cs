using System;
using System.Collections;
using System.IO;
using System.Linq;
using BepInEx;
using ShaderLoader;
using ShaderLoader.Edits;
using UnityEngine;

namespace LoadCheck;

// Flags: --loadcheck-lit <file> tints every shader named in the file (one per line) through one set, as a mod that changes
// a hundred shaders would; --loadcheck-bad adds a set whose edit does not fit next to one that does. Logs what Shaders
// answers once Ready is raised, then quits.
[BepInPlugin("shaderloader.loadcheck", "LoadCheck", "0.1.0")]
[BepInDependency(ShaderLoader.Plugin.Guid)]
public sealed class Plugin : BaseUnityPlugin
{
    private const string Bad = "VF Shaders/Forward/VFF Water", Good = "VF Shaders/Forward/PBR Standard";
    private string[] _lit = new string[0];

    private void Awake()
    {
        var args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, "--loadcheck-lit");
        bool bad = args.Contains("--loadcheck-bad");
        if (at < 0 && !bad)
            return;
        if (at >= 0)
        {
            _lit = File.ReadAllLines(args[at + 1]).Where(l => l.Length > 0 && !(bad && (l == Bad || l == Good))).ToArray();
            Shaders.Add(new EditSet("loadcheck.lit", _lit).Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => p.Read("_LightColor0", "_LightColor0 * float4(1.0, 0.3, 0.3, 1.0)")));
        }
        if (bad)
        {
            Shaders.Add(new EditSet("loadcheck.bad", Bad).Edit(p => p.Is(Stage.Pixel), p => p.Read("_NoSuchInput", "float4(0, 0, 0, 0)")));
            Shaders.Add(new EditSet("loadcheck.good", Good).Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => p.Read("_LightColor0", "_LightColor0 * float4(1.0, 0.3, 0.3, 1.0)")));
        }
        Shaders.Ready += () => StartCoroutine(Report(bad));
    }

    private IEnumerator Report(bool bad)
    {
        yield return null;
        int built = _lit.Count(s => Shaders.Built(s) != null);
        if (_lit.Length > 0)
            Logger.LogInfo($"LoadCheck: lit {built} of {_lit.Length} shaders built, {_lit.Count(s => Shaders.Error(s) != null)} with an error");
        if (bad)
        {
            Logger.LogInfo($"LoadCheck: bad set: Built {(Shaders.Built(Bad) == null ? "null" : "SET")}, Error '{Shaders.Error(Bad)}'");
            Logger.LogInfo($"LoadCheck: good set: Built {(Shaders.Built(Good) == null ? "null" : "set")}, Error {(Shaders.Error(Good) ?? "null")}");
        }
        Logger.LogInfo("LoadCheck: done");
        Application.Quit();
    }
}
