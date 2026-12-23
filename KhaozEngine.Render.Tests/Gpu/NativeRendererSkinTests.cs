using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererSkinTests(ITestOutputHelper output)
{
    const int Width = 160, WideWidth = 208, Height = 112, Grown = 2, FewSkins = 8, ManySkins = 12;

    // The third frame outgrows the eight slots a first skin asks for.
    [NativeRendererCandidateTheory]
    [InlineData("hdr")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("supersampled")]
    [InlineData("occluded")]
    [InlineData("lights")]
    [InlineData("cascade")]
    [InlineData("far_origin")]
    [InlineData("later_view")]
    [InlineData("combined")]
    public void SkinsMatchManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool combined = row == "combined", occluded = combined || row == "occluded", lit = combined || row == "lights";
        bool later = combined || row == "later_view", cascades = combined || row == "cascade";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        bool repeatCompared = false;
        int observed = 0;
        PairedRendererParity.Run(device, "skins_" + row, Width, Height, scene =>
        {
            var stage = new Stage(scene, row);
            return frame =>
            {
                if (later && frame == 1)
                {
                    // More skins than the first view held, so the repeat grows the buffers inside one Begin.
                    stage.DrawSkins(frame, FewSkins + 1);
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                stage.Draw(frame, frame < Grown ? FewSkins : ManySkins);
            };
        }, output, compareGolden: false, frames: combined ? 6 : 4, compareEveryFrame: true, compareCascadeUploads: cascades,
            shadows: new ShadowSettings { Mode = cascades ? ShadowMode.ShadowMap : ShadowMode.Blob, ShadowMapResolution = 512 },
            repeatRender: frame => later && frame == 1, compareUploads: (managed, native, trace) =>
            {
                repeatCompared |= CompareRepeats(device, $"skins_{row}_repeat", repeats, managed, native, WideWidth, Height, output);
                NativeRendererAmbientOcclusionTests.CompareOcclusion(managed, native, trace);
                Assert.Equal(observed < Grown ? FewSkins : ManySkins, native.DrawnSkinnedInstances);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(occluded ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
                Assert.Equal(cascades, native.LastShadowPassDiagnostics.Active);
                if (lit && observed > 0) Assert.Equal(2, native.PointShadowedLights);
                observed++;
            });
        Assert.Equal(later, repeatCompared);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("cascade")]
    [InlineData("point light")]
    [InlineData("cpu skinning")]
    [InlineData("temporal")]
    [InlineData("dropped")]
    public void AFrameNativeDoesNotDrawLeavesTheNextOneToMatchManaged(string part)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool refused = false;
        PairedRendererParity.Run(device, "skins_without_" + part.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = new Stage(scene, part);
            return frame =>
            {
                if (frame == 1)
                {
                    Set(on: true);
                    scene.Begin();
                    stage.Draw(frame, ManySkins);
                    scene.PrepareFrame(Width, Height);
                    if (part != "dropped" && scene.LastFrameRenderer == RendererKind.Native)
                    {
                        Refuse(device, scene, Width, Height, NativeRendererFeature.Skinning);
                        refused = true;
                    }
                    Set(on: false);
                    scene.Begin();
                }
                stage.Draw(frame, FewSkins);
            };

            void Set(bool on)
            {
                if (part is "cascade" or "point light") stage.Casts = on;
                scene.UseGpuSkinning = !(on && part == "cpu skinning");
                scene.Post.Quality.AntiAliasing = on && part == "temporal" ? AntiAliasing.Temporal : AntiAliasing.Off;
            }
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true,
            shadows: new ShadowSettings { Mode = part == "cascade" ? ShadowMode.ShadowMap : ShadowMode.Blob });
        Assert.Equal(part != "dropped", refused);
        CheckValidation(device);
    }

    // The skinned fixtures that draw on the GPU arm without a casting skin or motion, each on a device of its own.
    [NativeRendererCandidateTheory]
    [InlineData(nameof(Render3DSkinnedManyDrawsGpuTests.LastOfManySkinnedDraws_StillRenders))]
    [InlineData(nameof(Render3DSkinnedManyDrawsGpuTests.SecondMesh_AfterAFirstMeshDraw_StillRenders))]
    [InlineData(nameof(Render3DSkinnedMatchViewportGpuTests.SkinnedWithReflectedBones_StillRasterizes))]
    [InlineData(nameof(Render3DSkinnedMatchViewportGpuTests.SkinnedRendersUnderMatchViewport_LikeRigid))]
    [InlineData(nameof(Render3DSkinnedMultiInstanceGpuTests.TwoInstancesOfSameMesh_EachReadsItsOwnBonePalette))]
    [InlineData(nameof(Render3DSkinnedSlotIsolationGpuTests.EachDrawReadsItsOwnBoneSlot_NotTheFirst))]
    [InlineData(nameof(SkinnedLimbGpuTests.Limb_BuildsUpdatesDrawsAndUnloadsOnDispose))]
    [InlineData(nameof(Render3DGpuSkinningGpuTests.MultiInstance_SameMesh_FlagOn))]
    [InlineData("opted out under a shadow map")]
    [InlineData("complementary garment")]
    public void SkinnedFixturesHoldOnNative(string fixture)
    {
        Action run = fixture switch
        {
            nameof(Render3DSkinnedManyDrawsGpuTests.LastOfManySkinnedDraws_StillRenders) =>
                new Render3DSkinnedManyDrawsGpuTests().LastOfManySkinnedDraws_StillRenders,
            nameof(Render3DSkinnedManyDrawsGpuTests.SecondMesh_AfterAFirstMeshDraw_StillRenders) =>
                new Render3DSkinnedManyDrawsGpuTests().SecondMesh_AfterAFirstMeshDraw_StillRenders,
            nameof(Render3DSkinnedMatchViewportGpuTests.SkinnedWithReflectedBones_StillRasterizes) =>
                new Render3DSkinnedMatchViewportGpuTests().SkinnedWithReflectedBones_StillRasterizes,
            nameof(Render3DSkinnedMatchViewportGpuTests.SkinnedRendersUnderMatchViewport_LikeRigid) =>
                new Render3DSkinnedMatchViewportGpuTests().SkinnedRendersUnderMatchViewport_LikeRigid,
            nameof(Render3DSkinnedMultiInstanceGpuTests.TwoInstancesOfSameMesh_EachReadsItsOwnBonePalette) =>
                new Render3DSkinnedMultiInstanceGpuTests().TwoInstancesOfSameMesh_EachReadsItsOwnBonePalette,
            nameof(Render3DSkinnedSlotIsolationGpuTests.EachDrawReadsItsOwnBoneSlot_NotTheFirst) =>
                new Render3DSkinnedSlotIsolationGpuTests().EachDrawReadsItsOwnBoneSlot_NotTheFirst,
            nameof(SkinnedLimbGpuTests.Limb_BuildsUpdatesDrawsAndUnloadsOnDispose) =>
                new SkinnedLimbGpuTests().Limb_BuildsUpdatesDrawsAndUnloadsOnDispose,
            nameof(Render3DGpuSkinningGpuTests.MultiInstance_SameMesh_FlagOn) =>
                new Render3DGpuSkinningGpuTests().MultiInstance_SameMesh_FlagOn,
            "opted out under a shadow map" =>
                () => new SkinnedFrustumCullingGpuTests()
                    .OffCameraOptedOutSkinnedDraw_InsideTheShadowVolume_IsFullyCulledAndWritesNoShadow(gpuSkinning: true),
            "complementary garment" => () =>
            {
                // MoltenVK leaves stale memory where a discarded fragment is a pixel's only one, with either renderer.
                using var scene = new SkinnedAttachmentGpuScene { Backdrop = true };
                new SkinnedAttachmentSetGoldenTests(scene, output).Complementary_coverage_partitions_the_solid_garment(gpuSkinning: true);
            },
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        };
        var managed = SkinnedFixturePreview.Trace(RendererKind.Managed, run);
        var native = SkinnedFixturePreview.Trace(RendererKind.Native, run);
        Assert.NotEmpty(native);
        Assert.Equal(managed.Select(shot => (shot.Stats, shot.Skins)), native.Select(shot => (shot.Stats, shot.Skins)));
        for (int i = 0; i < native.Count; i++)
        {
            // Every limb brings a motion key of its own, so the packets of two limbs differ until it is unloaded.
            bool ownKey = fixture == nameof(SkinnedLimbGpuTests.Limb_BuildsUpdatesDrawsAndUnloadsOnDispose) && i == 0;
            PairedPixelComparison.AssertWithinBar(managed[i].Digest, ownKey ? managed[i].Digest : native[i].Digest,
                managed[i].Pixels, native[i].Pixels, native[i].Width, native[i].Height, $"{fixture}_{i}",
                native[i].Backend, GoldenCompare.EvidenceDir(), output);
        }
    }

    sealed class Stage
    {
        static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
        static readonly Color Edge = new(.1f, 1f, .2f, 1f);

        readonly Scene3D _scene;
        readonly Vector3 _origin;
        readonly bool _lit, _blobs;
        readonly MeshHandle _floor, _box;
        readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.3f, 1.7f, 8, 8, 4, Axis.Y);
        readonly SkinnedMeshHandle _plain, _mapped, _part, _displaced;

        internal Stage(Scene3D scene, string row)
        {
            _scene = scene;
            _origin = row == "far_origin" ? FarOrigin : Vector3.Zero;
            _lit = row is "lights" or "combined" or "point light";
            _blobs = scene.Post.Quality.Shadows.Mode == ShadowMode.Blob;
            Casts = _blobs && !_lit;
            scene.RenderOrigin = _origin;
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            if (row is "later_view" or "combined")
            {
                post.Background = BackgroundMode.Sky;
                post.Atmosphere.Enabled = true;
                post.Atmosphere.HazeDensityPerKm = .75f;
                post.Atmosphere.AerialDistanceScale = 200f;
            }
            post.LightDirection = new Vector3(-.5f, -.8f, -.3f);
            post.Hdr.Enabled = row != "ldr";
            post.Bloom.Enabled = row is "hdr" or "combined";
            post.AmbientOcclusion.Enabled = row is "occluded" or "combined";
            post.Quality.AntiAliasing = row switch
            {
                "msaa" => AntiAliasing.Msaa(4),
                "supersampled" => AntiAliasing.Ssaa(2),
                _ => AntiAliasing.Off,
            };
            var points = post.Quality.Shadows.PointShadows;
            points.Enabled = _lit;
            points.FaceResolution = 64;
            points.MaxShadowedLights = 2;
            points.MaxDynamicLightsPerFrame = 1;
            scene.Camera.Azimuth = .55f;

            _floor = scene.LoadMesh(MeshPrimitives.Tile(60f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box());
            _plain = scene.LoadSkinnedMesh(_tube);
            var (normal, roughness) = Render3DGpuSkinningGpuTests.NormalAndRoughnessMaps(16);
            const int texels = AlphaCutoutShadowGpuTests.TexN;
            _mapped = scene.LoadSkinnedMesh(_tube, new Scene3D.SurfaceMaps(
                scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels),
                scene.LoadTexture(normal, 16, 16), scene.LoadTexture(roughness, 16, 16), alphaCutoff: .5f,
                scene.LoadTexture([255, 90, 20, 255, 0, 0, 0, 255], 2, 1), new Vector3(1.6f, 1.2f, .8f)));
            var indices = _tube.Indices32.AsSpan();
            _part = scene.CreateSkinnedMeshView(_mapped, indices[..(indices.Length / 6 * 3)]);
            _displaced = scene.CreateSkinnedMeshView(_plain, indices[3..],
                _tube.Vertices.Select(vertex => vertex.Position * new Vector3(1.5f, .8f, 1.5f)).ToArray());
        }

        internal bool Casts { private get; set; }

        internal void Draw(int frame, int skins)
        {
            _scene.Camera.Frame(_origin + new Vector3(frame * .05f, .4f, 0f), new Vector3(6f, 2f, 6f));
            _scene.EffectTimeSeconds = frame / 30f;
            _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
            _scene.Draw(_box, World(-1.9f, .5f, 1.2f), new Color(.7f, .3f, .25f));
            if (_blobs)
                for (int i = 0; i < 4; i++)
                    _scene.AddShadowBlob(new ShadowBlob(Spot(i, frame), _origin.Y, .9f));
            for (int i = 0; i < 4; i++)
            {
                var decal = NativeRendererDecalTests.Decal(i, frame);
                _scene.DrawGroundDecal(decal with { Center = decal.Center + _origin });
            }
            if (_lit) AddLights(frame);
            DrawSkins(frame, skins);
        }

        internal void DrawSkins(int frame, int count)
        {
            for (int i = 0; i < count; i++)
            {
                var skin = new SkinnedInstanceDraw(_plain, Matrix4x4.CreateRotationY(i * .7f) * Matrix4x4.CreateTranslation(Spot(i, frame)))
                {
                    Tint = new Color(.9f - i % 3 * .3f, .3f + i % 4 * .2f, .2f + i % 5 * .17f),
                    Material = new Material(new Color(.05f * (i % 2), 0f, .1f), .4f, 24f), CastsShadows = Casts,
                    Motion = i % 3 == 0 ? MotionKey.From((ulong)i + 1) : MotionKey.None,
                };
                var eroding = skin with { Dissolve = .45f, DissolveEdgeWidth = .08f, DissolveEdgeColor = Edge };
                skin = (i % 8) switch
                {
                    // The same body and pose as the one before, so the later draw covers it.
                    1 => skin with { Model = Matrix4x4.CreateTranslation(Spot(0, frame)) },
                    2 => skin with { Mesh = _mapped, Tint = Color.White },
                    3 => skin with { Mesh = _part },
                    4 => skin with { Mesh = _displaced },
                    5 => eroding,
                    6 => eroding with { Model = Matrix4x4.CreateRotationY(3.5f) * Matrix4x4.CreateTranslation(Spot(5, frame)), DissolveComplement = 1f },
                    _ => skin,
                };
                _scene.DrawSkinned(skin, MotionTestScene.Bent(_tube, i % 8 < 2 ? .12f * frame : .1f * i + .09f * frame));
            }
        }

        // More lights than the sixteen slots of the first light list, two of them with shadows.
        void AddLights(int frame)
        {
            for (int i = 0; i < 20; i++)
                _scene.AddLight(Spot(i % 12, frame) + new Vector3(.4f, 1.2f + i % 3 * .4f, .3f),
                    new Color(.4f + i % 3 * .3f, .5f, .9f - i % 4 * .2f), 2.4f, .5f);
            _scene.AddLight(_origin + new Vector3(-1.2f, 2.2f, .4f), Color.White, 6f, 1.2f, LightShadow.Static(1));
            _scene.AddLight(_origin + new Vector3(-2.4f + frame * .1f, 2.4f, 1.6f), new Color(1f, .7f, .4f), 6f, 1f, LightShadow.Dynamic);
        }

        Vector3 Spot(int index, int frame) =>
            _origin + new Vector3((index % 4 - 1.5f) * 1.25f + frame * .04f, 0f, (index / 4 - 1f) * 1.35f);

        Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_origin + new Vector3(x, y, z));
    }
}
