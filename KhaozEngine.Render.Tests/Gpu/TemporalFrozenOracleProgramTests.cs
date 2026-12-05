using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalFrozenArchive : IDisposable
{
    readonly JsonDocument _document;

    public TemporalFrozenArchive()
    {
        using var file = File.OpenRead(TemporalFrozenOracleProvenance.FixturePath(TemporalFrozenOraclePrograms.Artifact));
        using var decompressed = new GZipStream(file, CompressionMode.Decompress);
        _document = JsonDocument.Parse(decompressed);
    }

    internal JsonElement Root => _document.RootElement;

    public void Dispose() => _document.Dispose();
}

public sealed class TemporalFrozenOracleProgramTests(TemporalFrozenArchive archive) : IClassFixture<TemporalFrozenArchive>
{
    [Fact]
    public void FrozenSourcesAndPrebuiltProgramsMatchTheCaptureRecord()
    {
        if (Environment.GetEnvironmentVariable("KE_CAPTURE_TEMPORAL_ORACLES") is { Length: > 0 } destination)
        {
            TemporalFrozenOracleCapture.Write(destination);
            return;
        }

        var provenance = TemporalFrozenOracleProvenance.Read();
        var inputs = TemporalFrozenOraclePrograms.Inputs().ToArray();
        using var file = File.OpenRead(TemporalFrozenOracleProvenance.FixturePath(TemporalFrozenOraclePrograms.Artifact));
        using var decompressed = new GZipStream(file, CompressionMode.Decompress);
        var refusal = Assert.Throws<ShaderValidationException>(() =>
            GpuShaderBundle.Load(decompressed, TemporalFrozenOraclePrograms.Artifact));
        Assert.Equal((ShaderValidationRefusal.BundleFormatUnsupported, TemporalFrozenOraclePrograms.Artifact, (int?)2),
            (refusal.Reason, refusal.Label, refusal.FormatVersion));
        Assert.Equal(provenance.Compiler.Toolchain, TemporalFrozenOraclePrograms.CapturedCompiler);
        Assert.Equal(provenance.VertexSourceSha256, TemporalFrozenOracleProvenance.Sha256(TemporalVisibilityFrozenDClosure.FullscreenVertex));
        Assert.Equal(provenance.Fragments, inputs.Select(TemporalFrozenOracleProvenance.FragmentInput.From));
        Assert.Equal(inputs.Select(input => (input.Id, input.Variant)).Order(), TemporalFrozenOraclePrograms.Roster.Order());
    }

    public static TheoryData<string, string> FrozenProgramKeys()
    {
        var keys = new TheoryData<string, string>();
        foreach (var input in TemporalFrozenOraclePrograms.Inputs())
            keys.Add(input.Id, input.Variant);
        return keys;
    }

    [Theory]
    [MemberData(nameof(FrozenProgramKeys))]
    public void FrozenGraphicsCarrierPreservesTheCapturedRecord(string id, string variant)
    {
        Assert.Equal(2, archive.Root.GetProperty("version").GetInt32());
        var record = Assert.Single(archive.Root.GetProperty("programs").EnumerateArray(), entry =>
            entry.GetProperty("id").GetString() == id && entry.GetProperty("variant").GetString() == variant);
        var program = Assert.Single(TemporalFrozenOraclePrograms.Inputs(), input => input.Id == id && input.Variant == variant).Program;

        Assert.Equal((id, variant, record.GetProperty("vertexPreciseMath").GetBoolean()),
            (program.Id, program.Variant, program.VertexPreciseMath));
        var capturedBindings = record.GetProperty("bindings").EnumerateArray().Select(binding => new GpuShaderBinding(
            binding.GetProperty("name").GetString()!, binding.GetProperty("set").GetInt32(),
            binding.GetProperty("binding").GetInt32(), Enum.Parse<GpuResourceKind>(binding.GetProperty("kind").GetString()!),
            binding.GetProperty("metal").GetInt32(), binding.GetProperty("hlsl").GetInt32()));
        Assert.Equal(capturedBindings.OrderBy(binding => binding.Set).ThenBy(binding => binding.Binding), program.Bindings);
        AssertStage(record.GetProperty("vertex"), program.Vertex);
        AssertStage(record.GetProperty("fragment"), program.Fragment);
    }

    static void AssertStage(JsonElement captured, GpuShaderStageCode loaded)
    {
        Assert.Equal(captured.GetProperty("entryPoint").GetString(), loaded.EntryPoint);
        Assert.Equal(captured.GetProperty("spirv").GetBytesFromBase64(), loaded.Spirv.ToArray());
        Assert.Equal(Encoding.UTF8.GetBytes(captured.GetProperty("msl").GetString()!), Encoding.UTF8.GetBytes(loaded.Msl));
        Assert.Equal(Encoding.UTF8.GetBytes(captured.GetProperty("hlsl").GetString()!), Encoding.UTF8.GetBytes(loaded.Hlsl));
    }

    [Theory]
    [InlineData("stage changed")]
    [InlineData("different version")]
    [InlineData("compute record")]
    public void FrozenCarrierRequiresVerifiedV2Graphics(string defect)
    {
        string expectedSha256 = TemporalFrozenOracleProvenance.Read().PayloadSha256;
        byte[] original = Encoding.UTF8.GetBytes(archive.Root.GetRawText());
        Assert.Equal(expectedSha256, TemporalFrozenOracleProvenance.Sha256(original));
        var changed = JsonNode.Parse(original)!;
        switch (defect)
        {
            case "stage changed":
                changed["programs"]![0]!["vertex"]!["entryPoint"] = "changed";
                break;
            case "different version":
                changed["version"] = GpuShaderBundle.FormatVersion;
                break;
            case "compute record":
                changed["programs"]!.AsArray().Add(GpuShaderBundleTests.ComputeRecord("unexpected", "", 8));
                break;
        }
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(changed);
        if (defect != "stage changed")
            expectedSha256 = TemporalFrozenOracleProvenance.Sha256(payload);

        Assert.Throws<InvalidDataException>(() => TemporalFrozenOracleCarrier.Load(payload, expectedSha256));
    }
}
