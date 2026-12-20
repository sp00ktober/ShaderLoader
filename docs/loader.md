# The loader

What the plugin does with the edit sets mods give it. The orchestrator owns this file; `edits.md` describes the sets.

## For a mod
```csharp
[BepInDependency(ShaderLoader.Plugin.Guid)]
...
private void Awake()
{
    Shaders.Add(MyEdits.Create());     // in Awake, as many as you like
    Shaders.Ready += OnReady;          // optional
}
```
| Member of `ShaderLoader.Shaders` | Meaning |
|---|---|
| `Add(EditSet set)` | registers the set for every shader it names. Throws after the build has started, and for a shader another set already names |
| `Built(string gameShader)` | the edited shader; null before `Ready`, for a name nobody added and for one that stays the game's own |
| `Error(string gameShader)` | why that shader stays the game's own, else null |
| `Ready` | raised once on the main thread, before the game loads its first material; a later subscriber is called at once |

- The loader never touches a material: swapping is the mod's job.
- A built shader has the game shader's name, properties, passes and fallback.
- `EditSet.Tag(name, value)` sets a SubShader tag, such as `Queue`.

## What happens at start
1. The plugins' `Awake` add their sets.
2. A postfix on `VFPreload.PreloadThread` runs the loader before the game's own loading, with the progress on the loading
   screen. When it is done it raises `Ready`, then the game's loading goes on.
3. Per shader: from the cache, or read, decompile, edit and compile. Decompiling and compiling use worker threads; only
   `AssetBundle.LoadFromMemory` needs the main thread. Frames keep being drawn.
4. A shader that fails anywhere (unknown name, `EditException`, compile error, Unity does not load or support it) stays the
   game's own. One log line names the shader, the set and the reason. One failure never affects another shader, and no
   exception leaves the loader.

## Cache
- `BepInEx/cache/shaderloader/`, one file per built shader. A start with a full cache does not open the game's data files.
- The key covers all that goes into the result: the game's data files (name, size, time), the set (its data, and the module
  version id of every assembly its delegates come from), the compiler's file, the loader's build id and the template.
- The edits of a set cover what they capture, element by element, but not static state they read, and a captured value of
  a type the key cannot cover (see `edits.md`, Cache key) makes the set uncacheable: it is built at every start, never
  stored, and one log line says why. The edits of one set run on several worker threads at once.
- A file whose key is no longer asked for is deleted. A damaged file is rebuilt, not trusted.
- Failures are not cached.

## Compiler
`d3dcompiler_47.dll` as the process finds it: Microsoft's on Windows, Wine's or the prefix's own elsewhere. The config entry
`Compiler` names another file (for tests). One log line says which file and version compiled, or that the cache served all.

## For mod authors
`--shaderloader-dump` writes, for every added shader, the decompile and the edited HLSL to `BepInEx/shaderloader-dump/`, also
for a set that fails. `sample/` is a small mod that tints one shader: the shortest working example, and the loader's own test
in the game.

## Boundaries
- All but Unity's and the game's calls lives in `ShaderLoader.Core` and is tested outside the game.
- The loader knows nothing of MultiSun.
