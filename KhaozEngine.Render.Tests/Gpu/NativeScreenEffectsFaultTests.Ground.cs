using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // A pipeline outlives the refused record that made it, so the pipelines are refused first.
    [NativeRendererFaultTheory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void ARefusedGroundDrawLeavesNothingBehindAndTheRetryDraws(bool motion, int sets)
    {
        const int pipelines = 4;
        var (managed, native) = (Draw(RendererKind.Managed), Draw(RendererKind.Native));
        Assert.Equal(managed.Count, native.Count);
        for (int i = 0; i < managed.Count; i++) Assert.Equal(managed[i], native[i]);

        List<byte[]> Draw(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            bool refuses = renderer == RendererKind.Native;
            scene.ForceTemporalForTests = motion;
            var ground = new GroundPatches(scene);
            ground.Settle(rig);
            var live = (rig.Live(), rig.LiveBuffers());
            // A temporal frame moves its samples, so each frame is held to the managed one of the same number.
            var shots = new List<byte[]>();
            foreach (var (fault, creations) in new[] { (DelayPipelineFailure, pipelines), (DelayDescriptorFailure, sets) })
                for (int creation = 1; creation <= creations; creation++)
                {
                    scene.Begin();
                    Ground(scene);
                    if (refuses)
                    {
                        Assert.False(rig.TryRecordView(fault, fault == DelayPipelineFailure ? Math.Min(creation, 2) : creation));
                        Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
                    }
                    var made = rig.Created(() => rig.Record(Held));
                    if (refuses) Assert.Equal(default, made);
                    shots.Add(rig.Pixels());
                }
            var used = rig.Created(() => rig.Record(Ground));
            if (refuses) Assert.Equal(new(0, 0, (uint)sets, 0), used);
            shots.Add(rig.Pixels());
            Assert.NotEqual(shots[^2], shots[^1]);
            rig.Close();
            return shots;

            void Held(Scene3D _) => ground.Draw(withGround: false);
            void Ground(Scene3D _) => ground.Draw(withGround: true);
        }
    }

    // The sets of the ground name the shadow maps, so maps that cannot be given to all of them are not taken.
    [NativeRendererFaultTheory]
    [InlineData(256, 512)]
    public void ARefusedGroundSetKeepsTheShadowMapsOfTheOthers(int held, int wanted)
    {
        var managed = Refuse(RendererKind.Managed);
        var native = Refuse(RendererKind.Native);
        Assert.Equal(managed.Held, native.Held);
        Assert.Equal(managed.Wanted, native.Wanted);

        (byte[] Held, byte[] Wanted) Refuse(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            var settings = new ShadowSettings { Mode = ShadowMode.ShadowMap, ShadowMapResolution = held, ShadowCascadeCount = 2 };
            using var rig = new Rig(gpu, 48, renderer, settings);
            var ground = new GroundPatches(rig.Scene);
            ground.Settle(rig);
            Record(held);
            var before = rig.Pixels();
            int sets = rig.Created(DelayDescriptorFailure, () => Begin(wanted));
            Draw();
            var after = rig.Pixels();
            Assert.NotEqual(before, after);
            Record(held);
            Assert.Equal(before, rig.Pixels());
            if (renderer == RendererKind.Native)
                for (int creation = 1; creation <= sets; creation++)
                {
                    Record(wanted, creation);
                    Assert.Equal((creation, held), (creation, settings.ShadowMapResolution));
                    Assert.Equal(before, rig.Pixels());
                }
            Record(wanted);
            Assert.Equal(wanted, settings.ShadowMapResolution);
            Assert.Equal(after, rig.Pixels());
            rig.Close();
            return (before, after);

            void Record(int resolution, int refused = 0)
            {
                for (int i = 0; i < refused; i++) rig.Control(DelayDescriptorFailure);
                Begin(resolution);
                Draw();
            }

            // The layout is taken here, with a set for every material that reads the maps.
            void Begin(int resolution)
            {
                rig.Scene.RequestShadowMapLayout(resolution, 2);
                rig.Scene.Begin();
            }

            void Draw()
            {
                ground.Draw(withGround: true);
                rig.RecordView();
            }
        }
    }

    /// <summary>A patch for each ground program beside two whose sets are gone, over a floor and under a box.</summary>
    sealed class GroundPatches
    {
        readonly Scene3D _scene;
        readonly MeshHandle _floor, _box, _orphan, _orphanHill;
        readonly MeshHandle[] _patches;

        internal GroundPatches(Scene3D scene)
        {
            _scene = scene;
            scene.Post.LightDirection = new Vector3(-.4f, -.8f, -.3f);
            scene.Camera.Frame(Vector3.Zero, new Vector3(7f, 1f, 4f));
            _floor = scene.LoadMesh(MeshPrimitives.Tile(12f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box(.8f));
            var (first, second) = (TileGroundSamples.LoadReliefSet(scene), TileGroundSamples.LoadReliefSet(scene));
            _patches =
            [
                scene.LoadMesh(TileGroundSamples.PlainPatch(), first),
                scene.LoadMesh(TileGroundSamples.ReliefPatch(), second),
                scene.LoadMesh(TileGroundSamples.HexPatch(), second),
                scene.LoadMesh(SplatSamples.Chunk(.3f), SplatSamples.LoadSet(scene)),
            ];
            var gone = TileGroundSamples.LoadReliefSet(scene);
            _orphan = scene.LoadMesh(TileGroundSamples.HexPatch(), gone);
            scene.UnloadTileGroundMaterial(gone);
            var goneTerrain = SplatSamples.LoadSet(scene);
            _orphanHill = scene.LoadMesh(SplatSamples.Chunk(.3f), goneTerrain);
            scene.UnloadSplatMaterial(goneTerrain);
        }

        /// <summary>Records without the ground until the device has passed every frame that could read the sets of the orphans.</summary>
        internal void Settle(Rig rig)
        {
            for (int i = 0; i < 6; i++)
            {
                rig.Record(_ => Draw(withGround: false));
                rig.Live();
            }
            Assert.Equal(0, _scene.RetiredResourceCount);
        }

        internal void Draw(bool withGround)
        {
            _scene.Draw(_floor, Matrix4x4.CreateTranslation(0f, -.05f, 0f), new Color(.5f, .5f, .45f));
            _scene.Draw(_box, Matrix4x4.CreateTranslation(.6f, 1.2f, .4f), new Color(.8f, .4f, .3f));
            _scene.Draw(_orphan, Matrix4x4.CreateTranslation(0f, .1f, 2.5f));
            _scene.Draw(_orphanHill, Matrix4x4.CreateTranslation(2.5f, .1f, 2.5f));
            for (int i = 0; withGround && i < _patches.Length; i++)
                _scene.Draw(_patches[i], Matrix4x4.CreateTranslation(2.5f * (i % 3 - 1), .05f, -2.2f * (i / 3)));
        }
    }
}
