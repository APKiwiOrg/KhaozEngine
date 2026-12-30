using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed partial class BundleBuildTests : IDisposable, IClassFixture<CleanShaderStages>
{
    internal static readonly Lazy<string> PinnedSlangc = new(() => SlangcResolver.Resolve(
        SlangcPins.Load(Path.Combine(AppContext.BaseDirectory, "slangc.pins.json")),
        Environment.GetEnvironmentVariable(SlangcResolver.OverrideVariable),
        SlangcResolver.DefaultCacheRoot()));

    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-bundle-build-tests", Guid.NewGuid().ToString("N"));
    private readonly CleanShaderStages _clean;

    public BundleBuildTests(CleanShaderStages clean) => _clean = clean;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Builds_the_sprite_fixture_into_a_bundle_the_runtime_reader_accepts()
    {
        var (exit, error, bundleBytes) = Build(CopyFixture("lf", crlf: false));

        Assert.True(exit == 0, error);
        using var stream = new MemoryStream(bundleBytes);
        var bundle = GpuShaderBundle.Load(stream, "sprite-test");
        var sprite = bundle.Get("sprite");
        Assert.Equal("2026.23", bundle.SlangVersion);
        Assert.Equal(
            new[]
            {
                new GpuShaderBinding("Tex", 0, 0, GpuResourceKind.TextureReadOnly, 0, 0),
                new GpuShaderBinding("Samp", 0, 1, GpuResourceKind.Sampler, 0, 0),
                new GpuShaderBinding("Vp", 1, 0, GpuResourceKind.UniformBuffer, 0, 0),
            },
            sprite.Bindings);
        foreach (var (stage, entryPoint) in new[] { (sprite.Vertex, "vertexMain"), (sprite.Fragment, "fragmentMain") })
        {
            Assert.Equal(entryPoint, stage.EntryPoint);
            Assert.False(stage.Spirv.IsEmpty);
            Assert.Contains(entryPoint + "(", stage.Msl);
            Assert.Contains(entryPoint + "(", stage.Hlsl);
        }

        var precise = bundle.Get("sprite-precise");
        Assert.False(sprite.VertexPreciseMath);
        Assert.True(precise.VertexPreciseMath);
        Assert.False(precise.Vertex.Spirv.Span.SequenceEqual(sprite.Vertex.Spirv.Span));
        Assert.True(precise.Fragment.Spirv.Span.SequenceEqual(sprite.Fragment.Spirv.Span));
        Assert.Equal((sprite.Fragment.Msl, sprite.Fragment.Hlsl), (precise.Fragment.Msl, precise.Fragment.Hlsl));
    }

    [Fact]
    public void A_real_compute_variant_round_trips_every_target_and_binding()
    {
        var (exit, error, bytes) = Build(Path.Combine(AppContext.BaseDirectory, "Fixtures", "compute"));

        Assert.True(exit == 0, error);
        using var json = JsonDocument.Parse(bytes);
        var wire = Assert.Single(json.RootElement.GetProperty("programs").EnumerateArray());
        Assert.Equal(3, json.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("compute", wire.GetProperty("kind").GetString());
        Assert.False(wire.GetProperty("computePreciseMath").GetBoolean());
        using var stream = new MemoryStream(bytes);
        var bundle = GpuShaderBundle.Load(stream, "compute-test");
        var program = bundle.GetCompute("storage", "wide");
        Assert.Same(program, Assert.Single(bundle.ComputePrograms));
        Assert.Empty(bundle.Programs);
        Assert.False(program.PreciseMath);
        Assert.Equal(("storage", "wide", "computeMain"), (program.Id, program.Variant, program.Compute.EntryPoint));
        Assert.Equal((8u, 4u, 2u), (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ));
        Assert.Equal(
            new[]
            {
                new GpuShaderBinding("Config", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                new GpuShaderBinding("Source", 0, 1, GpuResourceKind.TextureReadOnly, 0, 0),
                new GpuShaderBinding("LinearSampler", 0, 2, GpuResourceKind.Sampler, 0, 0),
                new GpuShaderBinding("Output", 0, 3, GpuResourceKind.StructuredBufferReadWrite, 1, 0),
                new GpuShaderBinding("Input", 1, 0, GpuResourceKind.StructuredBufferReadOnly, 2, 1),
                new GpuShaderBinding("Image", 1, 1, GpuResourceKind.TextureReadWrite, 1, 1),
            },
            program.Bindings);

        AssertComputeSpirv(program.Compute.Spirv.Span);
        Assert.Matches(@"\bcomputeMain\(", program.Compute.Msl);
        Assert.Matches(@"\bConfig\w*\s*\[\[buffer\(0\)\]\]", program.Compute.Msl);
        Assert.Matches(@"\bSource\w*\s*\[\[texture\(0\)\]\]", program.Compute.Msl);
        Assert.Matches(@"\bLinearSampler\w*\s*\[\[sampler\(0\)\]\]", program.Compute.Msl);
        Assert.Matches(@"\bOutput\w*\s*\[\[buffer\(1\)\]\]", program.Compute.Msl);
        Assert.Matches(@"\bInput\w*\s*\[\[buffer\(2\)\]\]", program.Compute.Msl);
        Assert.Matches(@"texture2d_array<float, access::write> Image\w*\s*\[\[texture\(1\)\]\]", program.Compute.Msl);
        Assert.Matches(@"\[numthreads\(8,\s*4,\s*2\)\]\s*void computeMain\(", program.Compute.Hlsl);
        Assert.Matches(@"\bConfig\w*\s*:\s*register\(b0\)", program.Compute.Hlsl);
        Assert.Matches(@"\bSource\w*\s*:\s*register\(t0\)", program.Compute.Hlsl);
        Assert.Matches(@"\bLinearSampler\w*\s*:\s*register\(s0\)", program.Compute.Hlsl);
        Assert.Matches(@"\bOutput\w*\s*:\s*register\(u0\)", program.Compute.Hlsl);
        Assert.Matches(@"\bInput\w*\s*:\s*register\(t1\)", program.Compute.Hlsl);
        Assert.Matches(@"\bImage\w*\s*:\s*register\(u1\)", program.Compute.Hlsl);
    }

    [Fact]
    public void Compute_precision_selects_a_different_stage_policy_without_changing_the_layout()
    {
        var (exit, error, bytes) = Build(Path.Combine(AppContext.BaseDirectory, "Fixtures", "compute-precision"));

        Assert.True(exit == 0, error);
        using var json = JsonDocument.Parse(bytes);
        Assert.Equal(new[] { false, true }, json.RootElement.GetProperty("programs").EnumerateArray()
            .Select(entry => entry.GetProperty("computePreciseMath").GetBoolean()));
        using var stream = new MemoryStream(bytes);
        var bundle = GpuShaderBundle.Load(stream, "compute-precision-test");
        var normal = bundle.GetCompute("contraction.default");
        var precise = bundle.GetCompute("contraction.precise");
        Assert.False(normal.PreciseMath);
        Assert.True(precise.PreciseMath);
        Assert.Equal(
            ("B5A3C199FDAF16ED0DADD2E80218EB69BE97B7D58112D7E6BDE4478FB535BB52",
             "BA2829FB363CB1172D230023191722BF79C10597A791C15ED704AE731B138920",
             "3515E41B3783518843E7FFCF8A7BAEC259C4EE867641E40928A3517EBBE7B408"),
            (Convert.ToHexString(SHA256.HashData(normal.Compute.Spirv.Span)),
             Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normal.Compute.Msl))),
             Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normal.Compute.Hlsl)))));
        GpuShaderBinding[] bindings =
        [
            new("Input", 0, 0, GpuResourceKind.StructuredBufferReadOnly, 0, 0),
            new("Output", 0, 1, GpuResourceKind.StructuredBufferReadWrite, 1, 0),
        ];
        foreach (var program in new[] { normal, precise })
        {
            Assert.Equal(bindings, program.Bindings);
            Assert.Equal((8u, 4u, 2u), (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ));
            Assert.Equal("computeMain", program.Compute.EntryPoint);
            AssertComputeSpirv(program.Compute.Spirv.Span, expectNoContraction: program.PreciseMath);
            Assert.Matches(@"\bcomputeMain\(", program.Compute.Msl);
            Assert.Matches(@"\[numthreads\(8,\s*4,\s*2\)\]\s*void computeMain\(", program.Compute.Hlsl);
        }
    }

    private static void AssertComputeSpirv(ReadOnlySpan<byte> bytes, bool? expectNoContraction = null)
    {
        const uint opDecorate = 71;
        const uint opFAdd = 129;
        const uint opFMul = 133;
        const uint noContractionDecoration = 42;
        Assert.Equal(0x07230203u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        var entries = new List<uint[]>();
        var modes = new List<uint[]>();
        var noContraction = new HashSet<uint>();
        var arithmetic = new List<(uint Opcode, uint Result)>();
        for (var offset = 20; offset < bytes.Length;)
        {
            var instruction = BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
            var wordCount = (int)(instruction >> 16);
            Assert.InRange(wordCount, 1, (bytes.Length - offset) / 4);
            uint opcode = instruction & 0xffff;
            if (opcode is 15 or 16 or 331)
            {
                var operands = new uint[wordCount - 1];
                for (var i = 0; i < operands.Length; i++)
                    operands[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + (i + 1) * 4)..]);
                if (opcode == 15)
                    entries.Add(operands);
                else
                    modes.Add(operands);
            }
            if (opcode == opDecorate && wordCount == 3 && ReadWord(bytes, offset + 8) == noContractionDecoration)
                noContraction.Add(ReadWord(bytes, offset + 4));
            if (opcode is opFAdd or opFMul)
                arithmetic.Add((opcode, ReadWord(bytes, offset + 8)));
            offset += wordCount * 4;
        }

        var entry = Assert.Single(entries);
        Assert.Equal(5u, entry[0]);
        Assert.Equal(0x6e69616du, entry[2]);
        Assert.Equal(0u, entry[3]);
        var size = Assert.Single(modes, mode => mode[1] is 17 or 38);
        Assert.Equal(new[] { entry[1], 17u, 8u, 4u, 2u }, size);

        if (expectNoContraction is { } expected)
        {
            var add = Assert.Single(arithmetic, operation => operation.Opcode == opFAdd);
            var multiply = Assert.Single(arithmetic, operation => operation.Opcode == opFMul);
            Assert.Equal(expected, noContraction.Contains(add.Result));
            Assert.Equal(expected, noContraction.Contains(multiply.Result));
        }
    }

    [Theory]
    [InlineData("StructuredBuffer<uint>", "ByteAddressBuffer", GpuResourceKind.StructuredBufferReadOnly)]
    [InlineData("RWStructuredBuffer<uint>", "RWByteAddressBuffer", GpuResourceKind.StructuredBufferReadWrite)]
    public void Structured_storage_is_refused_where_byte_address_storage_builds(
        string structuredType, string byteAddressType, GpuResourceKind kind)
    {
        Directory.CreateDirectory(_folder);
        var manifest = Path.Combine(_folder, "programs.json");
        File.WriteAllText(manifest, """
            { "programs": [{ "id": "storage-probe", "source": "probe.slang", "compute": "computeMain",
              "variants": [{ "name": "probe-variant" }] }] }
            """);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithStorage(structuredType));
        Assert.Equal((ShaderBuildFailure.StructuredStorageUnsupported, "storage-probe", "probe-variant", "Storage"),
            (refusal.Failure, refusal.ProgramId, refusal.Variant, refusal.Parameter));

        using var stream = new MemoryStream(BuildWithStorage(byteAddressType));
        var program = GpuShaderBundle.Load(stream, "storage-probe").GetCompute("storage-probe", "probe-variant");
        Assert.Equal(kind, Assert.Single(program.Bindings, binding => binding.Name == "Storage").Kind);

        byte[] BuildWithStorage(string resourceType)
        {
            File.WriteAllText(Path.Combine(_folder, "probe.slang"), $$"""
                [[vk::binding(0, 0)]] {{resourceType}} Storage;
                [[vk::binding(1, 0)]] [[vk::image_format("r32ui")]] WTexture2D<uint> Result;

                [shader("compute")]
                [numthreads(1, 1, 1)]
                void computeMain(uint3 id : SV_DispatchThreadID)
                {
                    Result.Store(id.xy, Storage.Load(0));
                }
                """);
            return BuildWithParallelism(manifest, "1");
        }
    }

    [Theory]
    [InlineData("preserver", new[] { 4, 4, 1, 1 })]
    [InlineData("opaque", new[] { 4, 4, 1, 2, 1, 4 })]
    public void Literal_model_outputs_keep_locations_and_float_widths_on_every_target(string variant, int[] components)
    {
        var (exit, error, bytes) = _clean.ModelOutputs;
        Assert.True(exit == 0, error);
        Assert.Equal(string.Empty, error);
        using var stream = new MemoryStream(bytes);
        var program = GpuShaderBundle.Load(stream, "model-outputs-test").Get("model-outputs", variant);
        var expected = components.Select((width, location) => (location, width)).ToArray();
        Assert.Equal(expected, ReadTextOutputs(program.Fragment.Hlsl,
            @"\b(?<type>\w+)\s+\w+\s*:\s*SV_Target(?<location>\d+)\b"));
        Assert.Equal(expected, ReadTextOutputs(program.Fragment.Msl,
            @"\b(?<type>\w+)\s+\w+\s*\[\[color\((?<location>\d+)\)\]\]"));
        Assert.Equal(expected, ReadSpirvOutputs(program.Fragment.Spirv.Span));
    }

    private static (int Location, int Components)[] ReadTextOutputs(string source, string pattern) =>
        Regex.Matches(source, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            .Select(match => (Location: int.Parse(match.Groups["location"].Value, CultureInfo.InvariantCulture),
                Components: match.Groups["type"].Value switch
                {
                    "float" => 1,
                    "float2" => 2,
                    "float3" => 3,
                    "float4" => 4,
                    _ => throw new InvalidOperationException($"Unexpected fragment output type '{match.Groups["type"].Value}'."),
                }))
            .OrderBy(output => output.Location).ToArray();

    private static (int Location, int Components)[] ReadSpirvOutputs(ReadOnlySpan<byte> bytes)
    {
        const uint typeFloat = 22, typeVector = 23, typePointer = 32, variable = 59, decorate = 71;
        const uint locationDecoration = 30, outputStorage = 3;
        var floats = new Dictionary<uint, uint>();
        var vectors = new Dictionary<uint, (uint Scalar, uint Components)>();
        var pointers = new Dictionary<uint, uint>();
        var outputs = new Dictionary<uint, uint>();
        var locations = new Dictionary<uint, int>();
        Assert.Equal(0x07230203u, ReadWord(bytes, 0));
        for (var offset = 20; offset < bytes.Length;)
        {
            var instruction = ReadWord(bytes, offset);
            var wordCount = (int)(instruction >> 16);
            Assert.InRange(wordCount, 1, (bytes.Length - offset) / 4);
            var operands = bytes.Slice(offset + 4, (wordCount - 1) * 4);
            switch (instruction & 0xffff)
            {
                case typeFloat: floats.Add(ReadWord(operands, 0), ReadWord(operands, 4)); break;
                case typeVector: vectors.Add(ReadWord(operands, 0), (ReadWord(operands, 4), ReadWord(operands, 8))); break;
                case typePointer: pointers.Add(ReadWord(operands, 0), ReadWord(operands, 8)); break;
                case variable when ReadWord(operands, 8) == outputStorage:
                    outputs.Add(ReadWord(operands, 4), ReadWord(operands, 0));
                    break;
                case decorate when ReadWord(operands, 4) == locationDecoration:
                    locations.Add(ReadWord(operands, 0), (int)ReadWord(operands, 8));
                    break;
            }
            offset += wordCount * 4;
        }

        return outputs.Select(output =>
        {
            uint type = pointers[output.Value];
            var (scalar, components) = vectors.TryGetValue(type, out var vector) ? vector : (type, 1u);
            Assert.Equal(32u, floats[scalar]);
            return (Location: locations[output.Key], Components: (int)components);
        }).OrderBy(output => output.Location).ToArray();
    }

    private static uint ReadWord(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    [Fact]
    public void Imported_resource_parameters_keep_the_entry_layout_and_stage_linkage()
    {
        var (exit, error, bundleBytes) = Build(CopyFamilyFixture(Path.Combine(_folder, "family")));

        Assert.True(exit == 0, error);
        using var stream = new MemoryStream(bundleBytes);
        var bundle = GpuShaderBundle.Load(stream, "family-test");
        Assert.NotEmpty(bundle.Get("a.one").Fragment.Msl);
        AssertResourceImport(bundle.Get("a.resource-base1"),
            [
                new("Prefix", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                new("Tail", 0, 1, GpuResourceKind.UniformBuffer, 1, 1),
                new("TailTex", 0, 2, GpuResourceKind.TextureReadOnly, 0, 0),
                new("TailSampler", 0, 3, GpuResourceKind.Sampler, 0, 0),
            ]);
        AssertResourceImport(bundle.Get("a.resource-base7"),
            [
                new("Prefix", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                new("RedTex", 0, 1, GpuResourceKind.TextureReadOnly, 0, 0),
                new("RedSampler", 0, 2, GpuResourceKind.Sampler, 0, 0),
                new("GreenTex", 0, 3, GpuResourceKind.TextureReadOnly, 1, 1),
                new("GreenSampler", 0, 4, GpuResourceKind.Sampler, 1, 1),
                new("BlueTex", 0, 5, GpuResourceKind.TextureReadOnly, 2, 2),
                new("BlueSampler", 0, 6, GpuResourceKind.Sampler, 2, 2),
                new("Tail", 0, 7, GpuResourceKind.UniformBuffer, 1, 1),
                new("TailTex", 0, 8, GpuResourceKind.TextureReadOnly, 3, 3),
                new("TailSampler", 0, 9, GpuResourceKind.Sampler, 3, 3),
            ]);
    }

    private static void AssertResourceImport(GpuShaderProgram program, GpuShaderBinding[] expected)
    {
        // A successful build requires the vertex and fragment reflection tables to agree.
        Assert.Equal(expected, program.Bindings);
        Assert.False(program.Vertex.Spirv.IsEmpty);
        Assert.False(program.Fragment.Spirv.IsEmpty);
        foreach (var stage in new[] { program.Vertex, program.Fragment })
        {
            Assert.Contains(stage.EntryPoint + "(", stage.Msl);
            var linkage = Regex.Matches(stage.Hlsl, @":\s*(TEXCOORD\d+|SV_Position)\b",
                RegexOptions.IgnoreCase).Select(match => match.Groups[1].Value.ToUpperInvariant());
            Assert.Equal(stage == program.Vertex
                ? ["TEXCOORD0", "SV_POSITION", "TEXCOORD0"]
                : new[] { "TEXCOORD0", "SV_POSITION" }, linkage);
        }

        AssertEmittedResourceSlots(program.Fragment.Msl, program.Fragment.Hlsl, expected);
    }

    private static void AssertEmittedResourceSlots(string msl, string hlsl, GpuShaderBinding[] expected)
    {
        var slots = expected.Select(binding =>
        {
            var (metalFile, hlslFile) = binding.Kind switch
            {
                GpuResourceKind.UniformBuffer => ("buffer", "b"),
                GpuResourceKind.TextureReadOnly => ("texture", "t"),
                GpuResourceKind.Sampler => ("sampler", "s"),
                _ => throw new InvalidOperationException($"No register file for {binding.Kind}."),
            };
            return (Metal: (binding.Name, metalFile, binding.MetalIndex),
                Hlsl: (binding.Name, hlslFile, binding.HlslRegister));
        }).OrderBy(slot => slot.Metal.Name, StringComparer.Ordinal).ToArray();

        Assert.Equal(slots.Select(slot => slot.Metal), ReadEmittedResourceSlots(msl,
            @"\b(?<name>\w+?)(?:_\d+)?\s*\[\[(?<file>buffer|texture|sampler)\((?<index>\d+)\)\]\]"));
        Assert.Equal(slots.Select(slot => slot.Hlsl), ReadEmittedResourceSlots(hlsl,
            @"\b(?<name>\w+?)(?:_\d+)?\s*:\s*register\((?<file>[a-z])(?<index>\d+)\)"));
    }

    private static (string Name, string File, int Index)[] ReadEmittedResourceSlots(string source, string pattern) =>
        Regex.Matches(source, pattern)
            .Select(match => (Name: match.Groups["name"].Value, File: match.Groups["file"].Value,
                Index: int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture)))
            .OrderBy(slot => slot.Name, StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void Parallel_builds_match_serial_bytes_for_importing_programs()
    {
        var folder = CopyFamilyFixture(Path.Combine(_folder, "family"));
        var serial = BuildWithParallelism(Path.Combine(folder, "programs.json"), "1");
        var parallel = BuildWithParallelism(Path.Combine(folder, "programs.json"), "4");

        Assert.Equal(serial, parallel);
    }

    [Fact]
    public void Parallel_builds_report_the_first_failing_program_in_manifest_order()
    {
        var folder = CopyFixture("two-failures", crlf: false);
        var manifest = Path.Combine(folder, "programs.json");
        File.WriteAllText(manifest, """
            {
              "programs": [
                { "id": "z-first", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "missingFragment" },
                { "id": "a-second", "source": "sprite.slang", "vertex": "missingVertex", "fragment": "fragmentMain" }
              ]
            }
            """);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(manifest, "4"));

        Assert.Equal(ShaderBuildFailure.CompileFailed, refusal.Failure);
        Assert.Equal("z-first", refusal.ProgramId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("many")]
    public void An_invalid_parallelism_override_is_refused(string degree)
    {
        var folder = CopyFixture("invalid-parallelism", crlf: false);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(Path.Combine(folder, "programs.json"), degree));

        Assert.Equal(ShaderBuildFailure.InvalidParallelism, refusal.Failure);
        Assert.Equal("KHAOZ_SHADER_BUILD_JOBS", refusal.OverrideVariable);
    }

    private static byte[] BuildWithParallelism(string manifest, string degree) =>
        ShaderBundleBuilder.Build(manifest, PinnedSlangc.Value, "2026.23",
            name => name == "KHAOZ_SHADER_BUILD_JOBS" ? degree : Environment.GetEnvironmentVariable(name), TextWriter.Null);

    [Fact]
    public void A_crlf_checkout_builds_the_same_bundle_bytes()
    {
        var lf = Build(CopyFamilyFixture(Path.Combine(_folder, "lf")));
        var crlf = Build(CopyFamilyFixture(Path.Combine(_folder, "crlf"), crlf: true));

        Assert.True(lf.Exit == 0 && crlf.Exit == 0, lf.Error + crlf.Error);
        Assert.Equal(lf.Bundle, crlf.Bundle);
    }

    [Fact]
    public void A_compile_error_exits_1_with_the_file_and_line()
    {
        var source = Path.Combine(_folder, "broken", "broken.slang");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllText(
            source,
            "[shader(\"vertex\")] float4 vertexMain() : SV_Position { return float4(0.0); }\n"
            + "[shader(\"fragment\")] float4 fragmentMain() : SV_Target0 { return undefinedThing; }\n");
        File.WriteAllText(
            Path.Combine(_folder, "broken", "programs.json"),
            """{ "programs": [ { "id": "broken", "source": "broken.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""");

        var (exit, error, _) = Build(Path.Combine(_folder, "broken"));

        Assert.Equal(1, exit);
        Assert.Contains(source + "(2,", error);
    }

    [Fact]
    public void A_compile_error_inside_a_module_names_the_module_file_and_line()
    {
        var folder = CopyFamilyFixture(Path.Combine(_folder, "broken-module"));
        var module = Path.Combine(folder, "khaoz", "shared.slang");
        File.WriteAllText(
            Path.Combine(folder, "programs.json"),
            """{ "programs": [{ "id": "a.one", "source": "a/one.slang", "vertex": "vertexMain", "fragment": "fragmentMain" }] }""");
        File.WriteAllText(
            module,
            "module \"khaoz.shared\";\n\npublic float4 sharedColor()\n{\n    return undefinedThing;\n}\n");

        var (exit, error, _) = Build(folder);

        Assert.Equal(1, exit);
        Assert.Contains(module + "(5,", error);
    }

    [Theory]
    [InlineData("missing.pins.json")]
    [InlineData("pins-folder")]
    public void A_refusal_outside_slangc_and_spirv_val_exits_2(string pins)
    {
        var folder = CopyFixture("exit-codes", crlf: false);
        Directory.CreateDirectory(Path.Combine(_folder, "pins-folder"));

        var exit = Program.Run(
            [
                "--manifest", Path.Combine(folder, "programs.json"),
                "--out", Path.Combine(_folder, "out", "bundle.json"),
                "--pins", Path.Combine(_folder, pins),
            ],
            TextWriter.Null,
            TextWriter.Null);

        Assert.Equal(2, exit);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void A_work_folder_that_cannot_be_removed_leaves_the_build_result_in_place(Type cleanupFailure)
    {
        var folder = CopyFixture("cleanup", crlf: false);
        string? staged = null;

        try
        {
            var refusal = Assert.Throws<ShaderBuildException>(() => ShaderBundleBuilder.Build(
                Path.Combine(folder, "programs.json"),
                Path.Combine(folder, "no-such-slangc"),
                "2026.23",
                _ => null,
                TextWriter.Null,
                dir => { staged = dir; throw (Exception)Activator.CreateInstance(cleanupFailure)!; }));

            Assert.Equal(ShaderBuildFailure.ToolchainMissing, refusal.Failure);
        }
        finally
        {
            if (staged is not null && Directory.Exists(staged))
                Directory.Delete(staged, recursive: true);
        }
    }

    private string CopyFixture(string name, bool crlf)
    {
        var folder = Path.Combine(_folder, name);
        return CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures"), folder, crlf, "sprite.slang", "line-endings.slang", "programs.json");
    }

    internal static string CopyFamilyFixture(string folder, bool crlf = false) =>
        CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "families"), folder, crlf,
            "programs.json", "a/programs.json", "a/one.slang", "a/resourceBase1.slang", "a/resourceBase7.slang",
            "khaoz/shared.slang", "khaoz/resourceProbe.slang");

    internal static string CopyComputeFixture(string folder) =>
        CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "compute"), folder, crlf: false,
            "programs.json", "storage.slang");

    internal static string KeepFamilyPrograms(string family, params string[] ids)
    {
        var manifest = Path.Combine(family, "a", "programs.json");
        var root = JsonNode.Parse(File.ReadAllText(manifest))!;
        var kept = root["programs"]!.AsArray().Where(program => ids.Contains((string)program!["id"]!))
            .Select(program => program!.DeepClone()).ToArray();
        Assert.Equal(ids.Length, kept.Length);
        root["programs"] = new JsonArray(kept);
        File.WriteAllText(manifest, root.ToJsonString());
        return family;
    }

    private static string CopyFixtures(string fixture, string folder, bool crlf, params string[] files)
    {
        foreach (var file in files)
        {
            var text = File.ReadAllText(Path.Combine(fixture, file)).Replace("\r\n", "\n");
            var destination = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, crlf ? text.Replace("\n", "\r\n") : text);
        }
        return folder;
    }

    private (int Exit, string Error, byte[] Bundle) Build(string manifestFolder) =>
        BuildFolder(manifestFolder, Path.Combine(_folder, "out", Path.GetFileName(manifestFolder), "bundle.json"));

    internal static (int Exit, string Error, byte[] Bundle) BuildFolder(string manifestFolder, string output)
    {
        var error = new StringWriter();
        var exit = Program.Run(
            [
                "--manifest", Path.Combine(manifestFolder, "programs.json"),
                "--out", output,
                "--pins", Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"),
                "--slangc", PinnedSlangc.Value,
            ],
            TextWriter.Null,
            error);
        return (exit, error.ToString(), File.Exists(output) ? File.ReadAllBytes(output) : []);
    }
}
