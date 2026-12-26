using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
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
    internal const string GoldenFixture = nameof(GoldenSnapshotTests.Golden3D_SkinnedNormalRoughness);
    const int Width = 160, WideWidth = 208, Height = 112, Grown = 2, FewSkins = 8, ManySkins = 12;

    // The third frame outgrows the eight slots of a first palette and the 4096 vertices of a first deformed stream.
    [NativeRendererCandidateTheory]
    [InlineData("hdr", false)]
    [InlineData("hdr", true)]
    [InlineData("ldr", false)]
    [InlineData("ldr", true)]
    [InlineData("msaa", false)]
    [InlineData("msaa", true)]
    [InlineData("supersampled", false)]
    [InlineData("supersampled", true)]
    [InlineData("occluded", false)]
    [InlineData("occluded", true)]
    [InlineData("lights", false)]
    [InlineData("lights", true)]
    [InlineData("cascade", false)]
    [InlineData("cascade", true)]
    [InlineData("far_origin", false)]
    [InlineData("far_origin", true)]
    [InlineData("later_view", false)]
    [InlineData("later_view", true)]
    [InlineData("combined", false)]
    [InlineData("combined", true)]
    [InlineData("arm_per_frame", false)]
    [InlineData("arm_per_view", false)]
    public void SkinsMatchManagedOnEveryOutput(string row, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool combined = row == "combined", occluded = combined || row == "occluded", lit = combined || row == "lights";
        bool later = combined || row is "later_view" or "arm_per_view", cascades = combined || row == "cascade";
        string name = $"skins_{row}_{(cpuSkinning ? "cpu" : "gpu")}";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        bool repeatCompared = false;
        int observed = 0;
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var stage = new Stage(scene, row);
            return frame =>
            {
                if (later && frame == 1)
                {
                    // More skins than the first view held, so the repeat grows the buffers inside one Begin.
                    scene.UseGpuSkinning = Cpu(frame) == (row == "arm_per_view");
                    stage.DrawSkins(frame, ..(FewSkins + 1));
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                scene.UseGpuSkinning = !Cpu(frame);
                stage.Draw(frame, Skins(frame));
            };
        }, output, compareGolden: false, frames: combined || row == "arm_per_frame" ? 6 : 4, compareEveryFrame: true, compareCascadeUploads: cascades,
            shadows: new ShadowSettings { Mode = cascades ? ShadowMode.ShadowMap : ShadowMode.Blob, ShadowMapResolution = 512 },
            repeatRender: frame => later && frame == 1, compareUploads: (managed, native, trace) =>
            {
                repeatCompared |= CompareRepeats(device, name + "_repeat", repeats, managed, native, WideWidth, Height, output);
                NativeRendererAmbientOcclusionTests.CompareOcclusion(managed, native, trace);
                Assert.Equal(Skins(observed).GetOffsetAndLength(ManySkins).Length, native.DrawnSkinnedInstances);
                if (Cpu(observed)) PairedDeformedSkins.Compare(managed, native, trace);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(occluded ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
                Assert.Equal(cascades, native.LastShadowPassDiagnostics.Active);
                if (lit && observed > 0) Assert.Equal(2, native.PointShadowedLights);
                observed++;
            });
        Assert.Equal(later, repeatCompared);
        CheckValidation(device);

        bool Cpu(int frame) => cpuSkinning != (row == "arm_per_frame" && frame % 2 == 1);
        // One frame holds only the dissolving pair, so it needs neither plain pipeline.
        Range Skins(int frame) => row == "ldr" && frame == 1 ? 5..7 : ..(frame < Grown ? FewSkins : ManySkins);
    }

    [NativeRendererCandidateTheory]
    [InlineData(GoldenFixture)]
    public void ADeformedSnapshotMatchesManagedAndGolden(string fixture)
    {
        using var gpu = OpenCandidate();
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                PairedRendererParity.Run(gpu.GpuDevice, "scene3d_skinned_normalmap", width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, frames: frames, shadows: shadows, compareEveryFrame: true, compareUploads: PairedDeformedSkins.Compare);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("refused", false)]
    [InlineData("refused", true)]
    [InlineData("dropped", false)]
    [InlineData("dropped", true)]
    [InlineData("bone index", true)]
    public void AFrameNativeDoesNotDrawLeavesTheNextOneToMatchManaged(string part, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool shadowed = part != "bone index", refused = false;
        PairedRendererParity.Run(device, $"skins_without_{part.Replace(' ', '_')}_{(cpuSkinning ? "cpu" : "gpu")}", Width, Height, scene =>
        {
            var stage = new Stage(scene, part);
            scene.UseGpuSkinning = !cpuSkinning;
            return frame =>
            {
                if (frame == 1)
                {
                    Set(on: true);
                    scene.Begin();
                    stage.Draw(frame, ..ManySkins);
                    if (part == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                    scene.PrepareFrame(Width, Height);
                    if (part != "dropped" && scene.LastFrameRenderer == RendererKind.Native)
                    {
                        if (part == "bone index") stage.AssertRefused(Refusal(device, scene, Width, Height));
                        else RefusedNativeView.Refuse(device, scene, RendererKind.Native, Width, Height);
                        refused = true;
                    }
                    Set(on: false);
                    scene.Begin();
                }
                stage.Draw(frame, ..FewSkins);
            };

            void Set(bool on)
            {
                // The skins cast only in the view that native does not draw.
                if (shadowed) stage.Casts = on;
                stage.LeavesPalette = on && part == "bone index";
            }
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true,
            shadows: new ShadowSettings { Mode = shadowed ? ShadowMode.ShadowMap : ShadowMode.Blob });
        Assert.Equal(part != "dropped", refused);
        CheckValidation(device);
    }

    // The skinned fixtures that draw without a casting skin, each on a device of its own.
    [NativeRendererCandidateTheory]
    [InlineData(nameof(Render3DSkinnedManyDrawsGpuTests.LastOfManySkinnedDraws_StillRenders))]
    [InlineData(nameof(Render3DSkinnedManyDrawsGpuTests.SecondMesh_AfterAFirstMeshDraw_StillRenders))]
    [InlineData(nameof(Render3DSkinnedMatchViewportGpuTests.SkinnedWithReflectedBones_StillRasterizes))]
    [InlineData(nameof(Render3DSkinnedMatchViewportGpuTests.SkinnedRendersUnderMatchViewport_LikeRigid))]
    [InlineData(nameof(Render3DSkinnedMultiInstanceGpuTests.TwoInstancesOfSameMesh_EachReadsItsOwnBonePalette))]
    [InlineData(nameof(Render3DSkinnedSlotIsolationGpuTests.EachDrawReadsItsOwnBoneSlot_NotTheFirst))]
    [InlineData(nameof(SkinnedLimbGpuTests.Limb_BuildsUpdatesDrawsAndUnloadsOnDispose))]
    [InlineData(nameof(Render3DGpuSkinningGpuTests.MultiInstance_SameMesh_FlagOn))]
    [InlineData(nameof(Render3DGpuSkinningGpuTests.CpuVsGpu_BentPose_Parity_AndBonesMatter))]
    [InlineData(nameof(Render3DGpuSkinningGpuTests.RestPoseIdentity_GpuMatchesCpu))]
    [InlineData(nameof(Render3DGpuSkinningGpuTests.TexturedSkinned_CpuVsGpu_Parity))]
    [InlineData(nameof(Render3DGpuSkinningGpuTests.NormalRoughnessSkinned_CpuVsGpu_Parity))]
    [InlineData(nameof(Render3DSkinnedGpuTests.SkinnedTube_Renders_AndBendingDeformsIt))]
    [InlineData("tube under a ground decal")]
    [InlineData("tube under a ground decal on the CPU")]
    [InlineData("opted out under a shadow map")]
    [InlineData("opted out under a shadow map on the CPU")]
    [InlineData("complementary garment")]
    [InlineData("complementary garment on the CPU")]
    [InlineData("posed garment")]
    [InlineData("posed garment on the CPU")]
    [InlineData("moving body")]
    [InlineData("moving body on the CPU")]
    [InlineData("moving body and origin")]
    [InlineData("moving body and origin on the CPU")]
    [InlineData("key on another mesh")]
    [InlineData("key on another mesh on the CPU")]
    [InlineData("moving garment")]
    [InlineData("moving garment on the CPU")]
    public void SkinnedFixturesHoldOnNative(string fixture)
    {
        bool gpuSkinning = !fixture.EndsWith("on the CPU", StringComparison.Ordinal);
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
            nameof(Render3DGpuSkinningGpuTests.CpuVsGpu_BentPose_Parity_AndBonesMatter) =>
                new Render3DGpuSkinningGpuTests().CpuVsGpu_BentPose_Parity_AndBonesMatter,
            nameof(Render3DGpuSkinningGpuTests.RestPoseIdentity_GpuMatchesCpu) =>
                new Render3DGpuSkinningGpuTests().RestPoseIdentity_GpuMatchesCpu,
            nameof(Render3DGpuSkinningGpuTests.TexturedSkinned_CpuVsGpu_Parity) =>
                new Render3DGpuSkinningGpuTests().TexturedSkinned_CpuVsGpu_Parity,
            nameof(Render3DGpuSkinningGpuTests.NormalRoughnessSkinned_CpuVsGpu_Parity) =>
                new Render3DGpuSkinningGpuTests().NormalRoughnessSkinned_CpuVsGpu_Parity,
            nameof(Render3DSkinnedGpuTests.SkinnedTube_Renders_AndBendingDeformsIt) =>
                new Render3DSkinnedGpuTests().SkinnedTube_Renders_AndBendingDeformsIt,
            "tube under a ground decal on the CPU" =>
                new GroundDecalDynamicRejectGpuTests().CpuSkinned_tube_is_not_painted_by_ground_decal_while_ground_is,
            "tube under a ground decal" =>
                new GroundDecalDynamicRejectGpuTests().GpuSkinned_tube_is_not_painted_by_ground_decal,
            "opted out under a shadow map" or "opted out under a shadow map on the CPU" =>
                () => new SkinnedFrustumCullingGpuTests()
                    .OffCameraOptedOutSkinnedDraw_InsideTheShadowVolume_IsFullyCulledAndWritesNoShadow(gpuSkinning),
            "complementary garment" or "complementary garment on the CPU" =>
                () => Garment(tests => tests.Complementary_coverage_partitions_the_solid_garment(gpuSkinning)),
            "posed garment" or "posed garment on the CPU" =>
                () => Garment(tests => tests.Posed_garment_on_host_matches_independent_skinned_controls(gpuSkinning)),
            "moving body" or "moving body on the CPU" => () => new SkinnedMotionGpuTests()
                .AKeyedBodyReportsItsPoseAndPlacementMotionAndAnUnkeyedOneOnlyTheCameras(gpuSkinning),
            "moving body and origin" or "moving body and origin on the CPU" => () => new SkinnedMotionGpuEdgeTests()
                .SkinnedMotionHoldsAcrossARenderOriginThatStepsBetweenTheFrames(gpuSkinning),
            "key on another mesh" or "key on another mesh on the CPU" => () => new SkinnedMotionGpuEdgeTests()
                .AKeyThatMovesToAMeshWithAnotherBoneCountReadsCameraOnlyMotionFromItsOwnSkin(gpuSkinning),
            "moving garment" or "moving garment on the CPU" =>
                () => Garment(tests => tests.Dissolve_motion_varyings_preserve_pose_and_model_motion(gpuSkinning)),
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        };
        // Every limb brings a motion key of its own, so the packets of two limbs differ until it is unloaded.
        SkinnedFixturePreview.HoldOnNative(fixture, run, output,
            ownDigestShots: fixture == nameof(SkinnedLimbGpuTests.Limb_BuildsUpdatesDrawsAndUnloadsOnDispose) ? [0] : []);

        void Garment(Action<SkinnedAttachmentSetGoldenTests> draw)
        {
            // MoltenVK leaves stale memory where a discarded fragment is a pixel's only one, with either renderer.
            using var scene = new SkinnedAttachmentGpuScene { Backdrop = true };
            draw(new SkinnedAttachmentSetGoldenTests(scene, output));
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
        // 480 vertices, so eight skins fit a first deformed stream and nine do not.
        readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.3f, 1.7f, 23, 20, 4, Axis.Y);
        readonly SkinnedMeshHandle _plain, _mapped, _part, _displaced, _odd, _unposable;

        internal Stage(Scene3D scene, string row)
        {
            _scene = scene;
            _origin = row == "far_origin" ? FarOrigin : Vector3.Zero;
            _lit = row is "lights" or "combined" or "refused" or "dropped";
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
            _odd = scene.LoadSkinnedMesh(Edit((ref SkinnedVertex vertex, int index) => Odd(ref vertex, index % 8)));
            _unposable = scene.LoadSkinnedMesh(Edit((ref SkinnedVertex vertex, int index) =>
            {
                if (index >= UnposableVertex) vertex.BoneIndices.W = SkinningMath.MaxBonesPerDraw;
            }));
        }

        const int UnposableVertex = 7;

        delegate void VertexEdit(ref SkinnedVertex vertex, int index);

        SkinnedGltfMesh Edit(VertexEdit edit)
        {
            var vertices = (SkinnedVertex[])_tube.Vertices.Clone();
            for (int i = 0; i < vertices.Length; i++) edit(ref vertices[i], i);
            return new(vertices, _tube.Indices32, _tube.InverseBind, _tube.RestPose);
        }

        // Every vertex the deform treats on its own. Only the CPU arm defines a bone past the mesh's own.
        static void Odd(ref SkinnedVertex vertex, int kind)
        {
            switch (kind)
            {
                case 0: (vertex.BoneIndices, vertex.BoneWeights) = (new(500f), Vector4.Zero); break;
                case 1: vertex.BoneWeights *= 1.7f; break;
                case 2: vertex.Tangent = Vector4.Zero; break;
                case 3: (vertex.BoneIndices, vertex.BoneWeights) = (new(0f, 3f, 100f, 127f), new(.3f, .4f, .2f, .1f)); break;
                case 4: vertex.BoneIndices += new Vector4(.75f); break;
                case 5: (vertex.BoneIndices, vertex.BoneWeights) = (Vector4.One, Vector4.UnitX); break;
            }
        }

        // The second bone flattens what it moves and the third mirrors it.
        Matrix4x4[] OddPose(float radians)
        {
            var pose = MotionTestScene.Bent(_tube, radians);
            pose[1] = Matrix4x4.CreateScale(0f) * pose[1];
            pose[2] = Matrix4x4.CreateScale(-1f, 1f, 1f) * pose[2];
            return pose;
        }

        internal bool Casts { private get; set; }

        internal bool LeavesPalette { private get; set; }

        internal void AssertRefused(NativeRendererException refusal)
        {
            Assert.Equal(NativeRendererRefusal.SkinBoneIndex, refusal.Reason);
            Assert.Equal((uint)UnposableVertex, refusal.DescriptorValue);
            Assert.Equal((ulong)SkinningMath.MaxBonesPerDraw, refusal.Expected);
            Assert.Equal(NativeSceneAssets.SkinKey(_unposable), refusal.Actual);
        }

        internal void Draw(int frame, Range skins)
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

        internal void DrawSkins(int frame, Range skins)
        {
            for (int i = skins.Start.Value; i < skins.End.Value; i++)
            {
                var skin = new SkinnedInstanceDraw(_plain, Matrix4x4.CreateRotationY(i * .7f) * Matrix4x4.CreateTranslation(Spot(i, frame)))
                {
                    Tint = new Color(.9f - i % 3 * .3f, .3f + i % 4 * .2f, .2f + i % 5 * .17f),
                    Material = new Material(new Color(.05f * (i % 2), 0f, .1f), .4f, 24f), CastsShadows = Casts,
                    Motion = i % 3 == 0 ? MotionKey.From((ulong)i + 1) : MotionKey.None,
                };
                bool odd = i % 8 == 7 && !_scene.UseGpuSkinning;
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
                    _ when odd => skin with { Mesh = _odd },
                    _ => skin,
                };
                float bend = i % 8 < 2 ? .12f * frame : .1f * i + .09f * frame;
                _scene.DrawSkinned(skin, odd ? OddPose(bend) : MotionTestScene.Bent(_tube, bend));
            }
            if (LeavesPalette)
                _scene.DrawSkinned(new SkinnedInstanceDraw(_unposable, Matrix4x4.CreateTranslation(Spot(0, frame))), _tube.RestPose);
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
