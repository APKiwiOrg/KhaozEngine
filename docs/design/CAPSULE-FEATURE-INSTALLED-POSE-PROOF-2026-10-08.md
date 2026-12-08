# Capsule feature installed-pose proof

The [feature contract](CAPSULE-FEATURE-CORRESPONDENCE.md) supplies the query domain and
publication ceilings. The [arithmetic](CAPSULE-FEATURE-NUMERICAL-PROOF-2026-10-07.md),
[polyhedron](CAPSULE-FEATURE-POLYHEDRA-PROOF-2026-10-07.md) and
[mesh](CAPSULE-FEATURE-MESH-PROOF-2026-10-07.md) records describe the component proofs.

## Installed authority and represented placement

Jolt stages proof evidence from native leaf records under the world writer interval. Each leaf
binds its installed body and child address to represented geometry and an admitted placement.
Placement encloses the displacement from exact authored rotations to the represented pose and
native collision transform. The 1 mm installation audit applies to primitives, including composed
leaves and cylinder recentering. A packed mesh keeps authored face addresses and a separate drift
bound. Rebasing translates the installed bounds and publishes a new geometry generation.

Feature, sweep and support queries authenticate the publication under the current read lease.
They evaluate the represented geometry with bounded arithmetic. Analytic source geometry can
be compared to the represented proof only through the audited drift allowance. If an interval
cannot certify the witness or its incidence, the query refuses atomically.

[Evidence and certification](../PHYSICS-PIPELINE.md#evidence-and-certification)

## Numerical limits and verification

A local-vertex bound is a range check. It does not establish the precision of a witness.
The 2048 m admitted local range and coefficients below 2 bound point, edge and cross-normal
components by `6L+2048`, `12L` and `288L^2` before outward rounding. The polynomial terms
stay finite in binary64 at `L=2048`.
[Arithmetic range argument](CAPSULE-FEATURE-NUMERICAL-PROOF-2026-10-07.md#local-vertex-range-admission)

The proof still requires complete topology, a decided witness and finite position, separation
and normal enclosures under the feature query caps. Finite arithmetic alone cannot resolve an
ambiguous contact or certify a publication bound.

The [October 2026 verification](../verification/2026-10-08-installed-pose-green.json) records
124 focused Game.Tests cases, including 20 pose cases, and 39 Movement.Tests cases on the
original installed-pose implementation. Those tests distinguished the ideal quaternion
polynomial, represented matrix and rounded evaluation in the original proof.
