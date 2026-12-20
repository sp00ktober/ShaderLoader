# ShaderLoader.Proof

The proof that an edit which changes nothing changes nothing. Run it after the decompiler or the edit plan changed, with the
game installed.

```
dotnet build tools/ShaderLoader.Proof -c Release
dotnet tools/ShaderLoader.Proof/bin/Release/ShaderLoader.Proof.dll identity <game data dir> <names file> <out dir> <sample size>
tools/compile.sh <out dir>/base <out dir>/<batch>...      # compile what identity wrote
dotnet tools/ShaderLoader.Proof/bin/Release/ShaderLoader.Proof.dll canon <out dir>/game <out dir>/<batch>...
```

`identity` picks up to `<sample size>` programs of the shaders in the names file (`ShaderLoader.Cli list` makes one). For each it
writes the unedited HLSL to `<out dir>/base` and the HLSL of every batch of identity edits (replace every product by itself,
every sum, every dot, and so on) to `<out dir>/<batch>`, with a `variants.tsv` that `tools/compile.sh` reads, and the game's own
bytecode to `<out dir>/game`. `canon` then says, per batch, how many programs compile to the same computation as the game's:
identical code, same structure, same up to reassociation, same on random inputs, or different.
