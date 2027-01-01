# ShaderLoader

A BepInEx library for Dyson Sphere Program mods that change the game's shaders without shipping shader code.

A mod ships edits. Your machine reads the shader from your own game files, decompiles it, applies the edits, compiles the
result with the system's HLSL compiler and loads it. No game code is in the mods or in this library.

## Install
Install it with a mod manager as a dependency of the mods that need it, or put the folder `ShaderLoader` into
`BepInEx/plugins`. Players do nothing else.
- The first start builds every shader the mods change, on several threads, while the loading screen shows the progress
  (`ShaderLoader 12/100`). Later starts take the results from `BepInEx/cache/shaderloader/`. The cache is rebuilt when the
  game, a mod, the compiler or ShaderLoader changes, and is safe to delete. A file nobody used for 14 days is deleted; with
  no mod adding shaders nothing is deleted.
- A shader that cannot be changed stays the game's own. `BepInEx/LogOutput.log` has one line for each, with the reason, and one
  summary line: how many shaders were cached, built or failed, and which compiler file was used. When the loader cannot run
  at all (no compiler, a failure, or a game on another Unity line than ShaderLoader is built for: "needs an update"), there
  is one error line instead, and every shader stays the game's own.
- On a dedicated server without a graphics device nothing is built; one line says so.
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
            .Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => p.ReplaceInput("_Color", "_Color * float4(1, 0.3, 0.3, 1)")));
        Shaders.Ready += () => { var shader = Shaders.Built("VF Shaders/Forward/PBR Standard"); /* null: the game's own, see Shaders.Error */ };
    }
}
```
- `Shaders.Add(set)` in `Awake`. `Shaders.Ready` is raised once on the main thread before the game loads its first material.
  The loader never touches a material: swapping is yours. A built shader has the game shader's name, properties, passes and
  fallback.
- Two mods that edit one shader: the later `Add` does not throw; it returns false, the later set is refused as a whole, a
  warning names both mods and the shader, and `Shaders.Error` says why for its shaders that nobody built (`Built` of the shared
  shader is the first mod's and its `Error` is null, so check the result of `Add`).
- A set is checked where it is built: a null or empty id, shader name, HLSL, tag or edit throws `ArgumentException` in your
  code. After `Shaders.Add` the set is yours until the build starts; from then on changing it throws
  `InvalidOperationException`, so finish the set before the loader's first frame. A set the loader cannot key (an edit that
  captures something that throws) is refused with an error naming its mod; other mods are not affected.
- [`sample/`] is this mod in full, with a flag, `--shaderloader-sample`, that renders an object with the game's shader
  and the built one, saves both PNGs under `BepInEx/shaderloader-sample/`, logs pass or fail and quits.
- `--shaderloader-dump` writes the decompile and the edited HLSL of every added shader (also of one that fails) to
  `BepInEx/shaderloader-dump/`.
- What an edit can do: [`docs/edits.md`]. What the loader does and promises: [`docs/loader.md`].
  The shader format it writes: [`docs/unity-shader-format.md`].

## Build
Needs git, the .NET 10 SDK and network (`decompiler/fetch.sh` clones [USCSandbox](https://github.com/nesrak1/USCSandbox) at a
pinned commit and applies the patches in `decompiler/patches`). The game is not needed.
- `scripts/build.sh` builds the plugin (`dist/ShaderLoader`), the sample (`dist/ShaderLoaderSample`) and the tools, and runs
  the tests.
- `scripts/lint.sh` runs the checks CI runs, `scripts/package.sh` packs the plugin for Thunderstore into `dist/package`.
- `tools/compile.sh` compiles the test programs under Wine with Microsoft's and with vkd3d's compiler (environment: `WINE`,
  `WINEPREFIX`, `MS_D3DCOMPILER` for a Microsoft `d3dcompiler_47.dll`); `tools/ShaderLoader.Cli` lists, dumps, edits,
  inspects and checks the shaders of a game's data folder. `template/build.sh` rebuilds the template bundle and needs Unity
  2022.3.62f3.

Contributing: [`CONTRIBUTING.md`].

## Licence
GPL-3.0, because it contains USCSandbox (GPL-3.0). The licences of the other code it ships are in
[`THIRD-PARTY.md`].

## Credits
- [USCSandbox](https://github.com/nesrak1/USCSandbox) by nesrak1 and the shader converter of
  [AssetRipper](https://github.com/AssetRipper/AssetRipper) it comes from: the decompiler.
- [AssetsTools.NET](https://github.com/nesrak1/AssetsTools.NET) by nesrak1 and
  [AssetRipper.Primitives](https://github.com/AssetRipper/AssetRipper.Primitives): reading and writing Unity's files.
- The HLSL compiler is the system's: Microsoft's `d3dcompiler_47.dll` on Windows, [vkd3d](https://gitlab.winehq.org/wine/vkd3d)
  through Wine on Linux. On a Mac under Wine it is whatever the prefix ships, Microsoft's `d3dcompiler_47.dll` in the
  lab setup.

[`sample/`]: https://github.com/sp00ktober/ShaderLoader/tree/main/sample
[`docs/edits.md`]: https://github.com/sp00ktober/ShaderLoader/blob/main/docs/edits.md
[`docs/loader.md`]: https://github.com/sp00ktober/ShaderLoader/blob/main/docs/loader.md
[`docs/unity-shader-format.md`]: https://github.com/sp00ktober/ShaderLoader/blob/main/docs/unity-shader-format.md
[`CONTRIBUTING.md`]: https://github.com/sp00ktober/ShaderLoader/blob/main/CONTRIBUTING.md
[`THIRD-PARTY.md`]: https://github.com/sp00ktober/ShaderLoader/blob/main/THIRD-PARTY.md
