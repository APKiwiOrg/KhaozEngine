# Map edit seeds

The four `worlddata.MapRandomPart[0-3]Seeds` cases each build 20 small format 9
worlds from the public yard assets. Each seed fixes the authored rows, model variants,
edit sequence and input permutations. Each regular edit is followed by a
conversion, a check of links and boxes, a comparison of the old and new window
dependencies, and a byte comparison after shuffling the lists that C# sorts on
save.

The format 9 witness uses native scene acquisition to include resources brought
in by name. The format 10 witness follows the square, the things reaching it,
and the transitive targets named by those squares. For a seat or a dependent
floor it checks precise piece and reach rows. The effective geometry for those
lookups comes from reconstructing the format 10 pieces.

An old window change must change the format 10 witness. Extra invalidations
are counted alongside the checked links and authored rows. Regular windows
allow at most five percent named refusals. The final hand edit exercises an
expected refusal or a retained row without a live owner.

Regular format 9 windows allow `AcquisitionIncomplete` with a typed
`MaxPageReads` capacity refusal. An edit with a refused before or after
window still gets page checks. Its window comparison is counted separately.

A failure prints `KE_RANDOM_MAP_REPLAY=seed,edit,x,z`. Run the same CTest case
with that variable set. The replay applies the preceding edits and checks the
named result against its immediate predecessor. Edit zero is the initial map.

```bash
KE_RANDOM_MAP_REPLAY=0,0,0,-1 ctest --test-dir native/out/build/macos-arm64 -R '^worlddata.MapRandomPart0Seeds$' --output-on-failure
```

Set `KE_RANDOM_MAP_DUMP` to an existing scratch directory to save the format 9
documents for a managed open probe. Use an empty directory for each probe so
its counts cover that run. The test prints the first ten failing seeds and
the counts by edit, authored kind, link kind and refusal reason.
Each part prints the SHA-256 of its generated documents in seed and edit
order, including the deliberate final states, with a newline after each
document. Compare it across platforms before using results from the same seeds.

The directed ground strip covers [#2570](https://github.com/APKiwiOrg/KhaozEngine/issues/2570).
Twelve touching footprints in separate patches currently refuse at
`MaxRecordDepth`. The edit witness counts native patches brought in solely by
adjacency under `groundChain`. It compares the patches intersecting the
window or needed by an explicit name or seat.
Format 9 searches native ground one cell beyond the window, so removing the
adjacency filter must preserve digests from the neighbouring squares that this
search reaches.
