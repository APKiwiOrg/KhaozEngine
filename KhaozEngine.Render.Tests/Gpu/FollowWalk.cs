using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Whether a walk's trail near the edge or past the reach is over its bound.</summary>
internal delegate bool FollowBoundTest(CrossingTrail near, CrossingTrail past);

/// <summary>One follow walk and the pictures its trail is measured from, each on a new device without shared scenes.</summary>
internal sealed class FollowWalk(TemporalSharedScenes? scenes, TemporalHistoryDetail detail, int last,
    Action<Scene3D> setup, Action<Scene3D, int> background, Action<Scene3D, int> draw, RendererKind? renderer = null)
{
    /// <summary>Draws frame <paramref name="n"/> of the walk with the followed box.</summary>
    internal void Draw(Scene3D scene, int n) => draw(scene, n);

    internal TemporalFixture CreateScene(IGpuDevice? device) => new(TemporalFollowCameraRuns.W,
        TemporalFollowCameraRuns.H, setup, device, renderer: renderer);

    /// <summary>The last frame of the walk with the followed box.</summary>
    internal byte[] Box(int phase, Action<TemporalFixture>? read = null) => Picture(draw, phase, 0, read);

    /// <summary>The last frame without the box, on the same camera path.</summary>
    internal byte[] Bare(int phase) => Picture(background, phase, 0);

    /// <summary>The bare picture without history from before the frame that uncovered a pixel this old.</summary>
    internal byte[] Floor(int age, int phase) => Picture(background, phase, last - age + 1);

    /// <summary>The trail in both regions. With <paramref name="over"/>, a walk within its bound skips floors that change no count.</summary>
    internal (CrossingTrail Near, CrossingTrail Past) Measure(byte[] bare, int phase,
        Func<byte[][], (CrossingTrail Near, CrossingTrail Past)> measure, FollowBoundTest? over)
    {
        var floors = new byte[TemporalGhostingRuns.TrailFrames][];
        Array.Fill(floors, bare);
        if (over is not null)
        {
            // A floor only lowers the excess, so an age with no pixel over the tolerance has none whatever its floor.
            var raw = measure(floors);
            Fill(age => raw.Near.Age(age).Over > 0 || raw.Past.Age(age).Over > 0);
            var trail = measure(floors);
            if (!over(trail.Near, trail.Past)) return trail;
        }
        Fill(_ => true);
        return measure(floors);

        void Fill(Func<int, bool> wanted)
        {
            for (int age = TemporalGhostingRuns.FirstAge; age < floors.Length; age++)
                if (ReferenceEquals(floors[age], bare) && wanted(age)) floors[age] = Floor(age, phase);
        }
    }

    byte[] Picture(Action<Scene3D, int> frame, int phase, int first, Action<TemporalFixture>? read = null)
    {
        TemporalFixture? own = scenes is null ? CreateScene(null) : null;
        try
        {
            TemporalFixture fx = own ?? scenes!.Start(this);
            fx.SkipPhases(phase);
            fx.SkipFrames(first);
            fx.Frames(last - first, frame);
            byte[] picture = fx.Frame(frame);
            Assert.Equal(detail, fx.Scene.TemporalHistoryDetailInEffect);
            // A new scene counts its first frame as 1.
            Assert.Equal(TemporalJitter.Phase(phase + last + 1L, fx.JitterPeriod), fx.Scene.LastTemporalDiagnostics.JitterPhase);
            read?.Invoke(fx);
            return picture;
        }
        catch
        {
            scenes?.Drop();
            throw;
        }
        finally
        {
            own?.Dispose();
        }
    }
}
