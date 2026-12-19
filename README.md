# ShaderLoader

A BepInEx library for Dyson Sphere Program mods that change the game's shaders without shipping shader code. A mod ships
edits; the player's machine reads the shader from its own game files, decompiles it, applies the edits, compiles it with
the system's HLSL compiler and loads the result.

## For players
Install it like any BepInEx plugin (folder `BepInEx/plugins/ShaderLoader`), next to the mods that ask for it.
- The first start builds every shader the mods change, on several threads, while the loading screen shows the progress
  (`ShaderLoader 12/100`). Later starts take the results from `BepInEx/cache/shaderloader/`; the cache is rebuilt when the
  game, a mod, the compiler or ShaderLoader changes, and safe to delete.
- A shader that cannot be changed stays the game's own. `BepInEx/LogOutput.log` has one line for each, with the reason, and
  one summary line (how many were cached, built or failed, and which compiler file).
- Config `BepInEx/config/shaderloader.cfg`: `Compiler` (a d3dcompiler DLL instead of the system's `d3dcompiler_47.dll`) and
  `Threads` (0 picks from the processor count).

## For mod authors
```csharp
[BepInDependency(ShaderLoader.Plugin.Guid)]
public sealed class MyMod : BaseUnityPlugin
{
    private void Awake()
    {
        Shaders.Add(new EditSet("my.mod", "VF Shaders/Forward/PBR Standard")
            .Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => p.Read("_Color", "_Color * float4(1, 0.3, 0.3, 1)")));
        Shaders.Ready += () => { var shader = Shaders.Built("VF Shaders/Forward/PBR Standard"); /* null: the game's own, see Shaders.Error */ };
    }
}
```
- `Shaders.Add(set)` in `Awake`; it throws after the build started and for a shader another set names. `Shaders.Ready` is
  raised once on the main thread before the game loads its first material. The loader never touches a material: swapping
  is yours. A built shader has the game shader's name, properties, passes and fallback.
- `sample/` is this mod in full, with a flag, `--shaderloader-sample`, that renders an object with the game's shader and the
  built one, saves both PNGs under `BepInEx/shaderloader-sample/`, logs pass or fail and quits.
- `--shaderloader-dump` writes the decompile and the edited HLSL of every added shader (also of one that fails) to
  `BepInEx/shaderloader-dump/`.
- What an edit can do: `docs/edits.md`. What the loader does and promises: `docs/loader.md`.

## Building
`scripts/build.sh` builds the plugin (`dist/ShaderLoader`), the sample (`dist/ShaderLoaderSample`) and the tools, and runs
the tests; none needs the game.

## Notes
- Plan and decisions: `DSP/docs/shader-loader.md`. Rules for agents: `docs/agents.md`.
- Licence: GPL-3.0 (contains USCSandbox, GPL-3.0). AssetsTools.NET and AssetRipper.Primitives are MIT.
- No game code in this repository: no decompiled HLSL, no bytecode of game shaders, not in tests either.
