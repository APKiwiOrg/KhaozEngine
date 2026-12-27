using System;
using System.Collections.Generic;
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
    // The counts are every creation of the first frame that draws the wanted submissions, and each is refused once. Both
    // programs draw, each with a set for its slots and one for its motion, and the opaque one has a frame set of its own.
    // Five submissions outgrow the first buffer, and the slots of 513 need an upload buffer while the frame is recorded.
    // Anchored plants brought their set and buffers with them, and 513 submissions are refused behind their anchor.
    [NativeRendererFaultTheory]
    [InlineData(false, 0, 2, 1, 3, 2, false)]
    [InlineData(true, 0, 2, 1, 5, 2, false)]
    [InlineData(false, 0, 513, 2, 3, 2, false)]
    [InlineData(false, 4, 5, 1, 2, 0, false)]
    [InlineData(true, 4, 5, 1, 2, 0, false)]
    [InlineData(true, 0, 2, 1, 5, 2, true)]
    [InlineData(false, 0, 513, 2, 3, 2, true)]
    public void ARefusedFoliageFrameLeavesTheRecordedOneForTheRetry(bool motion, int held, int wanted, int buffers, int sets, int pipelines, bool anchored)
    {
        var (managed, native) = (Draw(RendererKind.Managed), Draw(RendererKind.Native));
        Assert.Equal(managed.Select(shot => (shot.Foliage, shot.Frame.State)), native.Select(shot => (shot.Foliage, shot.Frame.State)));
        for (int i = 0; i < native.Count; i++)
        {
            Assert.Equal(managed[i].Frame.Pixels, native[i].Frame.Pixels);
            if (motion) PairedSkinMotion.RequireSameBits(managed[i].Frame.Motion, native[i].Frame.Motion);
        }

        List<(FoliageFrameStats Foliage, SkinMotionShot Frame)> Draw(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            bool isNative = renderer == RendererKind.Native;
            scene.Post.Hdr.Enabled = true;
            scene.ForceTemporalForTests = motion;
            var plot = new FoliagePlot(scene, clock: .3f, anchored ? gpu.GpuDevice : null);
            var shots = new List<(FoliageFrameStats, SkinMotionShot)>();
            SettleOn(rig, () => plot.Draw(held));
            // A dropped view leaves the plants on the device, and the first recorded one still counts their upload.
            scene.Begin();
            plot.Draw(wanted);
            scene.PrepareFrame(48, 48);
            var (objects, live) = (rig.Live(), rig.LiveBuffers());
            // A pipeline outlives the refused record that made it, so the pipelines are refused first.
            foreach (var (fault, creations) in new[] { (DelayPipelineFailure, pipelines), (DelayBufferFailure, buffers),
                         (DelayDescriptorFailure, sets) })
                for (int creation = 1; creation <= creations; creation++)
                {
                    scene.Begin();
                    plot.Draw(wanted);
                    if (isNative)
                    {
                        Assert.False(rig.TryRecordView(fault, creation));
                        // The second buffer is wanted inside the record, which gives up the upload chunk it already filled.
                        if (fault == DelayBufferFailure && creation == 2) live--;
                        Assert.Equal((objects, live), (rig.Live(), rig.LiveBuffers()));
                    }
                    var repeated = rig.Created(() => rig.Record(_ => plot.Draw(held)));
                    if (isNative) Assert.Equal(default, repeated);
                    shots.Add(Shot());
                }

            // The packet of a refused record is recorded again as it is.
            scene.Begin();
            plot.Draw(wanted);
            if (isNative)
            {
                Assert.False(rig.TryRecordView(DelayBufferFailure, buffers));
                if (buffers == 2) live--;
            }
            var made = rig.Created(() => rig.RecordView());
            shots.Add(Shot());
            Assert.Equal(held == 0 && !anchored ? FoliagePlot.Bytes : 0, scene.LastFoliageStats.InstanceUploadBytes);
            if (isNative && !motion)
            {
                // A later view of the frame finds the same slots and anchors.
                var first = rig.Pixels();
                rig.RecordView();
                Assert.Equal(first, rig.Pixels());
            }
            for (int i = 0; i < 3; i++)
            {
                rig.Record(_ => plot.Draw(wanted));
                shots.Add(Shot());
                rig.Live();
            }
            if (isNative)
            {
                Assert.Equal(new(0, (uint)buffers, (uint)sets, 0), made);
                // A grown buffer leaves with the sets that name it.
                uint kept = held == 0 ? 1u : 0;
                Assert.Equal((objects with { DescriptorSets = objects.DescriptorSets + kept * (uint)sets }, live + kept),
                    (rig.Live(), rig.LiveBuffers()));
            }
            rig.Close();
            return shots;

            (FoliageFrameStats, SkinMotionShot) Shot() => (scene.LastFoliageStats, motion ? Shoot(rig)
                : new(scene.LastTemporalDiagnostics, rig.Pixels(), default));
        }
    }

    // A batch past 256 KiB needs an upload buffer beside the one that keeps its plants.
    [NativeRendererFaultTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void ABatchTheDeviceHasNoRoomForStaysOutUntilTheNextFrame(int creation)
    {
        const int plants = 3000;
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48);
        var scene = rig.Scene;
        var plot = new FoliagePlot(scene, clock: 0f);
        var crowd = scene.CreateFoliageBatch([.. Enumerable.Range(0, plants).Select(plant =>
            new FoliageInstance(plot.Blade, Matrix4x4.CreateTranslation(plant % 60 * .02f, 0f, plant / 60 * .03f), .5f))],
            patchSize: 100f);
        SettleOn(rig, () =>
        {
            plot.Draw(2);
            Pond();
        });
        SettleOn(rig, () => plot.Draw(2));
        var before = (rig.Pixels(), scene.LastFoliageStats.SubmittedPatches);
        uint live = rig.LiveBuffers();

        int told = 0;
        // The host hears of it on this thread and changes the scene, which the view has captured by then.
        using (var logs = new LogManager(new LoggerOptions { Synchronous = true, Sinks = { GpuValidationConsoleLogging.Recent, new ErrorSink(() =>
               {
                   told++;
                   scene.Post.Water.Bathymetry = null;
                   scene.Draw(plot.Blade, Matrix4x4.CreateTranslation(0f, .5f, .2f));
               }) } }))
        using (Log.Use(logs))
        {
            // The bed is refused after the batch, so the capture gives up and still tells of the batch.
            scene.Begin();
            DrawAll();
            Pond();
            for (int i = 0; i < creation; i++) rig.Control(DelayBufferFailure);
            rig.Control(DelayImageFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure,
                Assert.Throws<NativeRendererException>(() => scene.PrepareFrame(48, 48)).Reason);
            Assert.Equal(1, told);

            scene.Begin();
            DrawAll();
            Pond();
            for (int i = 0; i < creation; i++) rig.Control(DelayBufferFailure);
            rig.RecordView();
        }
        Assert.Equal(2, told);
        Assert.Equal(before.Item1, rig.Pixels());
        Assert.Equal((before.SubmittedPatches, 0L), (scene.LastFoliageStats.SubmittedPatches, scene.LastFoliageStats.InstanceUploadBytes));
        SettleOn(rig, () => plot.Draw(2));
        Assert.Equal(live, rig.LiveBuffers());

        rig.Record(_ => DrawAll());
        Assert.NotEqual(before.Item1, rig.Pixels());
        Assert.Equal((before.SubmittedPatches + 1, plants * 96L),
            (scene.LastFoliageStats.SubmittedPatches, scene.LastFoliageStats.InstanceUploadBytes));
        SettleOn(rig, () => plot.Draw(2));
        Assert.Equal(live + 1, rig.LiveBuffers());
        crowd.Dispose();
        SettleOn(rig, () => plot.Draw(2));
        Assert.Equal(live, rig.LiveBuffers());
        rig.Close();

        // Water over a bed, out of view.
        void Pond()
        {
            scene.Post.Water.Bathymetry = new WaterBathymetry(8, 0f, 0f, 4f);
            scene.DrawWater(new WaterPlane(400f, -1f, 400f, 1f));
        }

        void DrawAll()
        {
            Assert.Equal(plants, scene.DrawFoliage(crowd, Vector3.Zero, new FoliageRenderSettings { DrawRadius = 20f, DistantDensity = 1f }));
            plot.Draw(2);
        }
    }

    sealed class ErrorSink(Action heard) : ILogSink
    {
        public void Emit(in LogEntry entry)
        {
            if (entry.Level == LogLevel.Error) heard();
        }

        public void Flush() { }
        public void Dispose() { }
    }

    /// <summary>A few plants of each foliage program around a block, on a clock that every submitted frame moves.</summary>
    sealed class FoliagePlot
    {
        internal const long Bytes = 2 * Plants * 96;
        const int Plants = 5;

        readonly Scene3D _scene;
        readonly MeshHandle _block;
        readonly PlantedField[] _fields;
        readonly float _clock;
        int _step;

        internal FoliagePlot(Scene3D scene, float clock, IGpuDevice? anchoredOn = null)
        {
            (_scene, _clock) = (scene, clock);
            scene.Camera.Frame(new Vector3(0f, .3f, 0f), new Vector3(3f, 1.5f, 3f));
            _block = scene.LoadMesh(MeshPrimitives.Box(.5f));
            var mesh = MeshPrimitives.Tile(.12f, 1f);
            Blade = scene.LoadMesh(mesh);
            var glowing = scene.LoadMesh(mesh, new Scene3D.SurfaceMaps(default, default, default, 0f, default, new Vector3(.7f, .3f, .1f)));
            _fields = [Planted(Blade, 0f), Planted(glowing, .3f)];

            PlantedField Planted(MeshHandle mesh, float along) => new(scene, anchoredOn, [.. Enumerable.Range(0, Plants).Select(plant =>
                new FoliageInstance(mesh, Matrix4x4.CreateTranslation(.6f * plant - 1.2f + along, 0f, along - .2f * plant), .2f * plant))]);
        }

        internal MeshHandle Blade { get; }

        internal void Draw(int submissions)
        {
            _scene.EffectTimeSeconds = _clock * _step++;
            _scene.Draw(_block, Matrix4x4.CreateTranslation(0f, .3f, .8f), new Color(.6f, .5f, .4f));
            for (int i = 0; i < submissions; i++)
                _fields[i % 2].Draw(new FoliageRenderSettings
                {
                    DrawRadius = 20f, DistantDensity = 1f, WindStrength = .2f * (i % 5) + .1f, WindDirection = new(1f, i % 3),
                });
        }
    }
}
