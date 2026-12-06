# Frozen temporal GLSL

These are the legacy compiler inputs behind the temporal visibility equivalence and resolve-level oracles.

| Input | Original source |
| --- | --- |
| `fullscreen.vert.glsl` | `ShaderSources.FullscreenVert` in `Internal/ShaderSources.Post.cs`, captured at `591577cfe` for D and pre-fold Fine. |
| `prepare.frag.glsl`, `depth-store.frag.glsl` | `TemporalPrepareFrag` and `TemporalDepthStoreFrag`, after `TemporalVisibilityFrozenD.ToShippedD`. Both hash to the program pins from `583a3ae7b`. |
| `resolve.frag.glsl`, `accumulate.frag.glsl`, and both precision headers | `TemporalResolve{,Half}Frag` and `TemporalAccumulate{,Half}Frag`, after the shipped-D rewrite at `591577cfe`. The display-sized accumulator adds the original `TemporalAtDisplaySize` define. All six compositions hash to the corresponding D program pins. |
| `lock-release-precise.glsl` | D's precise helper in `Internal/ShaderSources.TemporalAccumulate.cs` at `583a3ae7b`, pinned in `TemporalVisibilityFrozenD`. |
| `lock-release-ordered.glsl` | `TemporalLockReleaseGlsl` in `Internal/ShaderSources.TemporalLockRelease.cs`, introduced by `485c030a4`. This one substitution produces D-prime. |
| Both clip splices | `TemporalVisibilityFrozenDLaterChanges.WithPrecisionFloor` applied to the two D locks at `591577cfe`. These compose the A/B precision-floor controls. |
| `decision.frag.glsl` | `TemporalVisibilityEquivalenceProbe.DSource` at `591577cfe`, including its case inputs, the temporal common and tuning constants, the frozen D visibility loop and its two output planes. |
| `decision-fxc.frag.glsl` | `D3D11FxcValidationTests.DHelperProgram`, the source pinned beside the historical `DecisionHelper.d.dxbc.gz` listing. |
| Five `*-metal-proxy.glsl.gz` inputs | The old full and half split accumulators at both sizes and the standalone decision, with the historical Metal current-load block. Their unmodified GLSL inputs match the corresponding historical shipped FXC source pins. They preserve the proxy source inputs for the recorded historical measurement. |

The declarations, whitespace and order belong to the original compiler inputs. The freeze preserves the resource binding shapes and LF UTF-8 bytes. The test loader assembles the original variants from fixture files.

Pre-fold Fine's four roles are composed by `TemporalDetailFrozenPrograms.Program` from the existing six assets in
[`taa-fine-frozen`](../taa-fine-frozen/README.md). The shared vertex above completes each pair. D3D11's [historical
visibility listings](../taa-visibility-dxbc/) retain the source hash associated with each of their original captures.

`temporal-oracles.json.gz` holds the v2 graphics payloads captured from these closures and pre-fold
Fine through Shaderc and SPIRV-Cross. It uses the Metal current-load policy for pre-fold Fine's
Metal payloads and the original full precision on Vulkan and Direct3D 11. The Fine half-precision
variant remains distinct. D and D-prime share the prepare and depth store. Their resolve and both
accumulate roles keep separate precise and ordered lock helpers.

The companion `temporal-oracles.provenance.json` pins the original compiler, native binaries,
options, decompressed bundle bytes and composed GLSL inputs. The captures are immutable evidence.
The test loader verifies the decompressed v2 payload against the pin, then carries its graphics
records verbatim in a v3 envelope for the production reader. The fixture tests compare every loaded
key, binding and stage payload with the archive. Device tests compare draws made with the archived programs against the active programs on the same backend
and identify the pipeline submitted for each role. Hosted run 47085417480 qualified the archive against the original live GLSL path.
