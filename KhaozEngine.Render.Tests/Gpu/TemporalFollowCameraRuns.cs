using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// A keyed box the camera follows across the textured wall, as a third-person camera follows a walking avatar. The
    /// box is textured as the ridged box of <see cref="TemporalNarrowCrossingRuns"/>, so its pixels take ridges and
    /// locks. It stands still for <see cref="StillFrames"/> frames, or the hold a run is given, then walks right for
    /// <see cref="WalkFrames"/> frames while the camera keeps it at the same place on screen, so the box is still on
    /// screen and the wall pans left under it. The last frame (<see cref="Last"/> at the default hold) is measured as
    /// the crossings measure their trails: each wall pixel the box uncovered at its trailing edge, by its
    /// largest channel difference from the bare wall on the same camera path, in excess of a floor that starts that
    /// bare wall with no history on the frame the box uncovered the pixel. A pixel's age is the frames since the box
    /// last covered the wall there. HDR is off and the sharpen is at its default.
    /// </summary>
    public sealed class TemporalFollowCameraRuns
    {
        readonly TemporalHistoryDetail _detail;
        readonly TemporalHistoryVariants<TemporalFollowCameraRuns> _variants;
        readonly TemporalSharedScenes? _scenes;

        public TemporalFollowCameraRuns() : this(TemporalHistoryDetail.Display) { }

        internal TemporalFollowCameraRuns(TemporalSharedScenes scenes) : this(TemporalHistoryDetail.Display, scenes: scenes) { }

        TemporalFollowCameraRuns(TemporalHistoryDetail detail, TemporalHistoryVariants<TemporalFollowCameraRuns>? variants = null,
            TemporalSharedScenes? scenes = null)
        {
            _detail = detail;
            _scenes = scenes;
            _variants = variants ?? new TemporalHistoryVariants<TemporalFollowCameraRuns>(this, detail,
                (mode, pool) => new(mode, pool, scenes));
        }

        internal TemporalFollowCameraRuns For(TemporalHistoryDetail detail) => _variants.For(detail);

        void Detail(Scene3D scene)
        {
            scene.Post.Temporal.HistoryDetail = _detail;
        }

        public const int W = 320, H = 180, StillFrames = 16, WalkFrames = 23, Last = StillFrames + WalkFrames;

        /// <summary>The box's left edge on screen and its size, in display pixels.</summary>
        public const float LeftPixels = 150f, SizePixels = 30f;

        /// <summary>How far the reconstruction spreads a texel onto the pixels around it, in internal pixels: the
        /// radius of its Lanczos 2 kernel.</summary>
        public const int ReconstructionRadius = 2;

        const ulong Key = 61;

        readonly Dictionary<(TemporalUpscale, float, int, int, bool), (CrossingTrail Near, CrossingTrail Past)> _runs = new();
        readonly Dictionary<(TemporalUpscale, float, int), (Walk Path, FollowWalk Pictures)> _walks = new();

        /// <summary>Wall time spent rendering and measuring so far, in seconds.</summary>
        internal double Seconds { get; private set; }

        /// <summary>The walk at <paramref name="pixelsPerFrame"/> display pixels a frame at
        /// <paramref name="preset"/>, after <paramref name="hold"/> still frames, its jitter sequence started
        /// <paramref name="phase"/> phases on (<see cref="TemporalFixture.SkipPhases"/>). With <paramref name="over"/>
        /// a walk within its bound may lack floors that change no count, so only its counts are complete.</summary>
        internal CrossingTrail Run(TemporalUpscale preset, float pixelsPerFrame, int hold = StillFrames, int phase = 0,
            FollowBoundTest? over = null) => Trails(preset, pixelsPerFrame, hold, phase, over).Near;

        (CrossingTrail Near, CrossingTrail Past) Trails(TemporalUpscale preset, float pixelsPerFrame, int hold, int phase,
            FollowBoundTest? over)
        {
            var key = (preset, pixelsPerFrame, hold, phase, over is null);
            if (_runs.TryGetValue(key, out var cached)) return cached;
            long started = Stopwatch.GetTimestamp();
            var (walk, pictures) = Pictures(preset, pixelsPerFrame, hold);
            byte[] wall = pictures.Bare(phase), frame = pictures.Box(phase);
            int last = walk.Last;
            var footprints = new PixelRect[TemporalGhostingRuns.TrailFrames];
            footprints[0] = walk.Covered(last);
            for (int k = 1; k < footprints.Length; k++) footprints[k] = walk.Covered(last - k);
            var beyond = (PixelRect[])footprints.Clone();
            int spill = SpillPixels(preset);
            beyond[0] = footprints[0] with { X0 = footprints[0].X0 - spill };
            string held = (hold == StillFrames ? "" : $", after {hold} still frames")
                + (phase == 0 ? "" : $", from jitter phase {phase}");
            string name = $"follow camera at {pixelsPerFrame} px a frame, {preset}{held}";
            var trails = pictures.Measure(wall, phase, floors => (
                TemporalNarrowCrossingRuns.Measure(name, frame, wall, floors, footprints,
                    Stopwatch.GetElapsedTime(started).TotalSeconds),
                TemporalNarrowCrossingRuns.Measure($"{name}, past {spill} px", frame, wall, floors, beyond, 0)), over);
            Seconds += trails.Near.Seconds;
            return _runs[key] = trails;
        }

        /// <summary>The walk's trail past the reconstruction's reach from the box's edge: only the wall pixels more
        /// than <see cref="SpillPixels"/> from the box now, where the reconstruction cannot spread the box's texel and
        /// only a history kept from it can leave its colour. The reach is counted from there.</summary>
        internal CrossingTrail BeyondSpill(TemporalUpscale preset, float pixelsPerFrame, int hold = StillFrames,
            int phase = 0, FollowBoundTest? over = null) => Trails(preset, pixelsPerFrame, hold, phase, over).Past;

        /// <summary><see cref="ReconstructionRadius"/> in display pixels at <paramref name="preset"/>.</summary>
        internal static int SpillPixels(TemporalUpscale preset) =>
            (int)MathF.Ceiling(ReconstructionRadius * TemporalSettings.DisplayOverInternal(preset));

        /// <summary>The pictures of the walk, the same object for the same walk, which is what keeps a shared scene.</summary>
        internal FollowWalk PicturesOf(TemporalUpscale preset, float pixelsPerFrame) =>
            Pictures(preset, pixelsPerFrame, StillFrames).Pictures;

        (Walk Path, FollowWalk Pictures) Pictures(TemporalUpscale preset, float pixelsPerFrame, int hold)
        {
            var key = (preset, pixelsPerFrame, hold);
            if (_walks.TryGetValue(key, out var cached)) return cached;
            var walk = new Walk(pixelsPerFrame, hold);
            return _walks[key] = (walk, new FollowWalk(_scenes, _detail, walk.Last,
                s => { walk.Setup(s, preset); Detail(s); }, walk.Background, walk.Draw));
        }

        // The walk: the box and the camera move right together from frame Still on, and Last is measured. Every setup
        // loads the stage's meshes, then the textured box.
        sealed class Walk
        {
            readonly FrontStage _stage = new(W, H, 4.5f);
            MeshHandle _box;

            public Walk(float speed, int still)
            {
                Speed = speed;
                Still = still;
            }

            public float Speed { get; }
            public int Still { get; }
            public int Last => Still + WalkFrames;

            float Walked(int n) => Math.Max(0, n - Still) * Speed * _stage.PixelWorld;

            Vector3 Size => new(SizePixels * _stage.PixelWorld, SizePixels * _stage.PixelWorld, 0.5f);

            Vector3 Centre(int n) =>
                new((LeftPixels + SizePixels / 2f - W / 2f) * _stage.PixelWorld + Walked(n), 0f, 0f);

            public void Setup(Scene3D s, TemporalUpscale preset)
            {
                _stage.Setup(s, AntiAliasing.Temporal, preset);
                s.Post.Hdr.Enabled = false;
                _box = s.LoadMesh(MeshPrimitives.Box(1f), s.LoadTexture(TemporalNarrowCrossingRuns.RidgedTexels(),
                    TemporalNarrowCrossingRuns.BoxTexture, TemporalNarrowCrossingRuns.BoxTexture));
            }

            public void Background(Scene3D s, int n)
            {
                s.Camera.Target = new Vector3(Walked(n), 0f, 0f);
                _stage.TexturedWall(s);
            }

            public void Draw(Scene3D s, int n)
            {
                Background(s, n);
                Matrix4x4 world = Matrix4x4.CreateScale(Size) * Matrix4x4.CreateTranslation(Centre(n));
                s.Draw(new RigidInstanceDraw(_box, world) { Tint = CrossingScene.Tint, Motion = MotionKey.From(Key) });
            }

            // The wall the box covered on frame n, on the measured frame's screen.
            public PixelRect Covered(int n)
            {
                Vector3 c = Centre(n), half = Size * 0.5f;
                return TemporalAcceptance.Footprint(_stage.Camera(Walked(Last)), c - half, c + half, W, H);
            }
        }
    }
}
