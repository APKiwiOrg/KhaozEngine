using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed class GpuShaderBundleTests
    {
        const string ValidBundleJson = """
            {
              "format": "khaoz-shader-bundle",
              "version": 3,
              "slangc": "2026.23",
              "programs": [
                {
                  "id": "sprite",
                  "variant": "",
                  "kind": "graphics",
                  "vertexPreciseMath": false,
                  "bindings": [
                    { "name": "Tex", "set": 0, "binding": 0, "kind": "TextureReadOnly", "metal": 0, "hlsl": 0 },
                    { "name": "Samp", "set": 0, "binding": 1, "kind": "Sampler", "metal": 0, "hlsl": 0 },
                    { "name": "Vp", "set": 1, "binding": 0, "kind": "UniformBuffer", "metal": 0, "hlsl": 0 }
                  ],
                  "vertex": { "entryPoint": "vertexMain", "spirv": "AwIjBw==", "msl": "vertex msl", "hlsl": "vertex hlsl" },
                  "fragment": { "entryPoint": "fragmentMain", "spirv": "AwIjBw==", "msl": "fragment msl", "hlsl": "fragment hlsl" }
                }
              ]
            }
            """;

        static MemoryStream Utf8(string json) => new(Encoding.UTF8.GetBytes(json));

        [Fact]
        public void Loads_a_program_and_its_bindings_by_id()
        {
            var bundle = GpuShaderBundle.Load(Utf8(ValidBundleJson), "test");
            var program = bundle.Get("sprite");
            Assert.Equal("2026.23", bundle.SlangVersion);
            Assert.Equal("vertexMain", program.Vertex.EntryPoint);
            Assert.Equal(new byte[] { 0x03, 0x02, 0x23, 0x07 }, program.Fragment.Spirv.ToArray());
            Assert.Equal(new GpuShaderBinding("Tex", 0, 0, GpuResourceKind.TextureReadOnly, 0, 0), program.Bindings[0]);
            Assert.Equal(new GpuShaderBinding("Vp", 1, 0, GpuResourceKind.UniformBuffer, 0, 0), program.Bindings[2]);
        }

        [Theory]
        [InlineData("\"version\": 3", "\"version\": 1", 1)]
        [InlineData("\"version\": 3", "\"version\": 2", 2)]
        [InlineData("\"version\": 3", "\"version\": 4", 4)]
        [InlineData("\"format\": \"khaoz-shader-bundle\"", "\"format\": \"other-bundle\"", 3)]
        [InlineData("\"version\": 3,", "", null)]
        public void Refuses_another_format_or_version(string field, string replacement, int? foundVersion)
        {
            var ex = Assert.Throws<ShaderValidationException>(
                () => GpuShaderBundle.Load(Utf8(ValidBundleJson.Replace(field, replacement)), "test"));
            Assert.Equal(ShaderValidationRefusal.BundleFormatUnsupported, ex.Reason);
            Assert.Equal("test", ex.Label);
            Assert.Equal(foundVersion, ex.FormatVersion);
        }

        [Theory]
        [InlineData("missing", "", ShaderValidationRefusal.BundleProgramUnknown)]
        [InlineData("sprite", "hex", ShaderValidationRefusal.BundleVariantUnknown)]
        public void Refuses_an_unknown_program_or_variant(string id, string variant, ShaderValidationRefusal reason)
        {
            var bundle = GpuShaderBundle.Load(Utf8(ValidBundleJson), "test");
            var ex = Assert.Throws<ShaderValidationException>(() => bundle.Get(id, variant));
            Assert.Equal(reason, ex.Reason);
            Assert.Equal(id, ex.Label);
        }

        [Theory]
        [InlineData("truncated")]
        [InlineData("kind spelled in another case")]
        [InlineData("program kind missing")]
        [InlineData("unknown program kind")]
        [InlineData("graphics has compute stage")]
        [InlineData("graphics has compute precision")]
        [InlineData("spirv not base64")]
        [InlineData("program repeated")]
        public void Refuses_a_malformed_bundle_as_corrupt(string defect)
        {
            var json = defect switch
            {
                "truncated" => ValidBundleJson[..(ValidBundleJson.Length / 2)],
                "kind spelled in another case" => ValidBundleJson.Replace("\"Sampler\"", "\"sampler\""),
                "program kind missing" => ValidBundleJson.Replace("\"kind\": \"graphics\",", ""),
                "unknown program kind" => ValidBundleJson.Replace("\"kind\": \"graphics\"", "\"kind\": \"vertex\""),
                "graphics has compute stage" => ValidBundleJson.Replace("\"vertexPreciseMath\":", "\"compute\": null, \"vertexPreciseMath\":"),
                "graphics has compute precision" => ValidBundleJson.Replace("\"vertexPreciseMath\":", "\"computePreciseMath\": false, \"vertexPreciseMath\":"),
                "spirv not base64" => ValidBundleJson.Replace("\"AwIjBw==\"", "\"not base64!\""),
                "program repeated" => WithFirstProgramRepeated(),
                _ => throw new ArgumentOutOfRangeException(nameof(defect), defect, "No such defect."),
            };
            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBundle.Load(Utf8(json), "test"));
            Assert.Equal(ShaderValidationRefusal.BundleCorrupt, ex.Reason);
            Assert.Equal("test", ex.Label);
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData("precise", null)]
        [InlineData("stale version", ShaderValidationRefusal.BundleFormatUnsupported)]
        [InlineData("stale version with malformed entry", ShaderValidationRefusal.BundleFormatUnsupported)]
        [InlineData("duplicate version", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("duplicate compute entry point", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("duplicate binding slot", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("mixed stages", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("vertex precision", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("missing compute precision", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("nonboolean compute precision", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("null compute precision", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("duplicate compute precision", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("cross-kind id", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("zero axis", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("short triple", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("extra axis", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("noninteger", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("overflow", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("LocalSizeId", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("mixed LocalSize modes", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("specialized WorkgroupSize", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("constant WorkgroupSize", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("no LocalSize", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("duplicate LocalSize", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("extra LocalSize operand", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("disagreement", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("other entry owns LocalSize", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("wrong entry name", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("wrong execution model", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("second entry point", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("missing entry point", ShaderValidationRefusal.BundleCorrupt)]
        [InlineData("trailing malformed instruction", ShaderValidationRefusal.BundleCorrupt)]
        public void The_bundle_reader_distinguishes_a_stale_version_from_a_bad_compute_record(
            string? defect, ShaderValidationRefusal? reason)
        {
            var json = JsonNode.Parse(ValidBundleJson)!;
            var programs = json["programs"]!.AsArray();
            var program = ComputeRecord("step", "wide", 8, defect);
            programs.Add(program);
            switch (defect)
            {
                case "stale version":
                case "stale version with malformed entry":
                    json["version"] = 2;
                    program.Remove("computePreciseMath");
                    if (defect == "stale version with malformed entry")
                        program["workgroupSize"] = null;
                    break;
                case "mixed stages": program["fragment"] = programs[0]!["fragment"]!.DeepClone(); break;
                case "vertex precision": program["vertexPreciseMath"] = false; break;
                case "precise": program["computePreciseMath"] = true; break;
                case "missing compute precision": program.Remove("computePreciseMath"); break;
                case "nonboolean compute precision": program["computePreciseMath"] = "true"; break;
                case "null compute precision": program["computePreciseMath"] = null; break;
                case "cross-kind id": program["id"] = "sprite"; break;
                case "zero axis": program["workgroupSize"]![1] = 0; break;
                case "short triple": program["workgroupSize"]!.AsArray().RemoveAt(2); break;
                case "extra axis": program["workgroupSize"]!.AsArray().Add(1); break;
                case "noninteger": program["workgroupSize"]![1] = 1.5; break;
                case "overflow": program["workgroupSize"]![1] = 4294967296L; break;
                case "disagreement": program["workgroupSize"]![2] = 3; break;
            }

            string wire = json.ToJsonString();
            wire = defect switch
            {
                "duplicate version" => wire.Replace("\"version\":3", "\"version\":2,\"version\":3", StringComparison.Ordinal),
                "duplicate compute precision" => wire.Replace("\"computePreciseMath\":false", "\"computePreciseMath\":true,\"computePreciseMath\":false", StringComparison.Ordinal),
                "duplicate compute entry point" => wire.Replace("\"entryPoint\":\"computeMain\"", "\"entryPoint\":\"other\",\"entryPoint\":\"computeMain\"", StringComparison.Ordinal),
                "duplicate binding slot" => wire.Replace("\"name\":\"Tex\",\"set\":0", "\"name\":\"Tex\",\"set\":1,\"set\":0", StringComparison.Ordinal),
                _ => wire,
            };
            using var stream = Utf8(wire);
            if (reason is null)
            {
                var loaded = Assert.Single(GpuShaderBundle.Load(stream, "test").ComputePrograms);
                Assert.Equal(defect == "precise", loaded.PreciseMath);
                return;
            }

            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBundle.Load(stream, "test"));
            Assert.Equal(reason, ex.Reason);
            Assert.Equal("test", ex.Label);
            Assert.Equal(reason == ShaderValidationRefusal.BundleFormatUnsupported ? 2 : (int?)null, ex.FormatVersion);
        }

        [Fact]
        public void Lookups_refuse_the_wrong_kind_and_preserve_variant_selection()
        {
            var json = JsonNode.Parse(ValidBundleJson)!;
            var records = json["programs"]!.AsArray();
            records.Add(ComputeRecord("step", "", 8));
            records.Add(ComputeRecord("step", "wide", 16));

            using var stream = Utf8(json.ToJsonString());
            var bundle = GpuShaderBundle.Load(stream, "test");
            IGpuShaderProgramSource source = bundle;
            Assert.Same(source.Get("sprite"), Assert.Single(bundle.Programs));
            var narrow = source.GetCompute("step");
            var wide = source.GetCompute("step", "wide");
            Assert.Equal(new[] { narrow, wide }, bundle.ComputePrograms);
            Assert.Equal((8u, 4u, 2u), (narrow.ThreadGroupSizeX, narrow.ThreadGroupSizeY, narrow.ThreadGroupSizeZ));
            Assert.Equal((16u, 4u, 2u), (wide.ThreadGroupSizeX, wide.ThreadGroupSizeY, wide.ThreadGroupSizeZ));

            var graphics = Assert.Throws<ShaderValidationException>(() => source.GetCompute("sprite"));
            Assert.Equal((ShaderValidationRefusal.BundleProgramKindMismatch, "sprite", GpuShaderStages.Vertex | GpuShaderStages.Fragment),
                (graphics.Reason, graphics.Label, graphics.Stages));
            var compute = Assert.Throws<ShaderValidationException>(() => source.Get("step", "wide"));
            Assert.Equal((ShaderValidationRefusal.BundleProgramKindMismatch, "step", GpuShaderStages.Compute),
                (compute.Reason, compute.Label, compute.Stages));
            var wrongCase = Assert.Throws<ShaderValidationException>(() => source.GetCompute("STEP"));
            Assert.Equal(ShaderValidationRefusal.BundleProgramUnknown, wrongCase.Reason);
            Assert.Equal("STEP", wrongCase.Label);
            var wrongVariant = Assert.Throws<ShaderValidationException>(() => source.Get("step", "Wide"));
            Assert.Equal(ShaderValidationRefusal.BundleVariantUnknown, wrongVariant.Reason);
            Assert.Equal("step", wrongVariant.Label);
        }

        internal static JsonObject ComputeRecord(string id, string variant, uint x, string? defect = null, uint y = 4, uint z = 2)
        {
            uint[] main = [(5u << 16) | 15u, 5u, 1u, 0x6e69616du, 0u];
            uint[] literal = [(6u << 16) | 16u, 1u, 17u, x, y, z];
            uint[] specialized = [(6u << 16) | 331u, 1u, 38u, 2u, 3u, 4u];
            uint[] instructions = defect switch
            {
                "LocalSizeId" => [.. main, .. specialized],
                "mixed LocalSize modes" => [.. main, .. specialized, .. literal],
                "no LocalSize" => main,
                "duplicate LocalSize" => [.. main, .. literal, .. literal],
                "extra LocalSize operand" => [.. main, (7u << 16) | 16u, .. literal[1..], 1u],
                "other entry owns LocalSize" => [.. main, literal[0], 2u, .. literal[2..]],
                "wrong entry name" => [.. main[..3], 0x706f7473u, 0u, .. literal],
                "wrong execution model" => [main[0], 0u, .. main[2..], .. literal],
                "second entry point" => [.. main, main[0], 5u, 2u, 0x706f7473u, 0u, .. literal],
                "missing entry point" => literal,
                "trailing malformed instruction" => [.. main, .. literal, 0u],
                _ => [.. main, .. literal],
            };
            uint[] words = defect is null or "specialized WorkgroupSize" or "constant WorkgroupSize"
                ? WorkgroupModule(main, literal, defect != "constant WorkgroupSize", defect is not null)
                : [0x07230203u, 0x00010300u, 0u, 8u, 0u, .. instructions];
            var bytes = new byte[words.Length * 4];
            for (int i = 0; i < words.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i]);
            return new JsonObject
            {
                ["id"] = id,
                ["variant"] = variant,
                ["kind"] = "compute",
                ["computePreciseMath"] = false,
                ["bindings"] = new JsonArray(),
                ["workgroupSize"] = new JsonArray(x, y, z),
                ["compute"] = new JsonObject
                {
                    ["entryPoint"] = "computeMain",
                    ["spirv"] = Convert.ToBase64String(bytes),
                    ["msl"] = "compute msl",
                    ["hlsl"] = "compute hlsl",
                },
            };
        }

        static uint[] WorkgroupModule(uint[] main, uint[] localSize, bool specialized, bool decorateWorkgroup)
        {
            uint[] specId = specialized ? [(4u << 16) | 71u, 6u, 1u, 0u] : [];
            uint[] builtin = decorateWorkgroup ? [(4u << 16) | 71u, 9u, 11u, 25u] : [];
            uint xConstantOpcode = specialized ? 50u : 43u;
            uint vectorConstantOpcode = specialized ? 51u : 44u;
            return
            [
                0x07230203u, 0x00010300u, 0u, 11u, 0u,
                (2u << 16) | 17u, 1u,
                (3u << 16) | 14u, 0u, 1u,
                .. main, .. localSize, .. specId, .. builtin,
                (2u << 16) | 19u, 2u,
                (3u << 16) | 33u, 3u, 2u,
                (4u << 16) | 21u, 4u, 32u, 0u,
                (4u << 16) | 23u, 5u, 4u, 3u,
                (4u << 16) | xConstantOpcode, 4u, 6u, 2u,
                (4u << 16) | 43u, 4u, 7u, 1u,
                (6u << 16) | vectorConstantOpcode, 5u, 9u, 6u, 7u, 7u,
                (5u << 16) | 54u, 2u, 1u, 0u, 3u,
                (2u << 16) | 248u, 10u,
                (1u << 16) | 253u,
                (1u << 16) | 56u,
            ];
        }

        [Theory]
        [InlineData(2, 2)]
        [InlineData(0, 0)]
        public void Refuses_bindings_that_do_not_form_a_layout_as_corrupt(int sampBinding, int refusedBinding)
        {
            var json = ValidBundleJson.Replace(
                "\"name\": \"Samp\", \"set\": 0, \"binding\": 1", $"\"name\": \"Samp\", \"set\": 0, \"binding\": {sampBinding}");
            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBundle.Load(Utf8(json), "test"));
            Assert.Equal(ShaderValidationRefusal.BundleCorrupt, ex.Reason);
            Assert.Equal("sprite", ex.Label);
            Assert.Equal(0, ex.Set);
            Assert.Equal(refusedBinding, ex.Binding);
        }

        [Fact]
        public void Refuses_an_assembly_without_an_embedded_bundle_by_resource_name()
        {
            var assembly = typeof(Assert).Assembly;
            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBundle.FromAssembly(assembly));
            Assert.Equal(ShaderValidationRefusal.BundleMissing, ex.Reason);
            Assert.Equal(assembly.GetName().Name + ".khaoz.shaders.json", ex.Label);
        }

        static string WithFirstProgramRepeated()
        {
            var bundle = JsonNode.Parse(ValidBundleJson)!;
            var programs = bundle["programs"]!.AsArray();
            programs.Add(programs[0]!.DeepClone());
            return bundle.ToJsonString();
        }
    }
}
