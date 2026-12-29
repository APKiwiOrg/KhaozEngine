# Ground navigation answers

The committed sets record the managed ground planner and its footprint rules for the native port.
`GroundCorpusTests.RecordedAnswersMatchToday` reads the cases and compares map inputs, answers and
the shipped set roster. Its map inputs come from the same fixtures as the other Movement tests.

Set `KHAOZ_GROUND_CORPUS_WRITE` to an output directory and select `GroundCorpusTests.RecordFixtures`
to regenerate the fixture sets. Compare a second run before replacing the files in `Sets`.
For a private bake, set `KHAOZ_GROUND_CORPUS_BAKE` to the bake file and
`KHAOZ_GROUND_CORPUS_REAL_WRITE` to an output directory, then select
`GroundCorpusTests.RecordRealMap`. It records the player profile, including melee reach queries. Both recorders have
`Category=Diagnostic`.

## KENC version 1

All fields are little endian and packed without padding. Counts and cell indices are signed
32-bit integers. A flag is one byte, either 0 or 1. `f32` and `f64` store IEEE 754 bits, including
signed zero. A vector is three `f32` values in X, Y, Z order. Arrays use the count shown in their
definition. Cells are in increasing Z order, then increasing X.

1. The header is ASCII `KENC`, version `i32`, and map block length `i64` in bytes.
2. The map block has the following fields in order.
   - Body radius, full height, support reach and step height (four `f64`), required and excluded
     area masks (two `u32`), headroom check flag, and diagonal walking multiplier (`f32`).
   - Capture width and height (two `i32`), minimum X and Z, maximum X and Z, cell size (five `f32`).
     Each column has a surface count followed by that many triples of height (`f32`),
     headroom (`f32`) and area mask (`u32`), ordered by height.
   - Layer count. Each layer has width and height (two `i32`), then cell size, origin X and Z,
     yaw, minimum and maximum Y, cell yaw cosine and sine (eight `f32`), box yaw cosine and sine
     (two `f64`), and two flags for stored surface heights and resting heights. Each cell has
     clearance (`u16`), a surface height if stored, a resting height if stored (each `f32`, NaN
     for missing), an accepted flag and a directed exit mask (`u8`). With no separate resting heights,
     use the surface heights. Exit bits from low to high are +X, -X, +Z, -Z, +X+Z, +X-Z, -X+Z, -X-Z.
   - Accepted link count. Each link has source and destination layer, X and Z (six `i32`), price
     (`f32`), terrain shell area mask (`u32`, zero on other links), kind (`u8`, stair 0, hop 1,
     drop 2), and terrain flag. Link order is significant.
3. The question count is followed by consecutive question and answer pairs.
   - A question starts with kind (`u8`, point footprint 0, segment footprint 1, walk segment 2,
     path 3), excluded area mask (`u32`), start vector and end or target vector.
   - A path question continues with goal kind (`u8`, point 0, capsule reach 1, box reach 2, point
     reach 3), reach range, target radius and target half-height (three `f32`), target box
     half-extents vector, target yaw (`f32`), anchor vector, horizontal extent (`f32`), yaw
     cosine and sine (two `f64`), expansion limit (`i32`), snap radius (`f32`), and flags
     for walk-only, straightening and two sliced runs. The query body dimensions are the map's.
   - A footprint or walk answer is one allowed flag. A path answer has status (`u8`, complete 0,
     partial 1, unreachable 2), raw route price (`f64`, zero for no route), expanded cells
     (`i32`), certificate flag (`i8`, 0 or 1), raw and final waypoint arrays, and a sliced run array.
     Expanded cells count newly closed cells, including the terminal goal. A waypoint array has a
     count followed by X and Z (two `f32`), layer (`i32`) and kind (`u8`, walk 0, hop 1, drop 2).
     The final array equals the raw array when straightening is disabled.
   - A sliced run array has a count. Each entry has the quota, the one-based ready call, and
     work kind count (each `i32`), then one total (`i64`) per work kind. The order is Layer,
     Snap, MemberBox, Member, CertificateLabel, CertificateProgress, Wrap, Seed, Pop,
     SearchProgress, Neighbor, Link, Parent, Reverse, Decode, Allocate, Copy, EndpointStart,
     FootprintRow, FootprintColumn, EndpointLayer, SegmentStart, CellCrossing, ValidateFeet,
     Candidate, SideOffsets, KeepAnchor, StraighteningAllocate, StraighteningCopy.
4. The last answer ends the file.

The recorder sums the raw route's widened float edge prices in order. It reads the synchronous
planner's expansion and certificate counters around each query and confirms the expansion count
against the sliced work, when available. The fixture quotas are 31 and 193. The private melee
reach queries with sliced work use 4,096 and 24,576 units. Area-excluding views and ordinary
point queries run synchronously. The aquatic set stores its baked swim layers and derived float
surfaces in the same map fields as every other profile.

The fixture reader compares input and answer bits exactly, including signed zero. Only body
support reach and layer and goal yaw sine and cosine inputs may differ by one representable
step. Recording replays every question at the adjacent lower and upper support reach values
and checks that the answers agree, including sliced work where requested.
