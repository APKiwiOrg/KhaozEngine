# Frozen pre-fold Fine GLSL

`TemporalDetailFrozenPrograms.Program` composes these independently of the renderer. The four roles retain their
eight role and precision pins from `ee9b7037c`.

| Role | Original source at `ee9b7037c` |
| --- | --- |
| Classify | `ShaderSources.TemporalDetailClassifyFragment`, both precision headers and `classify.glsl`. |
| Resolve | `ShaderSources.TemporalDetailResolveFragment`, both precision headers and `resolve.glsl`. |
| Update | `ShaderSources.TemporalDetailUpdateFrag`, the complete `update.glsl` at both precisions. |
| DepthStore | `ShaderSources.TemporalDepthStoreFrag`, the complete `depth-store.glsl` at both precisions. |

Classify and Resolve prepend `#version 450` and the selected original precision header. Update and DepthStore are
shared between precisions. Each fragment pairs with the [frozen fullscreen vertex](../taa-visibility-frozen/fullscreen.vert.glsl).
The Fine exact-cost tests compare the separate stores and present output under the existing backend rules.
