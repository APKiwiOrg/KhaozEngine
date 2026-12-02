using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    public sealed class MaterialMipBiasShaderContractTests
    {
        public static TheoryData<string, string> CompiledMaterialKeys()
        {
            var bundle = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly);
            var keys = new TheoryData<string, string>();
            foreach (var program in bundle.Programs.Where(p => p.Id is "foliage.lit" or "foliage.lit-motion" or "foliage.prepared-lit" or "foliage.prepared-lit-motion"
                         || p.Id.StartsWith("model.", StringComparison.Ordinal)
                         || p.Id.StartsWith("ground.", StringComparison.Ordinal)))
                keys.Add(program.Id, program.Variant);
            return keys;
        }

        [Fact]
        public void TheCompiledMaterialDiscoveryIncludesExactlyTheFullFoliageVariants()
        {
            var full = BundledFragmentDerivativeTests.FragmentKeys()
                .Where(row => (string)row[0] is "foliage.lit" or "foliage.lit-motion" or "foliage.prepared-lit" or "foliage.prepared-lit-motion")
                .Select(row => ((string)row[0], (string)row[1]));
            var guarded = CompiledMaterialKeys()
                .Where(row => ((string)row[0]).StartsWith("foliage.", StringComparison.Ordinal))
                .Select(row => ((string)row[0], (string)row[1]));

            Assert.Equal(full.Order(), guarded.Order());
        }

        [Theory, MemberData(nameof(CompiledMaterialKeys))]
        public void EveryCompiledMaterialTakesTheScaledGradients(string id, string variant)
        {
            string hlsl = Render3DShaderBundle.Get(id, variant).Fragment.Hlsl;
            var problems = id.StartsWith("ground.", StringComparison.Ordinal)
                ? CompiledGroundProblems(hlsl, id.StartsWith("ground.relief", StringComparison.Ordinal)) : CompiledProblems(hlsl);
            Assert.True(problems.Count == 0, $"{id}/{variant}: {string.Join(", ", problems)}");
        }

        [Theory]
        [InlineData("ddx(uv) * gradientScale", "ddx(uv)")]
        [InlineData("ddy(uv) * gradientScale", "ddy(uv)")]
        [InlineData("materialGradScale(), Albedo", "1.0f, Albedo")]
        [InlineData("materialSample(normal, normalSampler, uv, gradientScale)",
            "normal.Sample(normalSampler, uv)")]
        public void TheCompiledGuardRejectsABypassedBias(string original, string replacement)
        {
            string hlsl = WithoutCompilerSuffixes(Render3DShaderBundle.Get("model.rigid-motion", "visibility4").Fragment.Hlsl);
            Assert.Contains(original, hlsl, StringComparison.Ordinal);
            Assert.NotEmpty(CompiledProblems(hlsl.Replace(original, replacement, StringComparison.Ordinal)));
        }

        static List<string> CompiledGroundProblems(string hlsl, bool surface)
        {
            hlsl = WithoutCompilerSuffixes(hlsl);
            var problems = new List<string>();
            if (!Regex.IsMatch(hlsl, @"float materialGradScale\(\)\s*\{\s*return 1\.0f \+ U\.Params\.w;"))
                problems.Add("gradient scale does not read the frame bias");
            if (!Regex.IsMatch(hlsl, @"float (\w+) = materialGradScale\(\);\s+GroundProjection \w+;\s+\w+\.dx = ddx\(\w+\) \* \1;\s+\w+\.dy = ddy\(\w+\) \* \1;"))
                problems.Add("ground projection does not scale both world derivatives");
            if (!hlsl.Contains("AlbedoArray.SampleGrad(", StringComparison.Ordinal)
                || (surface && !hlsl.Contains("SurfaceArray.SampleGrad(", StringComparison.Ordinal))
                || Regex.IsMatch(hlsl, @"(?:AlbedoArray|NormalArray|SurfaceArray)\.Sample(?:Bias|Level)?\("))
                problems.Add("a ground material samples around the specified gradients");
            return problems;
        }

        static string WithoutCompilerSuffixes(string hlsl) => Regex.Replace(hlsl, @"(?<=\w)_\d+\b", "");

        static List<string> CompiledProblems(string hlsl)
        {
            hlsl = WithoutCompilerSuffixes(hlsl);
            var problems = new List<string>();
            if (!Regex.IsMatch(hlsl, @"float materialGradScale\(\)\s*\{\s*return 1\.0f \+ U\.Params\.w;"))
                problems.Add("gradient scale does not read the frame bias");
            if (!Regex.IsMatch(hlsl, @"return map\.SampleGrad\(samplerState, uv, ddx\(uv\) \* gradientScale, ddy\(uv\) \* gradientScale\);"))
                problems.Add("the material sample does not scale both derivatives");
            if (!Regex.IsMatch(hlsl, @"= sampleLitMaterial\([^,]+, materialGradScale\(\), Albedo, Samp, NormalMap, NormalSamp, RoughnessMap, RoughnessSamp, EmissiveMap, EmissiveSamp\);"))
                problems.Add("the fragment does not pass the bias and all four maps to its material sampler");

            foreach (string map in new[] { "albedo", "normal", "roughness", "emissive" })
            {
                string sampler = map == "albedo" ? "albedoSampler" : map + "Sampler";
                if (!hlsl.Contains($"materialSample({map}, {sampler}, uv, gradientScale)", StringComparison.Ordinal))
                    problems.Add($"{map} omits the scaled sample");
            }
            if (Regex.IsMatch(hlsl, @"\b(?:Albedo|NormalMap|RoughnessMap|EmissiveMap|albedo|normal|roughness|emissive)\.Sample\w*\("))
                problems.Add("a material map samples around the shared gradient path");
            return problems;
        }

        [Fact]
        public void TheBiasReadsTheFrameBlocksFreeParamsLanes()
        {
            // The model taps carry the bias as a gradient scale, never a bias() argument (#1776).
            Assert.Contains("float g = 1.0 + Params.w;", ShaderSources.MaterialLodSampleGlsl, StringComparison.Ordinal);
            Assert.Contains("textureGrad(sampler2D(map, samp), uv, dFdx(uv) * g, dFdy(uv) * g)",
                ShaderSources.MaterialLodSampleGlsl, StringComparison.Ordinal);
            Assert.Contains("1.0 + Params.w", ShaderSources.MaterialLodGradGlsl, StringComparison.Ordinal);
        }
    }
}
