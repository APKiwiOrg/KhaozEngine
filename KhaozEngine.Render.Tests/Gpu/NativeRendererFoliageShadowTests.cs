using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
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
        // The plants leave between the packet of the later view and its record.
        "released" or "unloaded" => [new("none", true, 0), new("all", true, 1), new("none", false, 0, "leave"), new("none", false, 0)],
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
    public void CastingPlantsRedrawTheMapsInTheFramesOfManaged(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const int width = 132, height = 90;
        var visits = Visits(path);
        bool later = path is "later view" or "released" or "unloaded";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        int observed = 0, repeated = 0, scenes = 0;
        PairedRendererParity.Run(device, "foliage_shadow_path_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var renderer = scenes++ == 0 ? RendererKind.Managed : RendererKind.Native;
            var clearing = new Clearing(scene);
            return frame =>
            {
                if (visits[frame].Before is { } before)
                {
                    if (!later)
                    {
                        scene.Begin();
                        if (path == "refused") RefusedNativeView.Request(scene);
                    }
                    if (before != "leave") clearing.Draw(before, frame);
                    scene.PrepareFrame(width, height);
                    if (path == "refused") RefusedNativeView.Refuse(device, scene, renderer, width, height);
                    if (before == "leave") clearing.Leave(unload: path == "unloaded");
                    if (later)
                    {
                        var view = RecordRepeat(device, scene, width, height);
                        // Native wrote its packet while the plants still stood, and managed writes one as it draws.
                        repeats[scene] = before == "leave" ? view with { Digest = 0 } : view;
                    }
                    scene.Begin();
                }
                clearing.Draw(visits[frame].Plants, frame);
            };
        }, output, compareGolden: false, frames: visits.Length, compareEveryFrame: true,
            repeatRender: frame => later && visits[frame].Before is not null, shadows: Shadows(), compareBeforePixels: (managed, native, trace) =>
            {
                if (CompareRepeats(device, $"foliage_shadow_path_view_{observed}", repeats, managed, native, width, height, output)) repeated++;
                PairedFoliageShadows.Compare(managed, native, trace, output);
                var visit = visits[observed++];
                var shadow = native.LastShadowPassDiagnostics;
                Assert.Equal((visit.Atlas, visit.Rows), (shadow.Rendered, shadow.PointStaticRebuilds));
            });
        Assert.Equal((visits.Length, later ? visits.Count(visit => visit.Before is not null) : 0), (observed, repeated));
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("displaced")]
    [InlineData("camera wind fade")]
    [InlineData("without casters")]
    [InlineData("cutout")]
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
                case "without casters": tests.NonCastingGrassAddsNoDepthDraws(); break;
                case "cutout": tests.CutoutFoliageCastsItsAlphaSilhouette(prepared: false); break;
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
        readonly FoliageBatch _plants;

        internal Clearing(Scene3D scene)
        {
            _scene = scene;
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.Quality.AntiAliasing = AntiAliasing.Off;
            post.LightDirection = new Vector3(-.35f, -.8f, .3f);
            scene.Camera.Frame(new Vector3(0f, .5f, 0f), new Vector3(5f, 2f, 5f));
            _floor = scene.LoadMesh(MeshPrimitives.Tile(24f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box());
            _bush = scene.LoadMesh(MeshPrimitives.Cone(.3f, .9f, 7));
            _plants = scene.CreateFoliageBatch([.. Enumerable.Range(0, 4).Select(plant => new FoliageInstance(_bush,
                Matrix4x4.CreateTranslation(.7f * plant - 1.2f, 0f, .3f * (plant % 2)), .2f * plant + .1f, new(.3f, .15f, .4f, .035f), true))]);
        }

        internal void Draw(string plants, int frame)
        {
            _scene.EffectTimeSeconds = .3f + .21f * frame;
            _scene.Draw(_floor, Matrix4x4.CreateTranslation(0f, -.1f, 0f), new Color(.5f, .45f, .35f));
            _scene.Draw(_box, Matrix4x4.CreateTranslation(1.9f, .5f, -1.1f), new Color(.8f, .6f, .4f));
            _scene.AddLight(new Vector3(.2f, 1.6f, 1.4f), new Color(1f, .8f, .5f), 6f, 1.6f, LightShadow.Static(1));
            if (plants == "none") return;
            _scene.DrawFoliage(_plants, Vector3.Zero, new FoliageRenderSettings
            {
                DrawRadius = 30f, DistantDensity = 1f, QualityDensity = plants == "few" ? .6f : 1f, WindStrength = .6f,
            });
            if (plants == "felled") _plants.Dispose();
        }

        internal void Leave(bool unload)
        {
            if (unload) _scene.UnloadMesh(_bush);
            else _plants.Dispose();
        }
    }
}
