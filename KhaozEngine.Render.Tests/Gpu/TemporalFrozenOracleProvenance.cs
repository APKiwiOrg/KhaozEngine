using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KhaozEngine.Tests.Gpu;

internal sealed record TemporalFrozenOracleProvenance(
    TemporalFrozenOracleProvenance.CompilerIdentity Compiler, string PayloadSha256, string VertexSourceSha256,
    TemporalFrozenOracleProvenance.FragmentInput[] Fragments)
{
    internal const string FileName = "temporal-oracles.provenance.json";

    internal sealed record CompilerIdentity(string Toolchain, string Runtime, string ShadercBinarySha256,
        string SpirvCrossBinarySha256, string SpirvOptions, string MetalOptions, string HlslOptions);

    internal sealed record FragmentInput(string Id, string Variant, string SourceSha256, string MetalSourceSha256)
    {
        internal static FragmentInput From(TemporalFrozenOraclePrograms.Input input) =>
            new(input.Id, input.Variant, Sha256(input.Fragment), Sha256(input.MetalFragment ?? input.Fragment));
    }

    internal static TemporalFrozenOracleProvenance Read() =>
        JsonSerializer.Deserialize<TemporalFrozenOracleProvenance>(File.ReadAllBytes(FixturePath(FileName)))
        ?? throw new InvalidDataException("The frozen temporal oracle capture record is empty.");

    internal static string FixturePath(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-visibility-frozen", file);
    internal static string Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text));
    internal static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
