# Changelog

## 0.2.0
- Build the shaders a mod edits from the player's own game files: decompile, edit, compile, load.
- A build cache under `BepInEx/cache/shaderloader/`, rebuilt when the game, a mod, the compiler or the loader changes.
- Edit sets with queries on values, dot products and texture reads, new inputs and new keyword variants.
- `--shaderloader-dump` writes the decompile and the edited HLSL of every added shader.
- One summary line in the log; the seconds per step go to the debug level.
