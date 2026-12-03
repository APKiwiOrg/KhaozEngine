using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalDxbcCapture
{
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

    internal static string LoadFragment(string programId, string variant)
    {
        using var stream = File.OpenRead(FragmentPath(programId, variant) + ".dxbc.gz");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd();
    }
}
