# Unity's serialized shader (2022.3.62f3, D3D11)

What ShaderBuilder writes for new inputs and new variants. Source of every row: our own shaders in
`template/Assets/ShaderLoader/Study` (`template/build-study.sh` builds them with Unity), printed with `tools/blobdump`
and diffed in pairs that differ in one thing (an extra uniform, `multi_compile_fwdadd` against `..._fullshadows`, a
keyword that adds every input kind). The tests (`tests/ShaderLoader.Tests`) compare ShaderBuilder's output with Unity's.

## Shader (`m_ParsedForm`)
| Field | Meaning |
|---|---|
| `m_KeywordNames`, `m_KeywordFlags` | every keyword of the shader, in order of first use (the four stereo ones first); one flag byte each (0 for all studied: global keywords) |
| pass `m_NameIndices` | (name, index) sorted by ordinal name; the index numbers the pass's property names in order of first use; only the common parameters refer to it |
| pass `m_State.m_Tags` | sorted (KEY, value); `multi_compile_fwdadd_fullshadows` adds `SHADOWSUPPORT=true` to the pass, `multi_compile_fwdadd` does not (not needed for a variant, see below) |
| stage `m_PlayerSubPrograms[tier][i]` | a program's slot: `m_BlobIndex`, `m_KeywordIndices` (indices into `m_KeywordNames`, ascending), `m_ShaderRequirements`, `m_GpuProgramType` (15 to 18: vs and ps of SM4 and SM5). Our builds fill tier 3 only; the list order follows the pragma expansion, a variant listed next to its source is found (game) |
| stage `m_ParameterBlobIndices[tier][i]` | parallel to the slots: the entry that holds the program's own parameters |
| stage `m_SerializedKeywordStateMask` | ascending keyword indices the stage selects on: all keywords of the pass's `multi_compile` lines, also those no program of the stage lists |
| stage `m_CommonParameters` | what every program of the stage in this pass has: partial constant buffers (`m_IsPartialCB`), bindings, textures, buffers, by name index |

## Blob entries
A program entry is: version, type, four statistics, the keywords (count, then each as length, bytes, padding to 4; sorted by
ordinal), the size of the program data, the data (Unity's header, the DXBC with its reflection stripped, padding) and the
bind channels. Programs of the same keywords and code are one entry, also across passes (FORWARDBASE and FORWARDADD
`DIRECTIONAL`): one entry then has slots in several passes, each with its own parameter entry (the common parameters differ).

A parameter entry (`ParamBlob`): version, constant buffers (name, size, members: name, type, rows, columns, matrix, array size,
byte offset; structs), then bindings (name, kind, ...): texture (slot, sampler slot, dimension << 1 | multisampled),
constant buffer (slot, 0), buffer (slot, 1), UAV, sampler. It holds the members and bindings that are not common, and a record
of every buffer the program uses, with no members when the common parameters have them all. A buffer's size is the size of the
declaration in Unity's own compile (240 in the DXBC, 256 in the entry): it never shrinks here.

## Inputs
The compiled code's RDEF chunk says what it binds; an input is new when the program's parameters (own and common) have nothing
at its register or offset. The decompiled code declares the game's inputs at their registers and offsets, so those are the game's.

| RDEF | Added to the program's own entry as |
|---|---|
| member of a cbuffer (float, int, uint; scalar, vector, array; float4x4) | member of that buffer's record: type 0 float, 1 int or uint, rows 1 x columns, matrix 4x4, array size (0 for none), offset; the record's size grows to the cbuffer's |
| cbuffer not bound yet (register b#) | record and constant buffer binding (slot, 0); Unity binds its members by name from the material, then the globals |
| texture (dimension 2D, 3D, cube, 2D array, cube array, 2DMS) | texture binding: slot t#, sampler slot of the sampler named `sampler<name>` or -1, dimension 2 3 4 5 6 (2DMS: 2 and multisampled) |
| structured, byte-address or typed buffer | buffer binding: slot t#, 1 |

Not plain, so it throws: structs, bool, double and half members, matrices other than float4x4, matrix arrays, UAVs, tbuffers, other
texture dimensions, and a sampler not named after a texture (Unity keeps those as sampler states: bind point and state).
New inputs outside any cbuffer land in `$Globals` at a free register, which the program has already: declare them in a cbuffer.
Both compilers give the same RDEF except that vkd3d lists a ByteAddressBuffer as a typed buffer (input type 2, dimension
buffer, not 7: the same Unity record) and cannot compile a store to a structured buffer.

## Variants
A variant of source (keywords K) with added keywords A needs, as Unity's own build has them for the extra keyword:
1. the keywords of A in `m_KeywordNames` (appended, with a 0 flag, when missing);
2. a new entry: the source's entry with the keyword list K + A (sorted) and the new DXBC;
3. in every tier that lists the source, in this pass and stage: a slot after it with the new entry, the source's slot's keyword
   indices plus those of A (ascending), the source's requirements and type (Unity's own SHADOWS_SCREEN programs have more
   requirement bits; the game ran with the source's), and the parameter entry for it;
4. the indices of A in the stage's `m_SerializedKeywordStateMask` (ascending), as Unity's own build has every keyword of the
   stage's pragmas (what Unity does without it: not tried). A stage that gets no variant needs no change: its mask lacks the
   keyword and it keeps its program for the others (the game ran so).

What a `SHADOWS_SCREEN` variant of a ForwardAdd `DIRECTIONAL` pixel program needs besides, checked in the game (variants.tsv of
the harness, PBR Standard, an extra directional light with shadows): nothing. The pass's `SHADOWSUPPORT` tag and a variant in the
vertex stage make no difference to the picture (the vertex stage's mask lacks the keyword, so it keeps its `DIRECTIONAL` program).
A pixel program that reads an interpolant only Unity's own `SHADOWS_SCREEN` vertex program writes
(`TRANSFER_VERTEX_TO_FRAGMENT`) needs the vertex variant; not tried.
