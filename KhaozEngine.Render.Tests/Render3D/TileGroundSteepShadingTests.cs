using System.Text.RegularExpressions;
using System;
using System.Numerics;
using KhaozEngine.Native;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>The slope-aware half of the tile-ground params block: where the Triplanar vector and the SteepBand
    /// entries land, what they hold, the checks a companion must pass to be packed, and the GLSL declarations the
    /// packing has to agree with. Headless.</summary>
    public class TileGroundSteepShadingTests
    {
        static TileGroundLayerImage Layer(TileGroundSteepLayer? steep = null) =>
            new() { AlbedoRgba = new byte[4], Tint = Color.White, TilesPerMetre = 0.5f, Steep = steep };

        static float Cos(float degrees) => MathF.Cos(degrees * (MathF.PI / 180f));

        static uint PortableCosBits(float degrees) =>
            BitConverter.SingleToUInt32Bits(PortableMath.Cos(degrees * (MathF.PI / 180f)));

        [Fact]
        public void The_block_is_two_material_arrays_and_two_globals()
        {
            Assert.Equal((2 * TileGroundMaterialConfig.MaxMaterials + 2) * 16, (int)TileGroundMaterialConfig.ParamsBytes);
            Assert.Equal(2080u, TileGroundMaterialConfig.ParamsBytes);
            Assert.Equal(64, TileGroundMaterialConfig.MiscIndex);
            Assert.Equal(65, TileGroundMaterialConfig.TriplanarIndex);
            Assert.Equal(66, TileGroundMaterialConfig.SteepBandIndex);
            Assert.Equal(
                (int)TileGroundMaterialConfig.ParamsBytes / 16,
                TileGroundMaterialConfig.SteepBandIndex + TileGroundMaterialConfig.MaxMaterials);
        }

        [Fact]
        public void Triplanar_packs_the_engine_thresholds_as_cosines()
        {
            Vector4[] tail = TileGroundMaterialConfig.BuildParams(new[] { Layer() }, 0.15f);

            Vector4 t = tail[TileGroundMaterialConfig.TriplanarIndex];
            Assert.Equal(TileGroundSteepShading.TriplanarParams, t);
            Assert.Equal(Cos(45f), t.X, 6);
            Assert.Equal(Cos(60f), t.Y, 6);
            Assert.Equal(4f, t.Z);
            Assert.Equal(0f, t.W);
            Assert.True(t.Y < t.X, "smoothstep's edges have to rise, so cos(full) must sit below cos(start).");
            Assert.True(TileGroundSteepShading.TriplanarStartDegrees < TileGroundSteepShading.TriplanarFullDegrees);
        }

        [Fact]
        public void A_companion_packs_its_slot_plus_one_and_its_band_low_edge_first()
        {
            var layers = new[]
            {
                Layer(new TileGroundSteepLayer { CompanionSlot = 2, FromDegrees = 40f, ToDegrees = 55f }),
                Layer(),
                Layer(),
            };

            Vector4[] tail = TileGroundMaterialConfig.BuildParams(layers, 0.15f);

            Vector4 band = tail[TileGroundMaterialConfig.SteepBandIndex];
            Assert.Equal(3f, band.X);
            Assert.Equal(Cos(55f), band.Y, 6);
            Assert.Equal(Cos(40f), band.Z, 6);
            Assert.Equal(0f, band.W);
            Assert.True(band.Y < band.Z);
        }

        [NativeFact]
        public void Triplanar_and_steep_band_pack_portable_cosines()
        {
            var layers = new[]
            {
                Layer(new TileGroundSteepLayer { CompanionSlot = 1, FromDegrees = 40f, ToDegrees = 55f }),
                Layer(),
            };

            Vector4[] tail = TileGroundMaterialConfig.BuildParams(layers, 0.15f);

            Vector4 triplanar = tail[TileGroundMaterialConfig.TriplanarIndex];
            Vector4 band = tail[TileGroundMaterialConfig.SteepBandIndex];
            Assert.Equal(PortableCosBits(TileGroundSteepShading.TriplanarStartDegrees), BitConverter.SingleToUInt32Bits(triplanar.X));
            Assert.Equal(PortableCosBits(TileGroundSteepShading.TriplanarFullDegrees), BitConverter.SingleToUInt32Bits(triplanar.Y));
            Assert.Equal(PortableCosBits(55f), BitConverter.SingleToUInt32Bits(band.Y));
            Assert.Equal(PortableCosBits(40f), BitConverter.SingleToUInt32Bits(band.Z));
        }

        [Fact]
        public void A_layer_with_no_companion_and_every_unfilled_slot_pack_zero()
        {
            var layers = new[]
            {
                Layer(new TileGroundSteepLayer { CompanionSlot = 1, FromDegrees = 30f, ToDegrees = 70f }),
                Layer(),
            };

            Vector4[] tail = TileGroundMaterialConfig.BuildParams(layers, 0.15f);

            Assert.NotEqual(Vector4.Zero, tail[TileGroundMaterialConfig.SteepBandIndex]);
            for (int i = 1; i < TileGroundMaterialConfig.MaxMaterials; i++)
                Assert.Equal(Vector4.Zero, tail[TileGroundMaterialConfig.SteepBandIndex + i]);
            Assert.Equal(Vector4.Zero, TileGroundSteepShading.SteepBand(null));
        }

        [Fact]
        public void Adding_a_companion_leaves_the_tint_and_misc_entries_where_they_were()
        {
            var plain = new[] { Layer(), Layer() };
            var steep = new[] { Layer(new TileGroundSteepLayer { CompanionSlot = 1, FromDegrees = 40f, ToDegrees = 55f }), Layer() };

            Vector4[] a = TileGroundMaterialConfig.BuildParams(plain, 0.3f);
            Vector4[] b = TileGroundMaterialConfig.BuildParams(steep, 0.3f);

            for (int i = 0; i <= TileGroundMaterialConfig.TriplanarIndex; i++) Assert.Equal(a[i], b[i]);
        }

        [Fact]
        public void A_companion_naming_its_own_layer_is_refused()
        {
            var layers = new[] { Layer(new TileGroundSteepLayer { CompanionSlot = 0, FromDegrees = 40f, ToDegrees = 55f }), Layer() };
            var ex = Assert.Throws<TileGroundSteepArgumentException>(() => TileGroundMaterialConfig.BuildParams(layers, 0.15f));
            Assert.Equal("layers", ex.ParamName);
            Assert.Equal(TileGroundSteepRefusal.CompanionIsSelf, ex.Reason);
            Assert.IsAssignableFrom<ArgumentException>(ex);
            Assert.Equal(0, ex.LayerIndex);
            Assert.Equal(0, ex.CompanionSlot);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(2)]
        public void A_companion_outside_the_set_is_refused(int slot)
        {
            var layers = new[] { Layer(new TileGroundSteepLayer { CompanionSlot = slot, FromDegrees = 40f, ToDegrees = 55f }), Layer() };
            var ex = Assert.Throws<TileGroundSteepArgumentException>(() => TileGroundMaterialConfig.BuildParams(layers, 0.15f));
            Assert.Equal("layers", ex.ParamName);
            Assert.Equal(TileGroundSteepRefusal.CompanionOutsideSet, ex.Reason);
            Assert.Equal(0, ex.LayerIndex);
            Assert.Equal(slot, ex.CompanionSlot);
            Assert.Equal(2, ex.LayerCount);
        }

        [Theory]
        [InlineData(0f, 55f)]
        [InlineData(40f, 90f)]
        [InlineData(55f, 40f)]
        [InlineData(50f, 50f)]
        [InlineData(float.NaN, 50f)]
        public void A_band_that_does_not_rise_inside_a_right_angle_is_refused(float from, float to)
        {
            var layers = new[] { Layer(new TileGroundSteepLayer { CompanionSlot = 1, FromDegrees = from, ToDegrees = to }), Layer() };
            var ex = Assert.Throws<TileGroundSteepArgumentException>(() => TileGroundMaterialConfig.BuildParams(layers, 0.15f));
            Assert.Equal("layers", ex.ParamName);
            Assert.Equal(TileGroundSteepRefusal.BandOutsideRightAngle, ex.Reason);
            Assert.Equal(0, ex.LayerIndex);
            Assert.Equal(from, ex.FromDegrees);
            Assert.Equal(to, ex.ToDegrees);
        }

        [Fact]
        public void A_band_whose_ends_pack_to_the_same_cosine_is_refused()
        {
            // Both powers of two keep the angle normal and the cosine close enough to round to one.
            AssertCollapsedBandRefusal(1f / 65536f, 1f / 32768f);

            TileGroundMaterialConfig.BuildParams(
                new[] { Layer(new TileGroundSteepLayer { CompanionSlot = 1, FromDegrees = 40f, ToDegrees = 55f }), Layer() },
                0.15f);
        }

        [NativeFact]
        public void A_band_collapsed_by_portable_cosine_is_refused() =>
            AssertCollapsedBandRefusal(35.00184631347656f, 35.00185012817383f);

        static void AssertCollapsedBandRefusal(float from, float to)
        {
            var layers = new[] { Layer(new TileGroundSteepLayer { CompanionSlot = 1, FromDegrees = from, ToDegrees = to }), Layer() };
            var ex = Assert.Throws<TileGroundSteepArgumentException>(() => TileGroundMaterialConfig.BuildParams(layers, 0.15f));
            Assert.Equal("layers", ex.ParamName);
            Assert.Equal(TileGroundSteepRefusal.BandCosinesNotDistinct, ex.Reason);
            Assert.Equal(0, ex.LayerIndex);
            Assert.Equal(from, ex.FromDegrees);
            Assert.Equal(to, ex.ToDegrees);
        }

        [Fact]
        public void TheCompiledProjectionRenormalisesTheWeightsAfterDroppingFaintTaps()
        {
            string hlsl = Render3DShaderBundle.Get("ground.tile").Fragment.Hlsl;
            Assert.Matches(@"(\w+) = \1 / \(\1\.x \+ \1\.y \+ \1\.z\);", hlsl);
            Assert.Matches(@"if\(.* <= 0\.001\d*f\)\s*\{\s*blend_\w+\[", hlsl);
        }

        [Fact]
        public void TheCompiledCompanionSamplesOneClampedLayer()
        {
            string hlsl = Render3DShaderBundle.Get("ground.tile").Fragment.Hlsl;
            var companion = Regex.Match(hlsl, @"float3 sampleTileWithCompanion_\d+\([^)]*\)\s*\{(?<body>[\s\S]*?)\n\}");
            Assert.True(companion.Success);
            string body = companion.Groups["body"].Value;
            Assert.Matches(@"smoothstep\(\w+\.y, \w+\.z, \w+\)", body);
            Assert.Matches(@"sampleTileMaterial_\d+\(clamp\(int\(\w+ - 0\.5f\), int\(0\), maxSlot_\d+\)", body);
            Assert.DoesNotContain("sampleTileWithCompanion", body);
        }
    }
}
