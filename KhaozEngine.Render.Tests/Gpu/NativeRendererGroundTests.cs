using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using KhaozEngine.Tests.Terrain;
using KhaozEngine.Tests.TileWorld;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed partial class NativeRendererGroundTests(ITestOutputHelper output)
{
    internal const string SplatFixture = nameof(GoldenSnapshotTests.Golden3D_SplatShadow);

    [NativeRendererCandidateTheory]
    [InlineData("bloom")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("resolved")]
    [InlineData("occluded")]
    [InlineData("origin")]
    [InlineData("ortho")]
    [InlineData("combined")]
    public void GroundMatchesManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int observed = 0;
        TileGroundStage? stage = null;
        PairedRendererParity.Run(device, "ground_" + row, 224, 144, scene => (stage = new TileGroundStage(scene, row)).Draw, output,
            compareGolden: false, frames: TileGroundStage.Frames, compareEveryFrame: true, compareCascadeUploads: true,
            shadows: Shadows(512), compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                var programs = CompareDraws(managed, native).Select(draw => draw.program).Distinct();
                Assert.Equal(4, programs.Count());
                if (frame == 0) CompareUniforms(native, stage!);
                PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: frame > 0);
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());

                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                Assert.Equal(row is "resolved" or "combined", native.TemporalActive);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row is "occluded" or "combined" ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
            });
        Assert.Equal(TileGroundStage.Frames, observed);
        CheckValidation(device);
    }

    // The ground samples the shadow maps through sets of its own, which outlive the maps they were made with.
    [NativeRendererCandidateTheory]
    [InlineData(256, 512)]
    public void GroundReadsTheShadowMapsOfItsOwnFrame(int small, int large)
    {
        (int Resolution, int Cascades, bool Lit)[] visits =
            [(small, 2, false), (large, 3, false), (large, 3, true), (large, 3, true), (small, 2, true), (small, 2, false)];
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int observed = 0;
        PairedRendererParity.Run(device, "ground_shadow_maps", 224, 144, scene =>
        {
            var stage = new TileGroundStage(scene, "maps");
            return frame =>
            {
                // A layout is taken by the frame that begins after its request.
                if (frame + 1 < visits.Length) scene.RequestShadowMapLayout(visits[frame + 1].Resolution, visits[frame + 1].Cascades);
                stage.Draw(frame, visits[frame].Lit);
            };
        }, output, compareGolden: false, frames: visits.Length, compareEveryFrame: true, compareCascadeUploads: true, shadows: Shadows(small),
            compareBeforePixels: (managed, native, _) =>
            {
                var visit = visits[observed++];
                CompareDraws(managed, native);
                Assert.Equal(visit.Cascades, native.LastShadowPassDiagnostics.CascadeCount);
                // Point maps are asked for by the lights of the frame before.
                Assert.Equal(visit.Lit && visits[observed - 2].Lit ? 2 : 0, native.PointShadowedLights);
            });
        Assert.Equal(visits.Length, observed);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("relief", 20, 12, 8, 16)]
    [InlineData("relief", 32, 32, 1, 1)]
    [InlineData("splat", 20, 12, 20, 12)]
    public void EveryLevelOfEveryGroundLayerEqualsManaged(string family, int width, int height, int surfaceWidth, int surfaceHeight)
    {
        const int layers = SplatMaterialConfig.LayerCount;
        var noise = new Random(7);
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var outputs = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        using var scene = new Scene3D(device, outputs, renderer: RendererKind.Native);
        using var control = new Scene3D(device, outputs, renderer: RendererKind.Managed);
        var (material, managed) = family == "splat" ? LoadSplat() : LoadRelief();

        foreach (var (part, across, down) in new[] { (NativeSceneAssets.GroundPart.Albedo, width, height),
                     (NativeSceneAssets.GroundPart.Surface, surfaceWidth, surfaceHeight) })
        {
            var array = managed(part == NativeSceneAssets.GroundPart.Surface);
            var sizes = Enumerable.Range(0, (int)array.MipLevels).Select(level => (Width: Math.Max(1, across >> level), Height: Math.Max(1, down >> level))).ToArray();
            var actual = new byte[layers * sizes.Sum(size => size.Width * size.Height * 4)];
            scene.ReadNativeGround(material, part, actual);
            int at = 0;
            for (uint layer = 0; layer < layers; layer++)
                for (uint level = 0; level < sizes.Length; level++)
                {
                    var expected = GpuReadback.ToRgbaMip(device, array, level, layer, sizes[level].Width, sizes[level].Height);
                    Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan(at, expected.Length)), $"{part} layer {layer} level {level} differs");
                    at += expected.Length;
                }
            Assert.Equal(actual.Length, at);
        }
        CheckValidation(device);

        (GroundSlot, Func<bool, IGpuTexture>) LoadRelief()
        {
            var images = Enumerable.Range(0, layers).Select(_ => new TileGroundLayerImage
            {
                AlbedoRgba = Noise(width, height), SurfaceRgba = Noise(surfaceWidth, surfaceHeight), NormalMapped = true,
            }).ToArray();
            var loaded = scene.LoadTileGroundMaterial(width, height, images, surfaceWidth, surfaceHeight);
            var expected = control.LoadTileGroundMaterial(width, height, images, surfaceWidth, surfaceHeight);
            return (new(loaded.ListIndex, Splat: false), surface => control.TileGroundArrayForTests(expected, surface));
        }

        (GroundSlot, Func<bool, IGpuTexture>) LoadSplat()
        {
            var images = Enumerable.Range(0, layers).Select(_ => new SplatLayerImage
                { AlbedoRgba = Noise(width, height), NormalRgba = Noise(surfaceWidth, surfaceHeight) }).ToArray();
            var loaded = scene.LoadSplatMaterial(width, height, images);
            var expected = control.LoadSplatMaterial(width, height, images);
            return (new(loaded.ListIndex, Splat: true), normals => control.SplatArrayForTests(expected, normals));
        }

        byte[] Noise(int across, int down)
        {
            var texels = new byte[across * down * 4];
            noise.NextBytes(texels);
            return texels;
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("tile world from the south east")]
    [InlineData("tile world from above")]
    [InlineData("tile world with checkers")]
    [InlineData("tile world with a river")]
    [InlineData("steep wall")]
    [InlineData("slot lanes")]
    [InlineData("slot lanes of a relief set")]
    [InlineData("single layer")]
    [InlineData("feathered overlay")]
    [InlineData("normal map")]
    [InlineData("height blend")]
    [InlineData("relief set without maps")]
    [InlineData("feather breakup")]
    [InlineData("hex tiling by offset")]
    [InlineData("hex tiling by rotation")]
    [InlineData("overlay cuts")]
    [InlineData("many lights")]
    [InlineData("forest over coarse ground")]
    [InlineData("water over uneven ground")]
    [InlineData(SplatFixture)]
    [InlineData("terrain from above")]
    [InlineData("terrain at a distance")]
    [InlineData("terrain in its colours")]
    [InlineData("terrain at a grazing angle")]
    [InlineData("terrain with its own sampler")]
    [InlineData("terrain layers before post")]
    [InlineData("terrain that casts")]
    public void GroundFixturesHoldOnNative(string fixture)
    {
        var (world, relief) = (new GoldenTileWorldTests(), new TileGroundReliefGoldenTests(output));
        SkinnedFixturePreview.HoldOnNative("ground_" + fixture.Replace(' ', '_'), fixture switch
        {
            "tile world from the south east" => world.Golden3D_TileWorld_Greybox,
            "tile world from above" => world.Golden3D_TileWorld_TopDown,
            "tile world with checkers" => world.Golden3D_TileWorld_Textured,
            "tile world with a river" => world.Golden3D_TileWorld_River,
            "steep wall" => SteepWall,
            "slot lanes" => () => new TileGroundMaterialGpuTests(output).Four_slot_lanes_each_select_the_layer_their_own_vertex_field_names(relief: false),
            "slot lanes of a relief set" => () => new TileGroundMaterialGpuTests(output)
                .Four_slot_lanes_each_select_the_layer_their_own_vertex_field_names(relief: true),
            "single layer" => new TileGroundMaterialGpuTests(output).A_slot_past_a_single_flat_layer_clamps_to_that_layer,
            "feathered overlay" => new TileOverlayFeatherGpuTests(output).The_authored_mesh_blends_at_the_edge_but_retains_its_opaque_center,
            "normal map" => relief.A_normal_map_tilts_the_lit_ground_along_its_projection_axes_Golden,
            "height blend" => relief.The_higher_surface_wins_where_materials_meet_Golden,
            "relief set without maps" => relief.A_mapless_material_in_a_relief_set_draws_as_the_plain_set_draws_it_Golden,
            "feather breakup" => relief.Breakup_wanders_a_feathered_edge_inward_and_keeps_its_ends_Golden,
            "hex tiling by offset" => () => relief.Hex_tiling_breaks_a_visible_repeat_Golden(TileGroundAntiTiling.Offset),
            "hex tiling by rotation" => () => relief.Hex_tiling_breaks_a_visible_repeat_Golden(TileGroundAntiTiling.Rotate),
            "overlay cuts" => relief.An_overlay_cut_at_any_rotation_lights_its_normal_map_as_the_whole_tile_does_Golden,
            "many lights" => ManyLights,
            "forest over coarse ground" => Forest,
            "water over uneven ground" => Shores,
            SplatFixture => new GoldenSnapshotTests(output).Golden3D_SplatShadow,
            "terrain from above" => new SplatTerrainGridGoldenTests().SplatTerrainNearGolden_GridMatchesReference,
            "terrain at a distance" => new SplatTerrainGridGoldenTests().SplatTerrainDistanceGolden_GridMatchesReference,
            "terrain in its colours" => TerrainColours,
            "terrain at a grazing angle" => new SplatTerrainDistanceGoldenTests(output)
                .SplatTerrainDistanceGoldenIsTexturedAndLitAtGrazingDistance,
            "terrain with its own sampler" => new TerrainSamplerOverrideGpuTests().SplatMaterialWithSamplerOverrideRendersTextured,
            "terrain layers before post" => TerrainLayers,
            "terrain that casts" => new TerrainShadowCastingGpuTests(output).Terrain_casts_only_when_the_scene_opts_in,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);

        void TerrainColours()
        {
            new SplatTerrainGoldenTests(output).SplatTerrainGoldenIsTexturedNotWhite();
            new TexturedTerrainRenderGpuTests().TexturedTerrainRendersLitAndTextured();
        }

        static void TerrainLayers()
        {
            var tests = new SplatRenderGpuTests();
            tests.SplatTerrainReadsTheGrassAndImplicitSnowLayers(implicitSnow: false);
            tests.SplatTerrainReadsTheGrassAndImplicitSnowLayers(implicitSnow: true);
        }

        static void SteepWall()
        {
            var tests = new SteepWallGoldenTests(new SteepWallGoldenTests.Shot());
            tests.Golden3D_TileWorld_SteepWall();
            tests.The_wall_face_renders_its_steep_companion();
            tests.The_wall_face_is_not_streaked();
        }

        void Forest()
        {
            using var forest = new TileWorldPropHlodGpuScene();
            var tests = new TileWorldPropHlodGpuTests(forest, output);
            tests.Forest_keeps_exact_boundary_coverage_shadows_draw_collapse_and_coarse_ground();
            tests.Aged_shared_scene_matches_a_fresh_scene_at_lod0();
        }

        // The comparison with the distant block captures every topology of the fixture first.
        void Shores()
        {
            new TileWorldWaterOpticsSaddleGpuTests().SaddleBankRetainsTheAuthoredSoftShoreline();
            using var topologies = new TileWorldWaterTopologyScene();
            new TileWorldWaterOpticsTopologyGpuTests(topologies, output).DistantOriginReducesToTheNearImageAndDepths();
        }

        static void ManyLights()
        {
            using var scene = new ManyPointLightsScene();
            var tests = new ManyPointLightsGpuTests(scene);
            foreach (var surface in new[] { ManyPointLightsScene.Surface.TileGround, ManyPointLightsScene.Surface.SplatTerrain })
            {
                tests.Every_other_receiver_keeps_its_only_contributing_light_when_it_is_queued_last(surface);
                tests.Perspective_clusters_preserve_receivers_during_orbit_and_near_plane_motion(surface);
            }
        }
    }

    // These keep no picture, so they hold native by their own assertions.
    [NativeRendererCandidateTheory]
    [InlineData("albedo levels")]
    [InlineData("chunk sink")]
    [InlineData("blobs of props")]
    [InlineData("unload after the scene")]
    public void TerrainFixturesWithoutAPictureHoldOnNative(string fixture)
    {
        Assert.Empty(SkinnedFixturePreview.Trace(RendererKind.Native, fixture switch
        {
            "albedo levels" => new SplatAlbedoMipReadbackGpuTests(output).HighMipOfSplatAlbedoIsARealBlurredDownsample,
            "chunk sink" => ChunkSink,
            "blobs of props" => Blobs,
            "unload after the scene" => new SplatRenderGpuTests().UnloadSplatMaterial_AfterSceneDisposed_IsSafeNoOp,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }));

        static void ChunkSink()
        {
            var tests = new Scene3DChunkSinkDisposeGpuTests();
            tests.Dispose_unloads_every_loaded_chunk_mesh();
            tests.Dispose_is_idempotent();
            tests.Dispose_keeps_the_caller_owned_material_by_default();
            tests.Dispose_frees_the_material_when_ownsMaterial_is_set();
        }

        static void Blobs()
        {
            var tests = new PropBlobShadowGpuTests();
            tests.DrawProps_registers_no_blob_at_the_default_Off_tier();
            tests.DrawProps_registers_a_blob_once_the_resolved_tier_is_Blob();
            tests.DrawProps_with_no_blob_table_registers_nothing_even_at_Blob_tier();
            tests.Sink_Draw_registers_no_blob_once_the_cluster_has_swapped_to_its_merged_hlod_mesh();
            tests.Sink_Draw_registers_blobs_for_individual_props_before_the_hlod_swap();
        }
    }

    static ShadowSettings Shadows(int resolution) => new()
    {
        Mode = ShadowMode.ShadowMap, ShadowMapResolution = resolution, ShadowCascadeCount = 2,
        PointShadows = new PointShadowSettings { FaceResolution = 64 },
    };

    /// <summary>The ground runs native recorded, after holding them to the ones managed draws.</summary>
    internal static khaoz_render_ground_draw[] CompareDraws(Scene3D managed, Scene3D native)
    {
        const uint kind = (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS;
        var actual = new khaoz_render_ground_draw[native.CopyNativeRecordedDiagnostics(kind, []) / Marshal.SizeOf<khaoz_render_ground_draw>()];
        native.CopyNativeRecordedDiagnostics(kind, MemoryMarshal.AsBytes(actual.AsSpan()));
        Assert.NotEmpty(actual);
        Assert.Equal(managed.GroundDrawsForTests().Select(draw => (draw.Mesh, draw.Material, Program(draw.Program), (uint)draw.Instances)),
            actual.Select(draw => (draw.mesh_key, draw.material_key, draw.program, draw.instance_count)));
        return actual;

        static uint Program(TileGroundProgram? tile) =>
            tile is { } program ? (uint)program + 1 : (uint)khaoz_assets_program.KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT;
    }

    static void CompareUniforms(Scene3D native, TileGroundStage stage)
    {
        foreach (var (material, uniforms) in stage.Uniforms)
        {
            var expected = MemoryMarshal.AsBytes(uniforms.AsSpan()).ToArray();
            var actual = new byte[expected.Length];
            native.ReadNativeGround(material, NativeSceneAssets.GroundPart.Uniforms, actual);
            Assert.Equal(expected, actual);
        }
    }
}
