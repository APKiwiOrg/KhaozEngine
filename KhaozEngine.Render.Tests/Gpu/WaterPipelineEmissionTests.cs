using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class WaterPipelineEmissionTests
{
    [Theory]
    [InlineData("water.surface")]
    [InlineData("water.clipmap")]
    [InlineData("water.bounded")]
    public void BundledOrdinaryOpticsExcludeTheIntegerQuotient(string id)
    {
        GpuShaderProgram program = Render3DShaderBundle.Get(id);
        var (xors, shifts) = CountIntegerOperations(program.Fragment.Spirv.Span);
        Assert.Equal((0, 0), (xors, shifts));
        Assert.DoesNotContain("asuint(", program.Fragment.Hlsl);
        Assert.DoesNotContain("opticsInterpolate", program.Fragment.Msl);
        Assert.DoesNotContain("opticsDiv", program.Fragment.Msl);
        if (id != "water.bounded")
            Assert.DoesNotContain("as_type<uint>", program.Fragment.Msl);
        Assert.Contains("register(t4)", program.Fragment.Hlsl);
        SaveBundledEvidence(program, xors, shifts);
    }

    [Theory]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    public void BundledTriangleOpticsUseTheExactIntegerPathAndWaterUniformLayout(string id)
    {
        var program = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D")).Get(id);
        var (xors, shifts) = CountIntegerOperations(program.Fragment.Spirv.Span);
        Assert.True(xors > 0 && shifts > 0);
        string hlsl = program.Fragment.Hlsl;
        Assert.Contains("asuint(", hlsl);
        var bedDepth = Function(hlsl, "bool tryTriangleOpticalBedDepth_");
        Assert.Contains("tryOpticsTriangle_", bedDepth);
        var mode = Regex.Match(bedDepth, @"\bfloat4\s+(?<optics>\w+),\s*float3\b");
        Assert.True(mode.Success);
        Assert.DoesNotMatch($@"\b{Regex.Escape(mode.Groups["optics"].Value)}\.y\b", bedDepth);
        var entry = Function(hlsl, "float4 " + program.Fragment.EntryPoint + "(");
        Assert.Contains("tryTriangleOpticalBedDepth_", entry);
        Assert.DoesNotContain("opticalBedDepth_", hlsl);
        Assert.DoesNotMatch(@"\.legacyDepth_\w+\b(?!\s*=(?!=))", hlsl);

        var columnDepth = Function(hlsl, "float waterColumnDepth_");
        const string modeLane = @"\.OpticsParams_\w+\.y\b";
        AssertColumnDepthCap(columnDepth);
        Assert.DoesNotMatch(modeLane, hlsl.Replace(columnDepth, "", StringComparison.Ordinal));

        AssertTriangleUniformLayout(program.Vertex);
        AssertTriangleUniformLayout(program.Fragment);
    }

    static void AssertColumnDepthCap(string function)
    {
        Assert.Matches("""
            (?x)^floatwaterColumnDepth_\w+\(float(?<raw>\w+),float(?<bed>\w+)\)\{
                float(?<cap>\w+)=8\.0f\*\(3\.0f/\(\(
                    (?<water>Water_\w+)\.(?<extinction>ColumnExtinction_\w+)\.x\+
                    \k<water>\.\k<extinction>\.y\+\k<water>\.\k<extinction>\.z\)/3\.0f\)\);
                bool(?<invalid>\w+);
                if\(\(\k<water>\.OpticsParams_\w+\.y\)<0\.5f\)\{
                    if\(isnan\(\k<raw>\)\)\{\k<invalid>=true;\}else\{\k<invalid>=isinf\(\k<raw>\);\}
                    if\(\k<invalid>\)\{\k<invalid>=true;\}else\{\k<invalid>=\k<raw><0\.0f;\}
                    if\(\k<invalid>\)\{\k<invalid>=true;\}else\{\k<invalid>=\k<raw>>=1\.0f;\}
                \}else\{\k<invalid>=false;\}
                if\(\k<invalid>\)\{returnmin\(max\(\k<bed>,0\.0f\),\k<cap>\);\}
                returnmax\(\k<bed>,0\.0f\);
            \}$
            """, Regex.Replace(function, @"\s+", ""));
    }

    static void AssertTriangleUniformLayout(GpuShaderStageCode stage)
    {
        var layout = new SpirvStageLayout(stage.Spirv.Span);
        uint block = Assert.Single(layout.UniformBlocks(), b => b.Set == 0 && b.Binding == 6).Type;
        uint[] types = layout.MemberTypes(block);
        var members = Enumerable.Range(0, types.Length).ToDictionary(i => layout.MemberName(block, (uint)i));
        foreach (var (name, arrayLength) in new[] { ("OpticsRect", 0u), ("OpticsParams", 0u), ("SkyDiscHalo", 8u) })
        {
            uint member = (uint)members[name];
            Assert.Equal((uint)Marshal.OffsetOf<WaterRenderer.WaterUbo>(name).ToInt32(), layout.MemberOffset(block, member));
            var shape = layout.MemberLayout(block, member, types[member], unwrapArray: arrayLength > 0);
            Assert.Equal((32u, 4u, 1u, arrayLength, 0u),
                (shape.FloatBits, shape.Components, shape.Columns, shape.ArrayLength, shape.MatrixStride));
            if (arrayLength > 0) Assert.Equal(16u, shape.ArrayStride);
        }
    }

    [Theory]
    [InlineData("water.surface")]
    [InlineData("water.clipmap")]
    [InlineData("water.bounded")]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    public void BundledColumnUsesFourStrataWithDistinctSurfaceAndEntryShadowTests(string id)
    {
        string hlsl = Render3DShaderBundle.Get(id).Fragment.Hlsl;
        string transport = Function(hlsl, "float3 waterColumnComposite_");
        Assert.Matches(@"\bif\s*\(\s*\w+\s*<\s*4L?\s*\)", transport);
        string[] modes = Regex.Matches(transport, @"waterColumnVisibility_\w*\([^;]+,\s*(true|false)\);")
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(["true", "false"], modes);
        Assert.Contains("waterSunTravel_", transport);
        Assert.DoesNotContain("shadeAtmosphereFog_", transport);
        foreach (string legacyTint in new[] { "DeepColor", "ShallowColor", "Absorption", "DetailParams", "ShoreGlint" })
            Assert.DoesNotContain(legacyTint, transport, StringComparison.Ordinal);
        Assert.Matches(@"float\s+(?<level>\w+)\s*=\s*\w+\.SurfShape_\w+\.z;[\s\S]*?" +
            @"float\s+(?<sample>\w+)\s*=\s*(?<point>\w+)\.y;\s*" +
            @"float3\s+(?<entry>\w+)\s*=\s*\k<point>\s*-[^;]+;\s*" +
            @"\k<entry>\[1L?\]\s*=\s*max\(\k<sample>,\s*\k<level>\);", transport);
        Assert.Matches(@"-\s*waterColumnIncident_\w+\(", hlsl);
        Assert.Contains("waterColumnGround_", hlsl, StringComparison.Ordinal);
        string depth = Function(hlsl, "float waterColumnDepth_");
        Assert.DoesNotMatch(@"return\s+limit_\w+\s*;", depth);
        Assert.Matches(@"return\s+max\([^;]*,\s*0\.0f\s*\);", depth);
        Assert.Matches(@"return\s+float4\(waterColumnComposite_[^;]*,\s*1\.0f\s*\);", hlsl);

        string projection = Function(hlsl, "bool waterColumnProject_");
        Assert.Contains("ColumnShadowNormalOffsets_", projection);
        Assert.Matches(@"\b(\w+)\s*<\s*0\.0f[\s\S]*\b\1\s*>\s*1\.0f", projection);
        string comparison = Function(hlsl, "float waterColumnCompare_");
        Assert.Contains("pcfCascade_", comparison);
        Assert.Contains(".SampleLevel(", comparison);
    }

    [Theory]
    [InlineData("water.surface")]
    [InlineData("water.clipmap")]
    [InlineData("water.bounded")]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    public void BundledCascadeProjectsWithATwoTexelMargin(string id)
    {
        string hlsl = Render3DShaderBundle.Get(id).Fragment.Hlsl;
        string visibility = Function(hlsl, "float waterColumnVisibility_");
        var margin = Regex.Match(visibility,
            @"\bfloat\s+(?<step>\w+)\s*=\s*\w+\.ColumnShadowParams2_\w*\.x\s*;[\s\S]*?" +
            @"\bfloat\s+(?<margin>\w+)\s*=\s*\k<step>\s*\*\s*2\.0f\s*;");
        Assert.True(margin.Success, "Cascade projection must reserve two atlas texels.");
        string projectedMargin = Regex.Escape(margin.Groups["margin"].Value);
        var projections = Regex.Matches(visibility, @"waterColumnProject_\w*\([^;]+");
        Assert.NotEmpty(projections);
        Assert.All(projections, call => Assert.Matches($@",\s*{projectedMargin}\s*,", call.Value));
    }

    [Theory]
    [InlineData("water.surface")]
    [InlineData("water.clipmap")]
    [InlineData("water.bounded")]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    public void BundledCascadeComparesDepthWithConstantPlusSlopeBias(string id)
    {
        string hlsl = Render3DShaderBundle.Get(id).Fragment.Hlsl;
        string visibility = Function(hlsl, "float waterColumnVisibility_");
        var bias = Regex.Match(visibility,
            @"\bfloat4\s+(?<params>\w+)\s*=\s*\w+\.ColumnShadowParams_\w*\s*;[\s\S]*?" +
            @"\bfloat\s+(?<bias>\w+)\s*=\s*\k<params>\.z\s*\+\s*\k<params>\.w\s*\*\s*" +
            @"clamp\(\s*1\.0f\s*-\s*\w+\s*,\s*0\.0f\s*,\s*1\.0f\s*\)\s*;");
        Assert.True(bias.Success, "Cascade depth bias must retain the constant term and the slope-scaled term.");
        string comparisonBias = Regex.Escape(bias.Groups["bias"].Value);
        var comparisons = Regex.Matches(visibility, @"waterColumnCompare_\w*\([^;]+");
        Assert.NotEmpty(comparisons);
        Assert.All(comparisons, call => Assert.Matches($@",\s*\w+\s*-\s*{comparisonBias}\s*,", call.Value));
    }

    [Theory]
    [InlineData("water.surface")]
    [InlineData("water.clipmap")]
    [InlineData("water.bounded")]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    public void BundledWaterSamplesTheOceanArrayAndTwoDimensionalSurfaceTextures(string id)
    {
        GpuShaderProgram program = Render3DShaderBundle.Get(id);
        var vertex = new OceanSpirvMetadata(program.Vertex.Spirv.Span);
        var fragment = new OceanSpirvMetadata(program.Fragment.Spirv.Span);
        vertex.AssertSampledTexture2D(0, arrayed: false);
        vertex.AssertSampledTexture2D(2, arrayed: true);
        fragment.AssertSampledTexture2D(2, arrayed: true);
        foreach (uint binding in new uint[] { 0, 4, 8, 10, 12, 15 })
            fragment.AssertSampledTexture2D(binding, arrayed: false);
    }

    [Fact]
    public void LegacyTriangleEmissionUsesExactIntegerOpticsAndKeepsItsBindings()
    {
        string? evidence = WaterOpticsReadback.EvidenceDirectory("legacy-isolation");
        var hashes = new Dictionary<string, Dictionary<string, string>>();
        var shapes = new List<object>();
        (string Name, string VertexGlsl, string FragmentGlsl)[] programs =
        [
            ("WaterTriangle", FrozenWaterShaders.SurfaceVertex, FrozenWaterShaders.TriangleFragment),
            ("WaterClipmapTriangle", FrozenWaterShaders.ClipmapVertex, FrozenWaterShaders.TriangleFragment),
        ];
        foreach (var program in programs)
        {
            byte[] vertex = SpirvFrontEnd.ToSpirv(program.VertexGlsl, GpuShaderStages.Vertex, program.Name);
            byte[] fragment = SpirvFrontEnd.ToSpirv(program.FragmentGlsl, GpuShaderStages.Fragment, program.Name);
            CrossCompiledPair hlsl = SpirvCrossCompile.VertexFragmentToHlsl(vertex, fragment, program.Name);
            CrossCompiledPair msl = SpirvCrossCompile.VertexFragmentToMsl(vertex, fragment, program.Name);
            var (xors, shifts) = CountIntegerOperations(fragment);
            Assert.True(xors > 0 && shifts > 0);
            Assert.Contains("asuint(", hlsl.FragmentSource);
            AssertTriangleModeIsolation(program.FragmentGlsl);
            Assert.Equal(17, hlsl.Reflection.ResourceLayouts[0].Elements.Length);
            Assert.Contains("register(t4)", hlsl.FragmentSource);
            Assert.Contains("register(s4)", hlsl.FragmentSource);
            foreach (string uniform in new[] { "vec4 OpticsRect;", "vec4 OpticsParams;", "vec4 SkyDiscHalo[8];" })
            {
                Assert.Contains(uniform, program.VertexGlsl);
                Assert.Contains(uniform, program.FragmentGlsl);
            }
            hashes[program.Name] = new()
            {
                ["spirv.vertex"] = Hash(vertex),
                ["spirv.fragment"] = Hash(fragment),
                ["hlsl.vertex"] = Hash(Encoding.UTF8.GetBytes(hlsl.VertexSource)),
                ["hlsl.fragment"] = Hash(Encoding.UTF8.GetBytes(hlsl.FragmentSource)),
                ["msl.vertex"] = Hash(Encoding.UTF8.GetBytes(msl.VertexSource)),
                ["msl.fragment"] = Hash(Encoding.UTF8.GetBytes(msl.FragmentSource))
            };
            if (evidence is not null)
            {
                File.WriteAllBytes(Path.Combine(evidence, program.Name + ".frag.spv"), fragment);
                File.WriteAllText(Path.Combine(evidence, program.Name + ".frag.glsl"), program.FragmentGlsl);
                File.WriteAllText(Path.Combine(evidence, program.Name + ".frag.hlsl"), hlsl.FragmentSource);
            }
            shapes.Add(new { program.Name, Bytes = fragment.Length, Xors = xors, Shifts = shifts });
        }
        if (evidence is not null)
        {
            File.WriteAllText(Path.Combine(evidence, "hashes.json"), JsonSerializer.Serialize(hashes, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(evidence, "isolation.json"), JsonSerializer.Serialize(shapes, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    static (int Xors, int Shifts) CountIntegerOperations(ReadOnlySpan<byte> fragment)
    {
        int xors = 0, shifts = 0;
        for (int offset = 20; offset < fragment.Length;)
        {
            uint header = BinaryPrimitives.ReadUInt32LittleEndian(fragment[offset..]);
            int words = (int)(header >> 16);
            Assert.True(words > 0 && offset + words * 4 <= fragment.Length);
            uint op = header & 65535;
            if (op == 198) xors++;
            if (op is 194 or 195 or 196) shifts++;
            offset += words * 4;
        }
        return (xors, shifts);
    }

    static void SaveBundledEvidence(GpuShaderProgram program, int xors, int shifts)
    {
        string? directory = Environment.GetEnvironmentVariable("KE_WATER_EMISSION_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;

        Directory.CreateDirectory(directory);
        var hashes = new Dictionary<string, string>();
        foreach ((string stage, GpuShaderStageCode code) in new[] { ("vert", program.Vertex), ("frag", program.Fragment) })
        {
            Save(stage + ".spv", code.Spirv.ToArray());
            Save(stage + ".hlsl", Encoding.UTF8.GetBytes(code.Hlsl));
            Save(stage + ".msl", Encoding.UTF8.GetBytes(code.Msl));
        }
        File.WriteAllText(Path.Combine(directory, program.Id + ".isolation.json"), JsonSerializer.Serialize(new
        {
            program.Id,
            program.Variant,
            Bytes = program.Fragment.Spirv.Length,
            Xors = xors,
            Shifts = shifts,
            program.Bindings,
            Hashes = hashes,
        }, new JsonSerializerOptions { WriteIndented = true }));

        void Save(string suffix, byte[] bytes)
        {
            File.WriteAllBytes(Path.Combine(directory, program.Id + "." + suffix), bytes);
            hashes.Add(suffix, Hash(bytes));
        }
    }

    static void AssertTriangleModeIsolation(string fragment)
    {
        // Triangle specialization must always query the exact bed, without a runtime legacy/bilinear fallback.
        string opticalDepth = Function(fragment, "float opticalBedDepth(");
        Assert.DoesNotContain("OpticsParams.y", opticalDepth);
        Assert.DoesNotContain("return legacyDepth", opticalDepth);
        // M5 only caps invalid unbound scene depth. Mode 2 never takes this branch or changes its exact bed.
        string columnDepth = Function(fragment, "float waterColumnDepth(");
        Assert.Equal("""
            float waterColumnDepth(float rawDepth, float bedDepth) {
                float meanSigma = (ColumnExtinction.r + ColumnExtinction.g + ColumnExtinction.b) / 3.0;
                float limit = 8.0 * (3.0 / meanSigma);
                if (OpticsParams.y < 0.5 && (isnan(rawDepth) || isinf(rawDepth) || rawDepth < 0.0 || rawDepth >= 1.0))
                    return min(max(bedDepth, 0.0), limit);
                return max(bedDepth, 0.0);
            }
            """, columnDepth);
        // No other helper or shading branch may reintroduce runtime optical-mode selection.
        Assert.DoesNotContain("OpticsParams.y", fragment.Replace(columnDepth, "", StringComparison.Ordinal));
    }

    static string Function(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing emitted function {signature}");
        int body = source.IndexOf('{', start);
        Assert.True(body >= 0, $"Missing emitted function body {signature}");
        int depth = 0;
        for (int i = body; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[start..(i + 1)];
        }
        throw new InvalidOperationException($"Unclosed emitted function {signature}");
    }

    static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
