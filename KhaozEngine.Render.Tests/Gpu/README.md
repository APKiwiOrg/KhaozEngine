# Renderer assertion helpers

These helpers belong to the test assembly and can be checked headlessly.

`GoldenCompare.CompareOrUpdate` returns null on a successful compare or bake. A failed check returns
`GoldenComparisonFailure`, with `Reason` and the evidence paths it wrote (`GotPath`, `WantPath`, `DiffPath`)
or the caller's `BakeRefusal` payload. `ImageRegressed` reports a comparison over tolerance, `MissingGolden`
reports an absent backend reference, and `BakeRefused` stops a bake before writing anything.
`GoldenCompare.AssertOrUpdate` uses the same result and throws the existing xUnit `FailException` through
`GoldenComparisonFailure.Throw`. Messages and evidence filenames keep their existing format.

`MotionExpectation` throws `MotionExpectationException`, an xUnit assertion failure. Its `Reason` distinguishes
`NoDrawnPixels`, `OutsideTolerance`, `InvalidCoveredMotion` and `NoAdmittedPixels`. `Pixel` names the offending
location, and is absent for an empty scan. `Count` records how many pixels were checked. Tolerance failures
also carry the complete `Scan`, and failed coverage checks carry the raw `Stored` motion.

## Temporal fixture

`TemporalFixture.Frame` fails when the device was lost, whichever frame since the last read lost it. A lost device drops its
work without an exception and a readback still succeeds, so without the check a test could pass on pictures nobody drew.

## Shared scenes of the follow walks

`TemporalFollowRuns` is the class fixture of `TemporalFollowPhaseGpuTests` and `TemporalFollowCameraGpuTests`. Each class gets
its own. It owns one `TemporalSharedScenes`, which holds one device for the class and the scene of the walk that is drawn now. A
`FollowWalk` is one walk at one preset and history mode, and the shared scene is kept as long as the same `FollowWalk` asks for
it. The lines and stop runs take only the device and create their own scenes. A run class created without shared scenes gives
every picture its own device and scene.

- `TemporalFixture.Restart` drops the history with a camera cut and skips frames until the jitter sequence starts again.
  Water, shadow maps and a screen transition keep state across a cut, so a scene that draws one of them needs a new fixture.
- `TemporalFixture.WaitsForUnreadFrames` is on by default. The shared scenes turn it off on Metal, where only a frame that is
  read waits. Every frame still ends with `Present`. Other backends keep the wait for every frame.
- Every picture ends with a read frame, which waits for all earlier frames. A failed picture closes the shared scene and
  device, so the next walk starts on new ones.
- `FollowWalk.Measure` draws every cold floor by default. With a test of the walk's bounds it draws only the floors that can
  change a count, and all of them when the walk is over a bound. The excess, the region size, the reach and the oldest age are
  exact either way. The floor's own numbers and the worst excess are exact only with every floor, so a caller that prints them
  passes no test.
