# Contributing

- **No game code** in any commit: no decompiled HLSL, no bytecode, no excerpt of either, in code, tests, docs or commit
  messages. Names of shaders, passes, keywords, inputs and semantics are fine.
- Test shaders are our own (`tests/ShaderLoader.Tests/Shaders`); their bytecode may be committed next to the source, made by
  `tools/compile.sh`.
- `src/ShaderLoader.Core` never references UnityEngine, so tests and tools run it outside the game.
- `docs/edits.md` is the contract of the edit API. If code and contract disagree, fix one of them in the same change.

`scripts/build.sh` builds and tests, `scripts/lint.sh` runs the checks CI runs.
