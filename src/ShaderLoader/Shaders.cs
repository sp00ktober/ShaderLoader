using System;
using System.Collections.Generic;
using System.Linq;
using ShaderLoader.Edits;
using UnityEngine;

namespace ShaderLoader;

// What a mod sees of the loader: register edit sets in Awake, take the built shaders once Ready is raised. The loader never
// touches a material; swapping is the mod's job.
public static class Shaders
{
    internal static readonly EditRegistry Registry = new EditRegistry();
    private static readonly Dictionary<string, Shader> BuiltShaders = new Dictionary<string, Shader>();
    private static readonly Dictionary<string, string> Errors = new Dictionary<string, string>();
    private static event Action ReadyHandlers;
    private static bool _ready;

    // Registers the set for every shader it names. Throws after the build has started, and for a shader another set already names.
    public static void Add(EditSet set) => Registry.Add(set);

    // The edited shader: null before Ready, for a name nobody added and for one that stays the game's own.
    public static Shader Built(string gameShader)
    {
        lock (BuiltShaders)
            return _ready && BuiltShaders.TryGetValue(gameShader, out var shader) ? shader : null;
    }

    // Why the shader stays the game's own, else null.
    public static string Error(string gameShader)
    {
        lock (BuiltShaders)
            return _ready && Errors.TryGetValue(gameShader, out var error) ? error : null;
    }

    // Raised once on the main thread, before the game loads its first material; a later subscriber is called at once.
    public static event Action Ready
    {
        add
        {
            bool now;
            lock (BuiltShaders)
            {
                now = _ready;
                if (!now)
                    ReadyHandlers += value;
            }
            if (now)
                value();
        }
        remove
        {
            lock (BuiltShaders)
                ReadyHandlers -= value;
        }
    }

    internal static void Set(string shader, Shader built, string error)
    {
        lock (BuiltShaders)
        {
            if (built != null)
                BuiltShaders[shader] = built;
            else
                Errors[shader] = error;
        }
    }

    // Every added shader without a result stays the game's own, for this reason.
    internal static void FillMissing(string why)
    {
        lock (BuiltShaders)
        {
            foreach (var set in Registry.Start())
            {
                foreach (string shader in set.Shaders.Where(s => !BuiltShaders.ContainsKey(s) && !Errors.ContainsKey(s)))
                    Errors[shader] = why;
            }
        }
    }

    internal static void RaiseReady()
    {
        Action handlers;
        lock (BuiltShaders)
        {
            if (_ready)
                return;
            _ready = true;
            handlers = ReadyHandlers;
            ReadyHandlers = null;
        }
        if (handlers == null)
            return;
        foreach (Action handler in handlers.GetInvocationList())
        {
            try
            {
                handler();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("a Shaders.Ready handler threw: " + e);
            }
        }
    }
}
