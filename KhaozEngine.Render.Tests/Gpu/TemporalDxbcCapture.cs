using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalDxbcCapture
{
    sealed record Capture(string Profile, string Entry, string Flags, string HlslSha256, string ListingSha256, int Lines);

    static readonly Lazy<Dictionary<string, Capture>> Captures = new(() =>
        JsonSerializer.Deserialize<Dictionary<string, Capture>>(File.ReadAllText(Path.Combine(DirectoryPath, "capture.json")),
            JsonSerializerOptions.Web) ?? throw new InvalidDataException("The temporal capture manifest is empty."));

    internal static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-visibility-dxbc-active");

    internal static IEnumerable<(string ProgramId, string Variant)> Roster()
        => File.ReadLines(Path.Combine(DirectoryPath, "roster.txt"))
            .Select(line => line.Split(' '))
            .Select(parts => (parts[0], parts[1] == "-" ? "" : parts[1]));

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static GpuShaderProgram Program(string programId, string variant)
        => programId.StartsWith("temporal.", StringComparison.Ordinal)
            ? Render3DShaderBundle.Get(programId, variant)
            : TemporalDetailFixturePrograms.Bundle.Get(programId, variant);

    internal static IEnumerable<GpuShaderProgram> ProductionPrograms()
        => Roster().Where(key => key.ProgramId.StartsWith("temporal.", StringComparison.Ordinal))
            .Select(key => Program(key.ProgramId, key.Variant));

    internal static string FragmentPath(string programId, string variant)
        => Path.Combine(DirectoryPath, $"{programId}.{(variant.Length == 0 ? "default" : variant)}.fragment");

    internal static IEnumerable<string> CapturedFragments => Captures.Value.Keys;

    internal static bool MatchesCapture(GpuShaderProgram program, string listing)
    {
        string path = FragmentPath(program.Id, program.Variant);
        string source = Hash(program.Fragment.Hlsl);
        return Captures.Value.TryGetValue(Path.GetFileName(path), out var capture)
            && capture.HlslSha256 == source && File.ReadAllText(path + ".hlsl.sha256").Trim() == source
            && capture.Profile == "ps_5_0" && capture.Entry == program.Fragment.EntryPoint
            && capture.Flags == "00008000"
            && listing.Count(character => character == '\n') + 1 == capture.Lines
            && Hash(listing) == capture.ListingSha256;
    }

    internal static string LoadFragment(string programId, string variant)
    {
        using var stream = File.OpenRead(FragmentPath(programId, variant) + ".dxbc.gz");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd();
    }
}
