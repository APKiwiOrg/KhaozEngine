using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JoltSpike.Cost;

internal static class CostFixtures
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
    };

    internal static string PathFor(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    internal static T Read<T>(string path) => Read<T>(File.ReadAllBytes(path));

    internal static T Read<T>(ReadOnlySpan<byte> source) => JsonSerializer.Deserialize<T>(source, Json)
        ?? throw new InvalidDataException("The cost fixture is empty.");

    internal static string Digest<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(value, Json)));
}
