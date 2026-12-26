using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // The counts are the creations of the first frame whose plants cast. Both cascade programs have a set for the cascades
    // and one for the submissions, and the cutout has one for its texture. A lamp only needs the plants at rest.
    [NativeRendererFaultTheory]
    [InlineData(false, 1, 5, 2)]
    [InlineData(true, 1, 0, 0)]
    public void ARefusedCastingPlantLeavesTheMapsForTheRetry(bool lamp, int buffers, int sets, int pipelines)
    {
        var managed = Draw(RendererKind.Managed, refuse: false);
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: false));
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: true));

        byte[] Draw(RendererKind renderer, bool refuse)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer, new()
            {
                Mode = ShadowMode.Off, ShadowMapResolution = 256, ShadowCascadeCount = 2,
                PointShadows = new() { Enabled = lamp, FaceResolution = 64, MaxShadowedLights = 2 },
            });
            var scene = rig.Scene;
            var bed = new FlowerBed(scene);
            // The plants reach the device and the opaque pass before the frames that are counted.
            rig.Record(_ => bed.Draw(casting: true));
            if (!lamp) scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            for (int i = 0; i < 3; i++) rig.Record(Held);
            var recorded = (Pixels: rig.Pixels(), Map: Map());
            var (objects, live) = (rig.Live(), rig.LiveBuffers());
            if (refuse)
                // A pipeline outlives the refused record that made it, so the pipelines are refused before the sets.
                foreach (var (fault, creations) in new[] { (DelayBufferFailure, buffers), (DelayPipelineFailure, pipelines), (DelayDescriptorFailure, sets) })
                    for (int creation = 1; creation <= creations; creation++)
                    {
                        scene.Begin();
                        Casting(scene);
                        Assert.False(rig.TryRecordView(fault, creation));
                        Assert.Equal((objects, live), (rig.Live(), rig.LiveBuffers()));
                        Assert.Equal(default, rig.Created(() => rig.Record(Held)));
                        var held = scene.LastShadowPassDiagnostics;
                        Assert.Equal((!lamp, 0), (held.Skipped, held.PointStaticRebuilds));
                        Assert.Equal(recorded.Map, Map());
                        Assert.Equal(recorded.Pixels, rig.Pixels());
                    }

            var made = rig.Created(() => rig.Record(Casting));
            if (renderer == RendererKind.Native)
            {
                if (!refuse) Assert.Equal(new(0, (uint)buffers, (uint)sets, (uint)pipelines), made);
                Assert.Equal((objects with { DescriptorSets = objects.DescriptorSets + (uint)sets }, live + (uint)buffers),
                    (rig.Live(), rig.LiveBuffers()));
            }
            Assert.Equal(lamp ? (0, FlowerBed.Patches * 6) : (FlowerBed.Patches * 2, 0),
                (scene.FoliageShadowDrawCalls, scene.FoliagePointShadowDrawCalls));
            Assert.NotEqual(recorded.Pixels, rig.Pixels());
            Assert.NotEqual(recorded.Map, Map());
            var result = (byte[])[.. rig.Pixels(), .. System.Runtime.InteropServices.MemoryMarshal.AsBytes(Map().AsSpan())];
            // The buffer of the resting plants leaves with their batch.
            bed.Clear();
            scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            SettleOn(rig, () => bed.Draw(casting: false, planted: false));
            if (renderer == RendererKind.Native && lamp) Assert.Equal(live - 2, rig.LiveBuffers());
            // The sun went out while the cutout still cast, and nothing keeps its texture then, neither the managed nor the native one.
            uint images = rig.Live().Images;
            bed.Unload();
            SettleOn(rig, () => bed.Draw(casting: false, planted: false));
            if (renderer == RendererKind.Native) Assert.Equal(images - 2, rig.Live().Images);
            rig.Close();
            return result;

            void Held(Scene3D _) => Queue(casting: false);
            void Casting(Scene3D _) => Queue(casting: true);

            void Queue(bool casting)
            {
                bed.Draw(casting);
                if (lamp) scene.AddLight(new Vector3(.4f, 1.6f, .8f), Color.White, 8f, 1.4f, LightShadow.Static(1));
            }

            float[] Map() => lamp ? SkinnedFixturePreview.ReadPointShadowAtlas(scene) : SkinnedFixturePreview.ReadShadowMap(scene);
        }
    }

    // The rows of the view name both batches before those of the casters name them again.
    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void ARefusedCastingBatchIsTriedOnceInAFrame(int extent)
    {
        const int plants = 3;
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        var scene = rig.Scene;
        scene.Camera.Frame(new Vector3(0f, .3f, 0f), new Vector3(3f, 1.5f, 3f));
        var blade = scene.LoadMesh(MeshPrimitives.Tile(.12f, 1f));
        FoliageBatch[] beds = [.. new[] { -.4f, .4f }.Select(along => scene.CreateFoliageBatch([.. Enumerable.Range(0, plants).Select(plant =>
            new FoliageInstance(blade, Matrix4x4.CreateTranslation(.5f * plant + .1f, 0f, along), 0f, CastsShadows: true))], patchSize: 100f))];

        int told = 0;
        using (var logs = new LogManager(new LoggerOptions { Synchronous = true, Sinks = { GpuValidationConsoleLogging.Recent, new ErrorSink(() => told++) } }))
        using (Log.Use(logs))
        {
            scene.Begin();
            DrawAll();
            rig.Control(DelayBufferFailure);
            rig.RecordView();
        }
        Assert.Equal((1, 1, plants * 96L), (told, scene.LastFoliageStats.SubmittedPatches, scene.LastFoliageStats.InstanceUploadBytes));
        rig.Record(_ => DrawAll());
        Assert.Equal((2, plants * 96L), (scene.LastFoliageStats.SubmittedPatches, scene.LastFoliageStats.InstanceUploadBytes));
        rig.Close();

        void DrawAll()
        {
            foreach (var bed in beds)
                Assert.Equal(plants, scene.DrawFoliage(bed, Vector3.Zero, new FoliageRenderSettings { DrawRadius = 20f, DistantDensity = 1f }));
        }
    }

    /// <summary>The same solid and cut out plants in two batches, of which one casts.</summary>
    sealed class FlowerBed
    {
        internal const int Patches = 2;

        readonly Scene3D _scene;
        readonly MeshHandle _floor, _cutout;
        readonly Scene3D.TextureHandle _band;
        readonly FoliageBatch _silent, _casting;

        internal FlowerBed(Scene3D scene)
        {
            _scene = scene;
            scene.Camera.Frame(new Vector3(.8f, .3f, .4f), new Vector3(3f, 1.5f, 3f));
            // Both cascades reach the plants from here.
            scene.Camera.Distance = 10f;
            _floor = scene.LoadMesh(MeshPrimitives.Tile(8f, .1f));
            const int texels = AlphaCutoutShadowGpuTests.TexN;
            var solid = scene.LoadMesh(MeshPrimitives.Tile(.3f, .9f));
            _band = scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels);
            _cutout = scene.LoadMesh(MeshPrimitives.Plane(.8f, .8f), new Scene3D.SurfaceMaps(_band, alphaCutoff: .5f));
            _silent = Planted(false);
            _casting = Planted(true);

            FoliageBatch Planted(bool casts) => scene.CreateFoliageBatch([.. new[] { solid, _cutout }.SelectMany((mesh, row) =>
                Enumerable.Range(0, 3).Select(plant => new FoliageInstance(mesh,
                    Matrix4x4.CreateTranslation(.7f * plant + .1f, .1f + .5f * row, .6f * row + .1f), .3f * plant, CastsShadows: casts)))], patchSize: 100f);
        }

        internal void Draw(bool casting, bool planted = true)
        {
            _scene.Draw(_floor, Matrix4x4.CreateTranslation(0f, -.1f, 0f), new Color(.6f, .5f, .4f));
            if (planted)
                _scene.DrawFoliage(casting ? _casting : _silent, Vector3.Zero, new FoliageRenderSettings { DrawRadius = 20f, DistantDensity = 1f });
        }

        internal void Clear()
        {
            _silent.Dispose();
            _casting.Dispose();
        }

        internal void Unload()
        {
            _scene.UnloadMesh(_cutout);
            _scene.UnloadTexture(_band);
        }
    }
}
