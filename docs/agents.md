# Rules for agents

The rules of `mods/multisun/docs/agents.md` apply here too (worktrees, local commits only, no attribution lines, style,
game runs, disk, report). In addition:
- Work only in the worktree your brief names. An orchestrator reviews and merges.
- **No game code** in any commit: no decompiled HLSL, no bytecode, no excerpt of either, in code, tests, docs or commit
  messages. Names of shaders, passes, keywords, inputs and semantics are fine. Decompiled output lives in `runs/` only.
- Test shaders are our own. Their bytecode may be committed next to their source.
- `src/ShaderLoader.Core` never references UnityEngine, so tests and tools run it outside the game.
- `docs/edits.md` is the contract of the edit API. If it cannot be built as written, or is wrong, stop and say so in
  your report; don't change it yourself.
