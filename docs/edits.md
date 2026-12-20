# Edits

How a mod describes its changes to a game shader.

## Model
- A shader has programs: one per pass, stage and keyword set. The decompiler writes each as HLSL with the inputs by name,
  a function `run()` that holds the game's code, and a `main()` that calls it.
- An edit is C# code that gets a `Program`, finds places by what the code reads and where values go, and replaces them.
  It never names registers, instruction numbers or the game's constants.
- The mod's own HLSL (the prelude) holds the functions the replacements call.
- Any failed lookup, count or coverage check throws `EditException`. The shader then stays the game's own. An edit's own check throws `p.Fail(message)`, which names the program in the message.

## Edit set
```csharp
new EditSet("my.mod", "Game/Shader A", "Game/Shader B")       // one set may serve a family
    .Prelude(hlsl)                                            // the mod's functions and statics
    .Input("float4", "_My_Dirs", 4)                           // new inputs, bound by name like any Unity property;
    .Texture("Texture2D<float4>", "_ShadowMapTexture")        //   an input the program already has is not added twice
    .Tag("Queue", "Transparent-1")                         // a SubShader tag
    .Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => { ... })
    .Variant(p => p.Is(Stage.Pixel, "FORWARDADD", "DIRECTIONAL"), new[] { "SHADOWS_SCREEN" }, p => { ... });
```
- `Edit` runs on every program the filter accepts; a filter that accepts none throws.
- The edits of one set run on several worker threads at once, each on its own program. They share no mutable state:
  a variable they capture (a list, a dictionary, a counter) must be read only, or it is a race.
- `Variant` clones each accepted program for its keywords plus the added ones, after the set's `Edit`s ran on it.
- `Is(stage, lightMode, keywords...)`: the program has at least these keywords. A pass has a program per keyword set, so
  `"DIRECTIONAL"` also accepts those with more keywords, such as the instanced ones.
- Inputs are found in the compiled code, so a prelude may declare its own too, in a cbuffer of its own name. Never outside
  a cbuffer: those land in `$Globals`, which is the game's.
- A `SHADOWS_SCREEN` variant of an extra-light pass needs the pixel stage only, unless it reads a stage input that only
  Unity's own shadow vertex program writes. Details of Unity's side: `unity-shader-format.md`.

### Cache key
The result is cached under a key made of the set's data and, for every filter and edit, the module version id and method
of the delegate plus what its closure captures: strings, enums, numbers, and arrays, lists and other enumerables of
them (element by element), nested closures and delegates. Another captured type (a class instance, a struct, a
dictionary) cannot be keyed: the set is then not cached, built at every start, and the loader logs it once, naming the
captured variable. Static state an edit reads (a static field, a config entry) is not captured and not part of the key;
a mod that changes the result by such a setting puts the setting into a captured value or into the set's own data
(prelude, inputs, tags), or the cache serves the result of the old setting.

## The program as a graph
Values are scalars in static single assignment form, taken from the instruction list:
- A vector instruction gives one value per component it writes. `mad` is a multiply and an add, and `saturate`, negation
  and absolute value are values of their own, so each can be found and replaced. A plain move is the same value.
- `if`/`else` joins are `Select` values of the condition and both sides. The game's programs have no loops; a program with
  one throws.
- A `mad` is printed as the `mad` intrinsic, which both compilers keep as one instruction: a product and a sum round once
  more, and noise made of `frac` shows it. Where an edit replaces the product it becomes a product and a sum.
- Leaves: `Input` (a cbuffer member's component, by name), `StageInput` (a stage input, by semantic), `Constant`.
  A texture read is a value of its texture (by name) and its coordinates.
- A `Value` here is one scalar or the 2-4 scalars of a vector, in order.

### Queries
| Query | Result |
|---|---|
| `p.StageInput(semantic)` | the stage input of that semantic, also one the game's code does not read, such as `SV_POSITION` |
| `p.Values(kind)` | every value of a kind |
| `p.Dots(input)` | every dot product with `input` as one side: the result, `Other` (the other side without its sign) and `Sign` |
| `p.Factors(input)` | every value multiplied by `input` |
| `v.Leaves` | the names of all leaves the value depends on |
| `v.IsStageInput` | it is a stage input, at most moved or negated |
| `v.Uses` | the values computed directly from it; each `Use` is an operand, so one value used twice gives two |
| `v.Chain(...)` | follows the only use, and stops before a value that is used more than once or (`throughConstantsOnly: true`) that takes anything but constants and the value itself |
| `a.Joins(b)` | the first values that depend on both, with how they combine: `Scale` (multiply, divide) or `Mix` (anything else) |
| `x.Meets(input)` | whether the value ever flows into one that also depends on `input` |
| `x.Reaches(value)` | whether the value flows into this one. Tells the uses of a shared value apart, where `Meets` is true for nearly all |
| `x.Scales(input)` | all first joins with `input` are `Scale`; throws if some are and some are not |
| `v.Again(from, expr)` | an expression: `v` computed again with `expr` in place of the value `from`. Between the two only float arithmetic with constants is allowed, else it throws. For a value whose uses need different inputs, without naming the game's constants |
| `set.One()`, `set.Exactly(n)`, `set.Where(...)` | the set, checked |

`Joins`, `Meets`, `Reaches` and `Scales` work on a value and on a single use.

### Replacements
| Call | Effect |
|---|---|
| `p.ReplaceInput(input, expr)` | every read of the member gives `expr`, cast to the member's type |
| `p.Zero(names...)` | members read zero and textures sample zero; a name the program lacks is skipped |
| `v.Replace(expr, args...)` | the value becomes `expr` for all its uses. `{0}` is the game's value, `{1}`... the args (other values) |
| `v.Replace(uses, expr, args...)` | the same, for these uses only |
| `dot.Replace(...)` | the unsigned dot is replaced; the sign is applied after it |
| `p.Entry(hlsl)` | the statement `main()` runs instead of `run();` |
| `p.RequireCovered(inputs...)` | throws unless every path from these inputs to an output or a discard passes a replaced value |

- An arg must be computed on every path before the place that uses it, and be stored by the game (a product inside a `mad`
  is not). Only floats can be replaced. Otherwise the call throws.
- A single use can't be replaced at an `if`/`else` join, in an index, or where several values share one read, such as
  texture coordinates: replace the value.
- `RequireCovered` counts replaced values only, not `ReplaceInput` and `Zero`.

## Several suns in one pass
`run()` may be called more than once, so a loop over suns needs nothing special. The prelude makes the sun's inputs statics
(`p.ReplaceInput("_SunDir", "sunDir")`), replaces each per-sun term by a function that collects it, and sets the entry:
```hlsl
static bool gather; static float weight, lit;
float Lit(float x) { if (gather) { lit += weight * x; return x; } return lit; }
void Suns() { gather = true; [unroll] for (int k = 0; k < 4; k++) { sunDir = ...; weight = ...; run(); } gather = false; run(); }
```
The compiler drops what a call does not need. `p.RequireCovered("_SunDir")` proves that the last call depends on collected values only.

Cost against a hand-written loop, measured on the atmosphere filling the screen (2026-12-16, one Mac, Microsoft's
compiler): 0.10 ms more per frame with one sun, the same with four; two and three were not measured. The unrolled loop was
the fastest form: a real loop was slower with four suns, a branch that skips empty slots slower with any number.

## Printing
A program without edits prints exactly as before, so the proof that the unedited decompile renders like the game holds
for everything an edit does not touch. A replaced value is written back after its instruction; args are copied to a
variable where they are computed, since registers are reused.
