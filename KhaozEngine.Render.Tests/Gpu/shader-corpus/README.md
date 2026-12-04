# The shipped shader corpus

The two historical captures cover the same 320 artefacts from the same shader sources through two
different toolchains in separate processes.

- `corpus.veldrid-spirv.txt` is the **outgoing** toolchain: `Veldrid.SPIRV` 1.0.15, taken at commit
  `5d839de4` while it was still referenced.
- `corpus.khaoz-shaders-migration.txt` is the **incoming** toolchain: `Silk.NET.Shaderc` + `Silk.NET.SPIRV.Cross` 2.23.0.

`corpus.txt` retains the archived temporal GLSL and the raw compute corpus. Historical SPIRV-Cross
MSL pins still use the archived pulled graphics GLSL pairs. Slang payloads use the
[bundle hash tables](../shader-bundle-hashes) by assembly and family. Render3D's ground table covers
splat, plain tile, relief and hex relief. Its foliage table covers ordinary and prepared colour with reduced
opaque and motion variants, both cascade caster pairs and the prepared point caster. The Windows opaque
foliage listings and archived GLSL captures live with the
[foliage DXBC fixtures](../../Fixtures/foliage-opaque-dxbc/). Its outline table covers silhouette hulls and
rigid and skinned target outlines. Its temporal table covers the checked and certified Display passes,
Fine history, the depth and visibility stores, debug and count probes, and sharpening. The current
[captured FXC listings](../../Fixtures/taa-visibility-dxbc-active/), archived
[visibility input](../../Fixtures/taa-visibility-frozen/) and [pre-fold Fine input](../../Fixtures/taa-fine-frozen/)
keep their own source and listing hashes.
Its water table covers the surface and caustic draws. [Bundle hashes](../../../docs/SHADERS.md#bundle-hashes)
describes the checks and update procedure.

The Render3D coverage table pins 24 pulled graphics keys and all five precise carry kernels. The test
bundle's `compute-precision` child pairs default and precise variants from one source. Its
`coverageCarryProbe` child exercises the carry arithmetic using the same shared modules as the
production kernels. The `coverageProjectionProbe` child supplies readback fragments for the shipped
cascade and motion vertices.

The comparison had to happen this way. Section 2.3 result 4 of
`docs/design/VELDRID-REMOVAL-DESIGN-2026-08-22.md` measured that the two libraries corrupt each other
when both are loaded into one process: both statically link glslang and SPIRV-Tools, the second one
loaded interposes on the first, and the incumbent then reads shuffle operands out of executable
memory or aborts. So the obvious instrument, a test asserting new equals old, is poisoned by its own
existence. Two processes and a diff is what is left.

## Regenerating

Regenerate `corpus.txt` after changing the GLSL corpus inputs.

```bash
KE_WRITE_SHADER_CORPUS=1 dotnet test KhaozEngine.Render.Tests --filter ShaderCorpus
```

Add `KE_SHADER_CORPUS_DUMP=<dir>` to also drop all emitted artefacts as files under that
directory. That is what makes a toolchain comparison readable at all: the tables carry hashes, and a
moved hash cannot tell a one-word header change apart from a permuted binding. The dump is not
committed.

The archived GLSL corpus reproduces the former Metal current-load policy before MSL emission.
Its SPIR-V and HLSL rows retain the gathered program. The active temporal stages come from the
[target-specific Slang build](../../../docs/SHADERS.md#temporal-resolve).

`corpus.veldrid-spirv.txt` **cannot be regenerated.** The toolchain that produced it is not
referenced anywhere in the tree any more. To retake it, check out `5d839de4` into a throwaway
worktree and run the command above there. `ShaderCorpusTests` fails if the file goes missing.

## What the row-8 comparison found

Counts, per target, of rows whose hash is unchanged across the swap:

| rows | identical | differing | what moved |
|---|---|---|---|
| 78 SPIR-V | 0 | 78 | the generator word on all 78, code generation on 36 |
| 78 MSL | 36 | 42 | SPIRV-Cross version, in the fragment text |
| 78 HLSL | 42 | 36 | the multiply-add contraction, wherever the SPIR-V moved |
| 86 layout | 0 | 86 | reflected names only. Every shape is unchanged |

**SPIR-V.** Every module's header word 2, the generator magic, moved from `0x000d000a` to
`0x000d000b`. Generator 13 is *Google Shaderc over Glslang* on both sides, so the outgoing toolchain
was the same generator one version older, and that single word is enough to move all 78 hashes.
42 of the 78 modules are byte-identical apart from it. Magic, the SPIR-V version word
(`0x00010000`, SPIR-V 1.0) and the schema word are identical on all 78, which is the direct evidence
that the pinned target environment and SPIR-V version match what the incumbent compiled for.
The other 36 modules also changed code: the newer glslang contracts multiply-add chains, so
`OpFMul` / `OpFAdd` / `OpFSub` counts fall and `OpExtInst` counts rise (`GroundDecal.fragment` alone
moves 183 `OpFMul` to 156 and 207 `OpExtInst` to 241). Total emission across the whole set grew 368
bytes, 0.09 %.

That is a compiler version difference and **not** an optimisation level difference. Optimisation is
pinned explicitly at `OptimizationLevel.Performance` on `SpirvFrontEndPin`, which is the level
section 2.3 result 3 measured the incumbent to have been using all along. Two different levels cannot
leave 42 of 78 modules byte-identical apart from one header word.

**MSL.** 36 of 78 unchanged, and the split is by stage rather than by program: vertex text carries
over byte-identical while fragment text moves a few bytes either way (`Beam.fragment` MSL 1523 to
1493 characters). A SPIRV-Cross version difference in how it emits the fragment body.

**HLSL.** 42 of 78 unchanged, and the 36 that moved are exactly the 36 modules whose SPIR-V code
generation moved: the newer glslang contracts multiply-add chains, so `(a * 2.0f) - 1.0f` emits as
`mad(a, 2.0f, -1.0f)`. Nothing else differs.

The first take of this table read 36 unchanged and 42 moved, and the extra six were a defect rather
than a version difference. SPIRV-Cross names a resource's register with the module's raw `Binding`
decoration, so `Water`'s uniform block at `binding = 6` emitted as `register(b6)` and its samplers as
`s1`, `s3`, `s5`. The outgoing toolchain re-numbered every resource into a per-file counter first
(`b0`, and `s0`, `s1`, `s2`), which is what `D3D11RegisterScheme` binds against, so the swap left the
CPU side binding a texture at `t0` that the shader reads at `t1`. Every shader still compiled and the
Windows leg went black: 165 pixel assertions, no compile error. `HlslRegisterRemap` installs the
per-file numbering explicitly, and `D3D11HlslRegisterAgreementTests` now compares the registers the
emitted text names against the ones the register scheme assigns, over every shipped program.

**Layout.** All 86 hashes moved and not one shape did.
`ShaderCorpusTests.TheLayoutsReflectedByBothToolchains_HaveTheSameShapeOnceNamesAreStripped` asserts
that continuously rather than leaving it as a claim in this file. The whole difference is the
reflected name: the outgoing toolchain reported SPIRV-Cross's *fallback* name for the 450 of 624
elements the module does not name, which is the literal SPIR-V id rendered as `_25`, and the incoming
one reports an empty name. Those ids are not stable across a compiler version, and this swap moved
the id bound on 29 of the 78 modules, so reproducing them would reproduce noise. Nothing binds on
them: the engine joins by id, the name-join spike is deleted, and #586 measured that no join on names
is possible.

The pixel truth is the golden suite, not this table.
