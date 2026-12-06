using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalFrozenOracleCarrier
{
    internal const int ArchiveVersion = 2;

    internal static GpuShaderBundle Load(ReadOnlyMemory<byte> payload, string expectedSha256)
    {
        const string label = TemporalFrozenOraclePrograms.Artifact;
        if (TemporalFrozenOracleProvenance.Sha256(payload.Span) != expectedSha256)
            throw new InvalidDataException($"The prebuilt temporal oracle payload in {label} differs from its capture pin.");

        using var archive = JsonDocument.Parse(payload, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = archive.RootElement;
        var records = root.GetProperty("programs");
        if (root.GetProperty("format").GetString() != GpuShaderBundle.Format
            || root.GetProperty("version").GetInt32() != ArchiveVersion
            || records.EnumerateArray().Any(record => record.GetProperty("kind").GetString() != "graphics"))
            throw new InvalidDataException($"The temporal oracle archive {label} must be a v2 graphics bundle.");

        using var carrier = new MemoryStream();
        using (var writer = new Utf8JsonWriter(carrier))
        {
            writer.WriteStartObject();
            writer.WriteString("format", GpuShaderBundle.Format);
            writer.WriteNumber("version", GpuShaderBundle.FormatVersion);
            writer.WriteString("slangc", root.GetProperty("slangc").GetString());
            writer.WritePropertyName("programs");
            writer.WriteRawValue(records.GetRawText());
            writer.WriteEndObject();
        }
        carrier.Position = 0;
        return GpuShaderBundle.Load(carrier, label);
    }
}
