using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>Contracts for cascade selection, filtering, and the plain depth fragment.</summary>
    public sealed class ShadowShaderContractTests
    {
        // The exact bounds test the receiver applies to a cascade-local depth. Both ends, in the CPU mirror's order.
        const string DepthBoundsGlsl = "z < 0.0 || z > 1.0";

        [Fact]
        public void ProjectCascade_RejectsBothDepthBounds_MatchingSelectCascade()
        {
            Assert.Contains(DepthBoundsGlsl, ShaderSources.LightingCommonGlsl, StringComparison.Ordinal);
        }

        [Fact]
        public void SelectCascade_RejectsAReceiverInFrontOfTheNearPlane_AndFallsOutward()
        {
            // Two concentric cascades. A point on the light axis just up-light of the near cascade's near plane has
            // valid UV in that cascade (it is dead centre of the map) but negative depth, so the tight cascade must
            // decline it and the wider one must take it. This is the case the GPU predicate above has to agree on.
            Vector3 light = Vector3.Normalize(new Vector3(0.3f, -0.5f, 0.81f));
            var focus = new Vector3(2f, 1f, -4f);
            const float r0 = 10f, r1 = 40f;
            var mats = new[]
            {
                ShadowMapMath.BuildLightViewProj(light, focus, r0, 2048),
                ShadowMapMath.BuildLightViewProj(light, focus, r1, 2048),
            };

            // 2*r0 up-light of the focus is exactly cascade 0's near plane, so a little further is in front of it.
            Vector3 inFront = focus - light * (2f * r0 + 3f);
            Assert.True(ClipZ(mats[0], inFront) < 0f, "probe is not actually in front of cascade 0's near plane");
            Assert.InRange(ClipZ(mats[1], inFront), 0f, 1f);
            Assert.Equal(1, ShadowMapMath.SelectCascade(mats, 2, inFront));

            // The same point pulled back INSIDE cascade 0's depth range does select cascade 0, so the rejection above
            // is the depth bound doing its job and not the UV margin.
            Vector3 inside = focus - light * (2f * r0 - 3f);
            Assert.InRange(ClipZ(mats[0], inside), 0f, 1f);
            Assert.Equal(0, ShadowMapMath.SelectCascade(mats, 2, inside));
        }

        [Theory]
        [InlineData("shadow.cascade")]
        [InlineData("shadow.cascade-skinned")]
        public void PlainDepthDoesNotDiscard(string id)
        {
            Assert.DoesNotContain("discard", Render3DShaderBundle.Get(id).Fragment.Hlsl, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(-2.5f, 0f)]
        [InlineData(-0.001f, 0f)]
        [InlineData(0f, 0f)]
        [InlineData(0.42f, 0.42f)]
        [InlineData(1f, 1f)]
        public void PancakeDepth_ClampsBelowZeroOnly(float clipDepth, float expected)
        {
            Assert.Equal(expected, ShadowMapMath.PancakeDepth(clipDepth), 6);
        }

        [Fact]
        public void TheCascadeFilter_WeightsTheSharedFootprintAndDividesByNine()
        {
            string filter = ShaderSources.CascadeShadowFilterGlsl;
            Assert.Contains("vec4 wx = vec4(1.0 - f.x, 1.0, 1.0, f.x);", filter, StringComparison.Ordinal);
            Assert.Contains("vec4 wy = vec4(1.0 - f.y, 1.0, 1.0, f.y);", filter, StringComparison.Ordinal);
            Assert.Contains("lit += ((depth <= d) ? 1.0 : 0.0) * wx[x] * wy[y];", filter, StringComparison.Ordinal);
            Assert.Contains("return lit / 9.0;", filter, StringComparison.Ordinal);
            Assert.Contains("luv = clamp(luv, vec2(halfTexel), vec2(1.0 - halfTexel));", filter, StringComparison.Ordinal);
            Assert.Contains(filter, ShaderSources.LightingCommonGlsl, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(0.25f)]
        [InlineData(0.5f)]
        [InlineData(0.75f)]
        public void TheFootprintWeights_AreOneMinusF_One_One_F_AndSumToNine(float f)
        {
            float[] w = ShadowFilterOracle.Weights(f);
            Assert.Equal(new[] { 1f - f, 1f, 1f, f }, w);
            float total = 0f;
            foreach (float wy in w)
                foreach (float wx in w)
                    total += wx * wy;
            Assert.Equal(9f, total);
        }

        // On a texel centre the fraction is zero, the fourth texel carries no weight and the footprint is the old 3x3
        // point kernel exactly, at the column borders too. Off a centre the point kernel is a step and the oracle is
        // not, which is the staircase the bilinear filter removes.
        [Fact]
        public void ThePointFilter_MatchesTheOracleOnCentresAndMissesItOffThem()
        {
            float[] atlas = ShadowFilterOracle.Atlas();
            int centres = 0;
            var missedCascades = new bool[ShadowFilterOracle.Count];
            foreach (ShadowFilterCase c in ShadowFilterOracle.Cases())
            {
                if (c.Blend) continue;
                float point = ShadowFilterOracle.PointFilter(atlas, c.Cascade, c.Uv, c.Depth);
                float filter = ShadowFilterOracle.Filter(atlas, c.Cascade, c.Uv, c.Depth);
                float tx = c.Uv.X * ShadowFilterOracle.Resolution - 0.5f;
                float ty = c.Uv.Y * ShadowFilterOracle.Resolution - 0.5f;
                if (tx == MathF.Floor(tx) && ty == MathF.Floor(ty))
                {
                    centres++;
                    Assert.True(point == filter, $"{c.Name}: point {point} differs from the oracle {filter} on a centre.");
                }
                else if (point != filter)
                {
                    missedCascades[c.Cascade] = true;
                }
            }
            Assert.True(centres >= ShadowFilterOracle.Count * 3, $"Only {centres} centre cases.");
            Assert.All(missedCascades, Assert.True);
        }

        [Fact]
        public void TheEqualDepthCases_LandOnAnEqualStoredTexelThatCountsAsLit()
        {
            float[] atlas = ShadowFilterOracle.Atlas();
            ShadowFilterCase[] cases = ShadowFilterOracle.Cases()
                .Where(c => c.Name.Contains("equal to stored", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(cases);
            foreach (ShadowFilterCase c in cases)
            {
                float equal = ShadowFilterOracle.Filter(atlas, c.Cascade, c.Uv, c.Depth);
                float above = ShadowFilterOracle.Filter(atlas, c.Cascade, c.Uv, MathF.BitIncrement(c.Depth));
                Assert.True(equal > above, $"{c.Name}: no weighted texel holds exactly {c.Depth}.");
            }
        }

        static float ClipZ(in Matrix4x4 mat, Vector3 p)
        {
            Vector4 lc = Vector4.Transform(new Vector4(p, 1f), mat);
            return lc.Z / lc.W;
        }
    }
}
