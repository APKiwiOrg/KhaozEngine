# Map edit seeds

The eight `worlddata.MapRandomPart[0-7]Seeds` cases each build 10 small format 9
worlds from the public yard assets. Part 0 has the seeds 0 to 9, part 1 those from
10 to 19, and so on, because the planned edits follow the number of a seed modulo 8.
Each seed fixes the authored rows, model variants,
edit sequence and input permutations. Each regular edit is followed by a
conversion, a check of links and boxes, a comparison of the old and new window
dependencies, and a byte comparison after shuffling the lists that C# sorts on
save. The last state and the last change before scheduled removals also
use the converter's full check of the authored rows and lookup pages.
Seeds without a scheduled removal use the penultimate and last states.

The format 9 witness uses native scene acquisition to include resources brought
in by name. The format 10 witness follows the square, the things reaching it,
and the transitive targets named by those squares. It reads the semantic
digests in the region and model pages. Seats and dependent floors follow
specific owner squares using geometry reconstructed from the format 10 pieces.

An old window change must change the format 10 witness. An authored shape
change must update the incoming thing digest, and a change to a non-light
thing must update its receiving square's reach digest. A changing reach digest
must have a corresponding change in shape or incoming membership. Extra
incoming invalidations are counted. The edit table also states which
individual square digests must change for the authored edit, which stay
equal in the same home, and which change when a row enters or leaves a
square. The required digest is checked in the row's old and new homes
even when no format 9 window changes. An unchanged authored document
does not trigger an invalidation check. The final hand edit checks the
expected result in both formats.

Two more cases edit eight worlds each in the same way:

- `worlddata.MapRandomFarSeeds`: the outdoor room stands in a patch a kilometre
  away from the ground that names it. Beside it stands a chain on another surface,
  or a wall whose two chains stand in two other patches.
- `worlddata.MapRandomFullSeeds`: every square has a patch of ground with cells of
  1 m, and beside it a strip of a second floor. Each patch has an outline of the
  outdoor room. A format 9 window on such ground needs more than the 32 page reads
  of the default, so these windows may make 128
  ([#2573](https://github.com/APKiwiOrg/KhaozEngine/issues/2573)).

Every regular window has to open, and a refused one fails its seed. The edit
table identifies the old and new subjects of each operation. A required edit
must change a window, and each required kind must do so in the part that
exercises it. A resting-row damage case needs a format 9 window that opens.

A failure prints `KE_RANDOM_MAP_REPLAY=seed,edit,x,z`. Run the same CTest case
with that variable set. The replay applies the preceding edits and checks the
named result against its immediate predecessor. Edit zero is the initial map.
CI rejects the replay variable.

```bash
KE_RANDOM_MAP_REPLAY=0,0,0,-1 ctest --test-dir native/out/build/macos-arm64 -R '^worlddata.MapRandomPart0Seeds$' --output-on-failure
```

Set `KE_RANDOM_MAP_DUMP` to an existing scratch directory to save the format 9
documents for a managed open probe. Use an empty directory for each probe so
its counts cover that run. The test prints the first ten failing seeds and
the counts by edit, authored kind, link kind and refusal reason.
Each part checks the SHA-256 of its generated documents in seed and edit
order, including the deliberate final states, with a newline after each
document.

The directed ground strip has twelve touching footprints in separate patches.
A window stops at the neighbours of the patches that it meets, as
[#2570](https://github.com/APKiwiOrg/KhaozEngine/issues/2570) asks for. The edit
witness counts native patches brought in solely by adjacency under
`groundChain`. It compares the patches intersecting the window or needed by an
explicit name or seat. Format 9 searches native ground one cell beyond the
window, so these patches are not part of what a window has to answer for.

The witness of a window has a roof group only when a link or a building of one
of its rooms brings it in, as in a folder map. A directed case removes a group
that nobody names: the witness stays, and the window of format 9 changes.

The scheduled edits move and lift an authored floor, reshape ground beside
a square edge and corner, and move, raise and reshape water. They also move
plant owners, alter masks and clearance, edit roof links and cross-square
lights, and add, change or remove placements, buildings and child overrides.
The transformed pool crosses a square edge. Half the placement and building
seeds put the stool or annex at an edge, where the neighbouring square's
incoming and reach digests cover the edits.
The foliage witness uses the owners and the read area of the format 9 foliage
planner. It compares them with format 10 settings, the plant digests in squares
the chunks read with their halo, the home digests and rows of incoming plants,
and the solid digests of the placement owners' homes. Any edit in the plant
seeds can change this witness. A pure plant edit leaves the incoming thing
and reach digests equal. Directed cases check a distant mask support, a mask
read by three neighbouring windows, and an owner moving within its own square.
A separate fixed case feathers one cell.
It requires a change in the format 9 window and the home square's paint
digest, and equality of ground and solid. The 80-seed corpus has no
paint-only edit.

Separate extent cases check a name index with more than 2,048 names and a
place in the last addressable square.

### What the maps do not make

- Edits to storeys, areas, spawns or player spawns
- Disc or ring water shapes
- Openings or seams
- Ground or reach at the edge of the address range
