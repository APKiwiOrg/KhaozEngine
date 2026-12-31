using System;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class TemporalFollowPhaseGpuTests
    {
        /// <summary>Every picture a trail is measured from is the same on a restarted scene as on a new one. The scene
        /// is used before each picture by the moving box from two other start phases.</summary>
        [GpuTheory]
        [TemporalHistoryModeData(false)]
        [TemporalHistoryModeData(true)]
        public void A_restarted_scene_draws_the_pictures_of_a_new_one(bool inPerspective, TemporalHistoryDetail detail)
        {
            _detail = detail;
            FollowWalk restarted = inPerspective ? Perspective.PicturesOf(P, 2f, B, T) : Ortho.PicturesOf(P, 1f);
            FollowWalk renewed = inPerspective ? new TemporalPerspectiveFollowRuns().For(detail).PicturesOf(P, 2f, B, T)
                : new TemporalFollowCameraRuns().For(detail).PicturesOf(P, 1f);

            Compare("bare", w => w.Bare(0));
            for (int age = TemporalGhostingRuns.FirstAge; age < TemporalGhostingRuns.TrailFrames; age++)
            {
                int k = age;
                Compare($"floor {k}", w => w.Floor(k, 0));
            }
            Compare("box", w =>
            {
                float[] state = [];
                byte[] box = w.Box(0, inPerspective ? fx => state = TemporalPerspectiveFollowRuns.StoredState(fx) : null);
                return [.. box, .. MemoryMarshal.AsBytes(state.AsSpan())];
            });

            void Compare(string picture, Func<FollowWalk, byte[]> render)
            {
                const int frames = 7;
                int whole = PhaseCount(P) - frames;
                byte[] expected = render(renewed);
                foreach (int start in new[] { whole, whole / 2 })
                {
                    Use(start, frames);
                    Assert.True(expected.AsSpan().SequenceEqual(render(restarted)),
                        $"{picture}: the scene restarted after start phase {start} differs from a new one");
                }
            }

            // An odd number of frames leaves the two history pictures the other way round. The first use ends a whole
            // jitter sequence, so the restart skips no frame. The second ends inside one, so the restart has to.
            void Use(int start, int frames)
            {
                TemporalFixture used = runs.Scenes.Start(restarted);
                used.SkipPhases(start);
                used.Frames(frames, (s, n) => restarted.Draw(s, n + TemporalFollowCameraRuns.StillFrames));
                Assert.True(used.Scene.LastTemporalDiagnostics.HistoryValid);
            }
        }
    }
}
