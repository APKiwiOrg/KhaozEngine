# Swimming contact backend evidence

This is generic implementation evidence for the [swim environment facade](SWIM-ENVIRONMENT-FACADE-F3-2026-10-06.md).
It does not amend accepted F3 or open native G1b.

## Historical Bepu validation state

The initial 16-case RED run compiled and exited 1. Every case failed because the optional
`IPhysicsCapsuleContacts` capability was absent. The unsupported-mask case consequently failed
its expected `NotSupportedException` assertion with the missing-capability assertion instead.
That RED is not evidence of working refusal behavior. The direct-API GREEN must independently
prove supported contact queries and nonzero-mask refusal.

First GREEN compiled and exited 1 with 21 passed and 1 failed out of 22. Unsupported-mask refusal
passed independently. The flat mesh seam case returned a complete empty set at 0.001 m positive
separation, violating completeness. Named regressions were not run, and the slot was released.

Pinned `ConvexCompoundOverlapFinder.FindLocalOverlaps` selects mesh and compound children from
convex bounds expanded by velocity over `dt`, not by `SpeculativeMargin`. The short
`CollisionBatcher.AddDirectly` overload supplies zero velocities and zero maximum expansion,
and this query uses zero `dt`. The capsule's bottom is above the flat mesh, so the mesh child is
omitted before a triangle contact can be generated. Parent broad-phase expansion alone does
not fix that inner selection.

The correction enumerates mesh triangles and compound convex children using explicitly
margin-expanded capsule bounds, then submits each convex pair directly to the same Bepu
narrow phase. The mesh still uses Bepu seam smoothing. This is physics geometry selection,
not a native water/terrain sampler. The original seam assertion remains intact and an additional
positive-separation compound-child case covers the same defect for compounds.

The corrected Release run exited 0 with 23 passed, no failures and no skips. This includes the
unchanged mesh seam assertion, the positive-margin compound case, both thin-wall insertion orders,
analytic box/capsule/hull separation, vertical coordinates at +/-640 m, destination refusal,
precision refusal, dense-mesh refusal and unsupported-mask refusal.

The affected Release regression run used `--no-build` and exited 0 with 46 passed, no failures and
no skips. It covered PhysicsQueryLeaseTests, PhysicsQueryViewLifecycleTests,
PenetrationAllocationTests, ConvexHullAlignmentTests and TerrainMeshCollisionTests.

Logs are `/tmp/swim-contacts-green.log` (first 21/1), `/tmp/swim-contacts-green2.log` (23/0), and
`/tmp/swim-contacts-regressions.log` (46/0). Each command ran serially through the shared slot
under its explicit coordinator grant. The slot was released after each granted window.
This is focused Task 2 evidence, not whole-branch verification or native G1b acceptance.

## Current contact contract

The Jolt adapter enumerates selected represented leaves within the separation margin and stages
the output until it has a complete set of contacts and enough caller capacity. Coplanar interior
seams require a perpendicular witness. A convex witness must prove the side of its contact
plane. Uncertain signs use exact represented operands where possible. If the proof fails, the
whole receipt is incomplete and the caller's span stays untouched.

A nonzero layer mask is a typed capability refusal. Movement must treat an incomplete result as
unresolved and withhold movement commit or any inferred medium or reachability result. MapDoc
producer qualification still requires actual installed solids and scope and seam proofs.
[Jolt contact evidence](../../KhaozEngine.Physics.Jolt/README.md)

## Historical Bepu source evidence

The recorded validation used BepuPhysics 2.4.0.

- [CollisionBatcher](https://github.com/bepu/bepuphysics2/blob/v2.4.0/BepuPhysics/CollisionDetection/CollisionBatcher.cs), child callbacks before continuation reduction.
- [ConvexCompoundOverlapFinder](https://github.com/bepu/bepuphysics2/blob/v2.4.0/BepuPhysics/CollisionDetection/CollisionTasks/ConvexCompoundOverlapFinder.cs), velocity-expanded child bounds without speculative-margin expansion.
- [NonconvexReduction](https://github.com/bepu/bepuphysics2/blob/v2.4.0/BepuPhysics/CollisionDetection/NonconvexReduction.cs), bounded parent contact selection.
- [MeshReduction](https://github.com/bepu/bepuphysics2/blob/v2.4.0/BepuPhysics/CollisionDetection/MeshReduction.cs), the 1024 early return and normal correction without depth recomputation.
