# Certified sweep numerical domain

The certified sweep checks the stored coordinate limit of 1,000,000 m against the selected Jolt
leaves in the current physics frame. An out-of-domain selected leaf refuses even when it lies
outside the sweep aperture. Mobility and static exclusions apply to the domain check, so an
excluded leaf does not prevent a complete query. This permits a restricted movement view to
certify against its actual geometry. Logical world positions can be much larger through local
frames. The general-query radius, half-length, path and work caps are independent.
[Certified sweep proof](CERTIFIED-GENERAL-SWEEPS-2026-10-18.md)

[Domain regression tests](../../KhaozEngine.Game.Tests/Physics/CertifiedCapsuleSweepTests.Domain.cs)
check the inclusive stored-coordinate boundary, the next representable float and exclusion of an
out-of-domain leaf. The [original guard evidence](../verification/2026-10-08-certified-sweep-domain.json)
records 48 focused cases for the October 2026 guard on the preceding backend. Its original
32 integration cases passed at `beee76e50`. These runs covered that backend's whole-tree domain.
