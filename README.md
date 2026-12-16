# ShaderLoader

A BepInEx library for Dyson Sphere Program mods that change the game's shaders without shipping shader code. A mod ships
edits; the player's machine reads the shader from its own game files, decompiles it, applies the edits, compiles it with
the system's HLSL compiler and loads the result.

- Plan and decisions: `DSP/docs/shader-loader.md`. How edits work: `docs/edits.md`. Rules for agents: `docs/agents.md`.
- Licence: GPL-3.0 (contains USCSandbox, GPL-3.0). AssetsTools.NET and AssetRipper.Primitives are MIT.
- No game code in this repository: no decompiled HLSL, no bytecode of game shaders, not in tests either.
