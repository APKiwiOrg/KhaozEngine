using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalDxbcCapture
{
    internal static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-visibility-dxbc-active");

    internal static IEnumerable<(string ProgramId, string Variant)> Roster()
        => File.ReadLines(Path.Combine(DirectoryPath, "roster.txt"))
            .Select(line => line.Split(' '))
            .Select(parts => (parts[0], parts[1] == "-" ? "" : parts[1]));

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
