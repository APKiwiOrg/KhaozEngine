using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // The counts are the creations of the first frame whose skins cast, or of the first with more casters than slots.
    [NativeRendererFaultTheory]
    [InlineData("cascades", false, 1, 2, 3)]
    [InlineData("cascades", true, 0, 3, 2)]
    [InlineData("grown cascades", false, 1, 1, 0)]
    [InlineData("grown unseen cascades", false, 3, 2, 0)]
    [InlineData("lamp", false, 0, 1, 0)]
    [InlineData("grown lamp", false, 1, 1, 0)]
    public void ARefusedSkinnedCasterLeavesTheMapsForTheRetry(string frame, bool cpuSkinning, int buffers, int sets, int pipelines)
    {
        bool lamp = frame.EndsWith("lamp", StringComparison.Ordinal), grown = frame.StartsWith("grown", StringComparison.Ordinal);
        bool unseen = frame.Contains("unseen", StringComparison.Ordinal);
        // Two cascades of four skins fill the first cascade slots, and one skin fills the first slot of a lamp.
        // Nine unseen skins outgrow the headers and palettes too, which the sets of the held main view name.
        int held = lamp ? 1 : 4, wanted = !grown ? held : unseen ? 9 : lamp ? 3 : 5;
        var managed = Draw(RendererKind.Managed, refuse: false);
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: false));
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: true));

        byte[] Draw(RendererKind renderer, bool refuse)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer, new()
            {
                Mode = lamp ? ShadowMode.Off : ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2,
                PointShadows = new() { Enabled = lamp, FaceResolution = 64, MaxShadowedLights = 2 },
            });
            var scene = rig.Scene;
            scene.UseGpuSkinning = !cpuSkinning;
            var stage = new CastingStage(scene);
            // The geometry pass has its pipelines before the frames that are counted. Unseen skins never reach it.
            rig.Record(_ => stage.Draw(unseen ? held : wanted, casting: false));
            for (int i = 0; i < 3; i++) rig.Record(Held);
            var recorded = rig.Pixels();
            var (objects, live) = (rig.Live(), rig.LiveBuffers());
            if (refuse)
                // Pipelines outlive a refused record, so the next one missing is the first or second. The sets of a rigid
                // route outlive it too, and leave one to refuse in the arm that shares those routes.
                foreach (var (fault, creations, furthest) in new[] { (DelayBufferFailure, buffers, buffers), (DelayPipelineFailure, pipelines, 2),
                             (DelayDescriptorFailure, cpuSkinning ? 1 : sets, sets) })
                    for (int creation = 1; creation <= creations; creation++)
                    {
                        scene.Begin();
                        Casting(scene);
                        Assert.False(rig.TryRecordView(fault, Math.Min(creation, furthest)));
                        if (!cpuSkinning) Assert.Equal((objects, live), (rig.Live(), rig.LiveBuffers()));
                        Assert.Equal(default, rig.Created(() => rig.Record(Held)));
                        Assert.Equal(!lamp && !grown, scene.LastShadowPassDiagnostics.Skipped);
                        Assert.Equal(recorded, rig.Pixels());
                    }

            var made = rig.Created(() => rig.Record(Casting));
            if (renderer == RendererKind.Native)
            {
                if (!refuse) Assert.Equal(new(0, (uint)buffers, (uint)sets, (uint)pipelines), made);
                Assert.Equal(live + (grown ? 0 : (uint)buffers), rig.LiveBuffers());
            }
            var work = scene.LastShadowPassDiagnostics;
            Assert.Equal(lamp ? (0, wanted * 6) : (wanted * 2, 0), (work.SkinnedDrawCalls, work.PointDynamicSkinnedDrawCalls));
            var pixels = rig.Pixels();
            Assert.NotEqual(recorded, pixels);
            rig.Close();
            return pixels;

            void Held(Scene3D _) => Queue(held, casting: grown);
            void Casting(Scene3D _) => Queue(wanted, casting: true, unseen);

            void Queue(int skins, bool casting, bool shadowOnly = false)
            {
                stage.Draw(skins, casting, shadowOnly);
                if (lamp) scene.AddLight(new Vector3(.4f, 2.6f, .8f), Color.White, 8f, 1.4f, LightShadow.Dynamic);
            }
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedTransientAtlasIsHeldUntilTheSkinsAskForOtherRows(bool cpuSkinning)
    {
        var managed = Frames(RendererKind.Managed);
        var native = Frames(RendererKind.Native);
        Assert.Equal(managed.Select(frame => frame.State), native.Select(frame => frame.State));
        Assert.Equal(managed.Select(frame => frame.Pixels), native.Select(frame => frame.Pixels));
        // The third frame is refused and the fourth does not ask. The fifth has a skin under the other lamp too, and the
        // sixth has a row for each.
        Assert.Equal([(false, 0, 0, false), (false, 0, 0, true), (true, 0, 0, false), (true, 0, 0, false), (true, 0, 0, false), (false, 2, 12, true)],
            native.Select(frame => frame.State));
        Assert.Equal(native[1].Pixels, native[3].Pixels);

        List<((bool Degraded, int Rows, int Draws, bool MadeImages) State, byte[] Pixels)> Frames(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer, new()
            {
                Mode = ShadowMode.Off,
                PointShadows = new() { FaceResolution = 64, MaxShadowedLights = 2, MaxStaticRebuildsPerFrame = 8 },
            });
            var scene = rig.Scene;
            scene.UseGpuSkinning = !cpuSkinning;
            var stage = new CastingStage(scene);
            var frames = new List<((bool, int, int, bool), byte[])>();
            rig.Record(_ => stage.Draw(1, casting: false));
            for (int frame = 0; frame < 6; frame++)
            {
                if (frame == 2) rig.Control(DelayImageFailure);
                var made = rig.Created(() => rig.Record(_ =>
                {
                    stage.Draw(1, casting: true);
                    if (frame >= 4) stage.DrawSkin(4, casting: true);
                    // Neither reaches the skin under the other one.
                    scene.AddLight(new Vector3(-1.4f, 2f, .3f), Color.White, 2f, 1.4f, LightShadow.Static(1));
                    scene.AddLight(new Vector3(2.2f, 2f, .3f), Color.White, 2f, 1.4f, LightShadow.Static(2));
                }));
                var layout = scene.ResolvedPointShadows;
                frames.Add(((layout.Degraded, layout.TransientAtlasRows,
                    scene.LastShadowPassDiagnostics.PointStaticTransientSkinnedDrawCalls, frame != 2 && made.Images != 0), rig.Pixels()));
            }
            rig.Close();
            return frames;
        }
    }

    sealed class CastingStage
    {
        readonly Scene3D _scene;
        readonly MeshHandle _floor;
        readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.3f, 1.4f, 15, 4, 3, Axis.Y);
        readonly SkinnedMeshHandle _skin;

        internal CastingStage(Scene3D scene)
        {
            _scene = scene;
            KeptCascadeDepth.Enable(scene);
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 2f, 4f));
            _floor = scene.LoadMesh(MeshPrimitives.Tile(20f, .1f));
            _skin = scene.LoadSkinnedMesh(_tube);
        }

        internal void Draw(int skins, bool casting, bool shadowOnly = false)
        {
            _scene.Draw(_floor, Matrix4x4.CreateTranslation(0f, -.05f, 0f), new Color(.5f, .5f, .5f));
            for (int i = 0; i < skins; i++) DrawSkin(i, casting, shadowOnly);
        }

        internal void DrawSkin(int index, bool casting, bool shadowOnly = false) =>
            _scene.DrawSkinned(new SkinnedInstanceDraw(_skin, Matrix4x4.CreateTranslation(index * .7f - 1f, 0f, index % 2 * .7f - .3f))
            {
                Tint = new Color(.9f, .2f + index * .1f, .3f), CastsShadows = casting, ShadowOnly = shadowOnly,
                Dissolve = index % 3 == 0 ? 0f : .5f, InvertShadowDissolve = index % 3 == 2,
            }, MotionTestScene.Bent(_tube, .1f * index));
    }
}
