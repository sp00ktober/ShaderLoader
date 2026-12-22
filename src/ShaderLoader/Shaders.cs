using System;
using System.Linq;
using ShaderLoader.Edits;
using UnityEngine;

namespace ShaderLoader;

// What a mod sees of the loader: register edit sets in Awake, take the built shaders once Ready is raised. The loader never
// touches a material; swapping is the mod's job.
public static class Shaders
{
    internal static readonly EditRegistry Registry = new EditRegistry();
    private static readonly ResultBoard<Shader> Board = new ResultBoard<Shader>(e => Plugin.Log.LogError("a Shaders.Ready handler threw: " + e));

    // Registers the set for every shader it names. Returns false when the set is refused as a whole because a shader it names
    // is another mod's already (a warning names both; Error says why for the shaders that stay unbuilt); throws after the build has started.
    public static bool Add(EditSet set)
    {
        string refused = Registry.Add(set);
        if (refused == null)
            return true;
        Plugin.Log.LogWarning("ShaderLoader: " + refused);
        Board.Refuse(set.Shaders, refused);
        return false;
    }

    // The edited shader: null before Ready, for a name nobody added and for one that stays the game's own.
    public static Shader Built(string gameShader) => Board.Built(gameShader);

    // Why the shader stays the game's own, else null; null for a built one; also why a set naming it was refused (see Add).
    public static string Error(string gameShader) => Board.Error(gameShader);

    // Raised once on the main thread, before the game loads its first material; a later subscriber is called at once.
    public static event Action Ready
    {
        add => Board.AddReady(value);
        remove => Board.RemoveReady(value);
    }

    internal static void Set(string shader, Shader built, string error) => Board.Set(shader, built, error);

    // Every added shader without a result stays the game's own, for this reason.
    internal static void FillMissing(string why) => Board.FillMissing(Registry.Start().SelectMany(s => s.Shaders), why);

    internal static void RaiseReady() => Board.RaiseReady();
}
