using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class PreparedFoliageMotionGpuTests
{
    const int Width = 320, Height = 180;
    static readonly RenderAnchor Anchor = new(13, -7, 29);
    static readonly Vector3 AnchorPosition = new(Anchor.X, Anchor.Y, Anchor.Z);
    static readonly Vector3 LocalRoot = new(.65f, .25f, -.4f);
    static readonly Vector3 RebasedOrigin = new(128f, 0f, -128f);

    [GpuTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedFoliageMatchesWorldSpaceMotionThroughAnOriginStepAndCameraCut(bool opaque)
    {
        using var prepared = new TemporalFixture(Width, Height);
        using var ordinary = new TemporalFixture(Width, Height, setup: null, prepared.Device);
        MotionTargetReadback expected = Capture(ordinary, opaque, anchored: false);
        MotionTargetReadback actual = Capture(prepared, opaque, anchored: true);

        bool Interior(int x, int y) => x > 0 && y > 0 && x < Width - 1 && y < Height - 1
            && !expected.IsBackground(x, y) && !expected.IsBackground(x - 1, y) && !expected.IsBackground(x + 1, y)
            && !expected.IsBackground(x, y - 1) && !expected.IsBackground(x, y + 1);

        Assert.True(MotionExpectation.AssertCovered(actual, Interior) > 100);
        MotionExpectation.AssertDrawnPixels(actual, expected.PixelsAt, .05f, Interior);
    }

    static MotionTargetReadback Capture(TemporalFixture fixture, bool opaque, bool anchored)
    {
        var scene = fixture.Scene;
        var camera = new FlyCamera3D { AspectRatio = (float)Width / Height, Pitch = -.45f };
        scene.CameraOverride = camera;
        scene.ForceTemporalForTests = true;
        scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        var mesh = scene.LoadMesh(FoliageAndGroundMotionGpuTests.Plate(),
            new Scene3D.SurfaceMaps(default, alphaCutoff: opaque ? 0f : .5f));
        var profile = new FoliageMotionProfile(.8f, .8f, 1f, .03f);
        using var batch = anchored ? null : scene.CreateFoliageBatch(
            [new(mesh, Matrix4x4.CreateTranslation(AnchorPosition + LocalRoot), .1f, profile)]);
        var handle = anchored ? NativeResourceUploadGpuTests.Publish(scene, fixture.Device, new(null, null,
            new SceneFoliageSource(Anchor, new[] { Matrix4x4.CreateTranslation(LocalRoot) }, new[] { .1f }, new[] { 0 },
                new SceneFoliageModelBinding[] { new("plate", new[] { mesh }, profile, false) },
                SceneFoliageTransformSpace.AnchorLocal), default)) : default;

        var settings = new FoliageRenderSettings
        {
            DrawRadius = 8f, DistantDensity = 1f, FadeBandWidth = 6f,
            WindStrength = .7f, WindDirection = new(2f, 1f), WindSpatialFrequency = .4f, WindFadeBladePixels = 26f
        };
        void Frame() => SkinnedFixturePreview.Observe(fixture.Device, scene, Width, Height, () => fixture.Frame(Draw));
        void Draw(Scene3D s, int frame)
        {
            camera.Position = AnchorPosition + new Vector3(.25f + frame * .25f, 2.25f - frame * .12f, -4.3f + frame * .35f);
            camera.Yaw = .04f * frame;
            var focus = LocalRoot + new Vector3(3.2f + frame * .28f, 0f, -.7f);
            var interactor = LocalRoot + new Vector3(-.9f + frame * .2f, 0f, .3f);
            var offset = anchored ? Vector3.Zero : AnchorPosition;
            FoliageInteractor[] pushes = [new(interactor + offset, 1.7f, .35f + frame * .12f, .7f)];
            float time = .8f + frame * .35f;
            s.EffectTimeSeconds = time;
            int count = anchored ? s.DrawPreparedFoliage(handle, focus, settings, Anchor, pushes, shadows: false)
                : s.DrawFoliage(batch!, focus + offset, settings, pushes);
            Assert.Equal(1, count);
        }

        try
        {
            Frame();
            scene.RenderOrigin = RebasedOrigin;
            Frame();
            Assert.Equal(RebasedOrigin, scene.CurrentFrameView.RenderOrigin);
            Assert.True(scene.LastTemporalDiagnostics.HistoryValid);
            MotionTargetReadback motion = SkinnedFixturePreview.ReadMotion(scene);
            Assert.Contains(motion.Motion, uv => !MotionMath.IsBackground(uv) && (uv * new Vector2(Width, Height)).Length() > 2f);

            scene.CameraCut();
            Frame();
            Assert.False(scene.LastTemporalDiagnostics.HistoryValid);
            Assert.True(MotionExpectation.AssertDrawnPixels(SkinnedFixturePreview.ReadMotion(scene), (_, _) => Vector2.Zero, 0f) > 100);
            return motion;
        }
        finally
        {
            if (anchored) scene.ReleaseResource(handle);
        }
    }
}
