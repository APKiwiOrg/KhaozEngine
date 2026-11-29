# Frozen cloth reference

The packet in [the Jolt tests](../../../KhaozEngine.Physics.Jolt.Tests/Fixtures/Cloth/reference.json)
freezes the public synthetic hanging panel over flat and raised underlayers. Positions are in
metres, with +Y up. The inputs include the original oriented proxy, detailed lining, outer and
rim triangles, the fitted and intrinsic registrations, pinned source samples, material parameters
and the generated garment GLB, sidecar and definition.

The input clock starts with a neutral hold. It then drives the original breathing clip, withdraws
the lip and leaves four seconds for the hem to return to plumb. Each case provides 120 Hz pose
inputs and opening and closing poses for the shared direct and mixed-batch display schedule. The
mixed batch also contains one held wearer. Observation starts at 8 seconds. The flat schedule
adds both `Math.BitDecrement` probes at the geometric re-entry deadlines.

## Export

Run from the spike checkout using a repository that contains all three pinned commits. The script
uses exact Git objects, verifies the oracle blob identities and writes the SHA-256 source receipt
into `reference.json`. A temporary Release test shim runs the direct solver at
`measuredReferenceCommit` and the sparse solver at `managedOracleCommit`. It reads each solver's
actual displayed surface and checks direct and mixed-batch equivalence in each build. Its archives
and build output are removed on exit. The parked commit supplies source provenance.

```sh
sh tools/JoltSpike/cloth/export-reference.sh "$PWD" /tmp/khaozengine-m3-jolt-spike/reference
```

The two output files can be compared to the checked pair. The exporter needs .NET 10, Python 3,
Git and `build-slot`. Trace bytes may vary between runtimes. The historical manifest trace hashes
identify prior observations. The exported trace hashes identify the captured frames in this packet.

`portable-inputs.bin` starts with `KECLTH01`, followed by flat and raised records. Each record
contains a length-prefixed input section and two length-prefixed gzip sections, direct then sparse.
Lengths and indices are little-endian 32-bit integers. The pose clock uses binary64 and geometry
uses binary32. Each trace stores the frame headers followed by four byte planes for the
lossless temporal deltas of the vertex position bit patterns. `ClothFixturePacket.Read`
verifies the packet, input, asset and decoded trace digests before making either case available.

## Grade a displayed surface

Supply one `ClothFrame` per measured sample in order, in the original material vertex order.
`ClothReferenceMeasurements.Score` checks the physical bounds from `reference.json`, using the
posed supports and the candidate's displayed points. It independently computes the geometric
re-entry clock, lining gap, principal strain, seam and hem probes, both capsule sweeps, and static
contact for the lining, outer skin and rim. The stored trace hashes establish provenance. The
physical bounds govern the result.

This packet covers the two original drape windows. Its source receipt identifies the separate
handoff, lower-segment, hull and fold regressions. Their detailed phases, outfit changes, rebases
and cost windows require separate observations.

## Single-cape cost smoke

The cost mode runs the pinned `ClothPreparationCostDiagnostics` in the detached archive at
`measuredReferenceCommit`. The original headless host poses the raised cape, calls
`HangingPanelDrawRig.PrepareForCost` and validates the two real draw descriptors and borrowed
detail for both cadences. In the fallback control it validates the same two descriptors with no
detailed surface. The output `reference-cost-smoke.json` contains no timing samples.

```sh
sh tools/JoltSpike/cloth/export-reference.sh "$PWD" /tmp/khaozengine-m3-jolt-spike/reference-cost --cost-smoke
```

## Detached fallback host

`export-reference.sh <repo> <output-dir> --fallback-host` builds the pinned renderer fixture in
an archive with fake GPU resources. The cost tool loads that host from
`KE_JOLT_FALLBACK_HOST` in an isolated assembly context. It uses the host's bound outfit,
contact-fitted rest, material reconstruction and actual CPU draw descriptor writes. The
generated probe adds only observation scopes to the copied renderer and attachment sources.
The cost tool and all product projects keep their existing compile dependencies.

The mixed owner and matching fallback wearer use the frozen two-support hanging outfit.
Other equipped wearers use the archived layered tails and plates in the same bound outfit.
The stationary handoff carries the paired proxy nodes and detailed vertices returned by the
pinned reference. The candidate applies its own unchanged final gates. A reference refusal
keeps the previous candidate publication without submitting an uncertified endpoint.
