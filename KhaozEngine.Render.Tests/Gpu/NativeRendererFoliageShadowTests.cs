using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.FoliageStage;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererFoliageShadowTests(ITestOutputHelper output)
{
    static ShadowSettings Shadows(int cascades = 2) => new()
    {
        Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = cascades,
        PointShadows = new PointShadowSettings { FaceResolution = 64, MaxShadowedLights = 6, MaxStaticRebuildsPerFrame = 8 },
    };

    [NativeRendererCandidateTheory]
    [InlineData("sun")]
    [InlineData("three cascades")]
    [InlineData("lamps")]
    [InlineData("origin")]
    [InlineData("cut")]
    [InlineData("company")]
    [InlineData("company on the cpu")]
    [InlineData("combined")]
    public void CastingPlantsMatchManagedMapsAndPixels(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const int frames = 5;
        int cascades = row == "three cascades" ? 3 : 2, observed = 0;
        var cut = row == "cut" ? InteriorCutStage.Field(Centre(row)) : null;
        PairedRendererParity.Run(device, "foliage_shadows_" + row.Replace(' ', '_'), Width, Height,
            scene => new FoliageShadowStage(scene, row, cut).Draw, output, compareGolden: false, frames: frames, compareEveryFrame: true,
            compareCascadeUploads: true, shadows: Shadows(cascades), compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                var seen = PairedFoliage.Compare(managed, native, trace).Select(call => (call.batch_key, call.patch)).ToHashSet();
                var (stats, calls, runs) = PairedFoliageShadows.Compare(managed, native, trace, output);
                var reached = ((ReadOnlySpan<uint>)stats.cascade_draw_counts).ToArray();
                Assert.Equal(cascades, reached.Count(draws => draws != 0));
                Assert.True(reached[0] < reached[cascades - 1] && reached[cascades - 1] < stats.caster_count,
                    $"The cascades reach {string.Join(", ", reached)} of {stats.caster_count} patches.");
                Assert.Contains(calls, call => call.opaque != 0);
                Assert.Contains(calls, call => call.opaque == 0);
                Assert.Contains(calls, call => !seen.Contains((call.batch_key, call.patch)));

                // The first frame only asks for the atlas of the lamps.
                bool moved = row == "origin" && frame >= FoliageShadowStage.OriginMoves;
                Assert.Equal(Centre(row) + (moved ? new Vector3(256f, 0f, -256f) : Vector3.Zero), native.CurrentFrameView.RenderOrigin);
                bool rewritten = frame == 1 || row == "origin" && frame == FoliageShadowStage.OriginMoves;
                Assert.Equal(rewritten ? FoliageShadowStage.CastingPlants * 128 : 0, (int)stats.point_upload_bytes);
                Assert.Equal(frame == 0, runs.Length == 0);
                Assert.Equal(frame == 0, runs.All(run => run.instance_count == 1));
                var shadow = native.LastShadowPassDiagnostics;
                Assert.True(shadow.Rendered);
                Assert.Equal(frame == 0 ? 0 : 1, shadow.PointDynamicRenders);
                if (frame == 1) Assert.Equal(FoliageShadowStage.HasNearLamps(row) ? 3 : 1, shadow.PointStaticRebuilds);
                Assert.Equal(row.StartsWith("company", StringComparison.Ordinal), shadow.AnySkinnedCaster);
            });
        Assert.Equal(frames, observed);
        CheckValidation(device);
    }

    /// <summary>The plants a view shows, those a view before it shows, and what both renderers draw again for the first.</summary>
    readonly record struct Visit(string Plants, bool Atlas, int Rows, string? Before = null);

    const string Leaving = "all, and they leave";

    static Visit[] Visits(string path) => path switch
    {
        "come and go" => [new("none", true, 0), new("none", false, 1), new("all", true, 1), new("all", true, 0), new("none", true, 1), new("none", false, 0)],
        "thinned" => [new("all", true, 0), new("all", true, 1), new("few", true, 1), new("few", true, 0), new("all", true, 1)],
        "disposed" => [new("all", true, 0), new("all", true, 1), new("felled", true, 1), new("none", false, 0)],
        "dropped" or "refused" => [new("none", true, 0), new("none", false, 1), new("none", false, 0, "all"), new("all", true, 1),
            new("all", true, 0, "none"), new("none", true, 1, "all"), new("none", false, 0, "all")],
        // The later view keeps what the frame before it showed.
        "later view" => [new("none", true, 0), new("none", false, 1), new("none", true, 1, "all"), new("all", true, 1),
            new("none", true, 1, "all"), new("none", false, 0)],
        "anchored shade then light" => [new("none", true, 0), new("none", false, 1), new("shaded", true, 1), new("shaded", true, 0), new("lit", true, 1)],
        // The plants leave between the packet of a view and its record. Only the first view of a frame has that gap.
        "released" or "unloaded" or "resource released" or "anchored released" or "anchored part released" => [new("none", true, 0), new("all", true, 1), new("none", false, 0, Leaving), new("none", false, 0)],
        _ => throw new ArgumentOutOfRangeException(nameof(path)),
    };

    [NativeRendererCandidateTheory]
    [InlineData("come and go")]
    [InlineData("thinned")]
    [InlineData("disposed")]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("later view")]
    [InlineData("released")]
    [InlineData("unloaded")]
    [InlineData("resource released")]
    [InlineData("anchored shade then light")]
    [InlineData("anchored released")]
    [InlineData("anchored part released")]
    public void CastingPlantsRedrawTheMapsInTheFramesOfManaged(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const int width = 132, height = 90;
        var visits = Visits(path);
        bool later = path == "later view";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        int observed = 0, repeated = 0, scenes = 0;
        PairedRendererParity.Run(device, "foliage_shadow_path_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var renderer = scenes++ == 0 ? RendererKind.Managed : RendererKind.Native;
            var clearing = new Clearing(scene, device, path);
            return frame =>
            {
                if (visits[frame].Before is { } before)
                {
                    if (!later)
                    {
                        scene.Begin();
                        if (path == "refused") RefusedNativeView.Request(scene);
                    }
                    clearing.Draw(before == Leaving ? "all" : before, frame);
                    scene.PrepareFrame(width, height);
                    if (path == "refused") RefusedNativeView.Refuse(device, scene, renderer, width, height);
                    if (before == Leaving) clearing.Leave(path);
                    if (Recorded(visits[frame]))
                    {
                        var view = RecordRepeat(device, scene, width, height);
                        // Native wrote its packet while the plants still stood, and managed writes one as it draws.
                        repeats[scene] = before == Leaving ? view with { Digest = 0 } : view;
                    }
                    scene.Begin();
                }
                clearing.Draw(visits[frame].Plants, frame);
            };
        }, output, compareGolden: false, frames: visits.Length, compareEveryFrame: true,
            repeatRender: frame => Recorded(visits[frame]), shadows: Shadows(), compareBeforePixels: (managed, native, trace) =>
            {
                if (CompareRepeats(device, $"foliage_shadow_path_view_{observed}", repeats, managed, native, width, height, output)) repeated++;
                PairedFoliageShadows.Compare(managed, native, trace, output);
                PairedFoliage.CompareAnchors(managed, native, trace);
                var visit = visits[observed++];
                var shadow = native.LastShadowPassDiagnostics;
                Assert.Equal((visit.Atlas, visit.Rows), (shadow.Rendered, shadow.PointStaticRebuilds));
            });
        Assert.Equal((visits.Length, visits.Count(Recorded)), (observed, repeated));
        CheckValidation(device);

        bool Recorded(Visit visit) => visit.Before is not null && (later || visit.Before == Leaving);
    }

    [NativeRendererCandidateTheory]
    [InlineData("displaced")]
    [InlineData("camera wind fade")]
    [InlineData("prepared camera wind fade")]
    [InlineData("prepared cutout wind fade")]
    [InlineData("without casters")]
    [InlineData("cutout")]
    [InlineData("prepared cutout")]
    [InlineData("prepared lamp at rest")]
    [InlineData("prepared lamp with a box")]
    [InlineData("off camera and removed")]
    [InlineData("ground cover")]
    [InlineData("lamp at rest")]
    [InlineData("aged scene")]
    public void FoliageShadowFixturesHoldOnNative(string fixture) =>
        SkinnedFixturePreview.HoldOnNative("foliage_shadow_" + fixture.Replace(' ', '_'), () =>
        {
            using var scene = new FoliageShadowGpuScene();
            var tests = new FoliageShadowGpuTests(scene);
            switch (fixture)
            {
                case "displaced": tests.AnimatedCascadeShadowMatchesDisplacedRigidReference(); break;
                case "camera wind fade": tests.CameraWindFadeAlsoControlsTheDepthPass(prepared: false, cutout: false); break;
                case "prepared camera wind fade": tests.CameraWindFadeAlsoControlsTheDepthPass(prepared: true, cutout: false); break;
                case "prepared cutout wind fade": tests.CameraWindFadeAlsoControlsTheDepthPass(prepared: true, cutout: true); break;
                case "without casters": tests.NonCastingGrassAddsNoDepthDraws(); break;
                case "cutout": tests.CutoutFoliageCastsItsAlphaSilhouette(prepared: false); break;
                case "prepared cutout": tests.CutoutFoliageCastsItsAlphaSilhouette(prepared: true); break;
                case "prepared lamp at rest": tests.PreparedPointCasterMatchesRigidAtRestAndHonoursLightClearance(exclusionBox: false); break;
                case "prepared lamp with a box": tests.PreparedPointCasterMatchesRigidAtRestAndHonoursLightClearance(exclusionBox: true); break;
                case "off camera and removed": tests.OffCameraCasterUploadsAndItsRemovalClearsTheAtlasOnce(); break;
                case "ground cover": tests.GlobalCastingCoverStillCastsAfterRetention(); break;
                case "lamp at rest": tests.PointShadowStaysAtRestWhileCascadeMoves(); break;
                case "aged scene": tests.AgedShadowFixtureMatchesFresh(); break;
                default: throw new ArgumentOutOfRangeException(nameof(fixture));
            }
        }, output);

    /// <summary>A few casting plants in the wind beside a box, under a still camera, sun and lamp.</summary>
    sealed class Clearing
    {
        readonly Scene3D _scene;
        readonly MeshHandle _floor, _box, _bush;
        readonly PlantedField _plants;
        readonly SceneResourceHandle _resource;

        internal Clearing(Scene3D scene, IGpuDevice device, string path)
        {
            _scene = scene;
            bool anchored = path.StartsWith("anchored", StringComparison.Ordinal);
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.Quality.AntiAliasing = AntiAliasing.Off;
            post.LightDirection = new Vector3(-.35f, -.8f, .3f);
            scene.Camera.Frame(new Vector3(0f, .5f, 0f), new Vector3(5f, 2f, 5f));
            _floor = scene.LoadMesh(MeshPrimitives.Tile(24f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box());
            var bush = MeshPrimitives.Cone(.3f, .9f, 7);
            if (anchored || path == "resource released")
            {
                _resource = Admit(new(bush, null, null, default));
                _bush = new SceneResourceAccess(scene).MeshOf(_resource);
            }
            else _bush = scene.LoadMesh(bush);
            _plants = new(scene, anchored ? device : null, [.. Enumerable.Range(0, 4).Select(plant => new FoliageInstance(_bush,
                Matrix4x4.CreateTranslation(.7f * plant - 1.2f, 0f, .3f * (plant % 2)), .2f * plant + .1f, new(.3f, .15f, .4f, .035f), true))], patchSize: 8f);
        }

        internal void Draw(string plants, int frame)
        {
            _scene.EffectTimeSeconds = .3f + .21f * frame;
            _scene.Draw(_floor, Matrix4x4.CreateTranslation(0f, -.1f, 0f), new Color(.5f, .45f, .35f));
            _scene.Draw(_box, Matrix4x4.CreateTranslation(1.9f, .5f, -1.1f), new Color(.8f, .6f, .4f));
            _scene.AddLight(new Vector3(.2f, 1.6f, 1.4f), new Color(1f, .8f, .5f), 6f, 1.6f, LightShadow.Static(1));
            if (plants == "none") return;
            _plants.Draw(new FoliageRenderSettings
            {
                DrawRadius = 30f, DistantDensity = 1f, QualityDensity = plants == "few" ? .6f : 1f, WindStrength = .6f,
            }, colour: plants != "shaded", shadows: plants != "lit");
            if (plants == "felled") _plants.Dispose();
        }

        internal void Leave(string path)
        {
            switch (path)
            {
                case "unloaded": _scene.UnloadMesh(_bush); break;
                case "resource released" or "anchored part released": _scene.ReleaseResource(_resource); break;
                default: _plants.Dispose(); break;
            }
        }

        SceneResourceHandle Admit(SceneUploadData data)
        {
            using var upload = _scene.PrepareResourceUpload(data, new NativeUploadReservation(_scene.MeasureResourceUpload(data)));
            while (upload.Advance(1700) > 0) { }
            _scene.CompleteResourceUploads();
            Assert.True(upload.Ready);
            return upload.Publish();
        }
    }
}
