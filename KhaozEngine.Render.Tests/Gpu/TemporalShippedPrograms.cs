using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The shipped temporal fragment programs, named by the roster in the fixtures.</summary>
internal static class TemporalShippedPrograms
{
    internal static IEnumerable<(string ProgramId, string Variant)> Roster()
        => File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-visibility-roster.txt"))
            .Select(line => line.Split(' '))
            .Select(parts => (parts[0], parts[1] == "-" ? "" : parts[1]));

    public static TheoryData<string, string> Rows()
    {
        var rows = new TheoryData<string, string>();
        foreach (var (program, variant) in Roster()) rows.Add(program, variant);
        return rows;
    }

    internal static GpuShaderProgram Program(string programId, string variant)
        => programId.StartsWith("temporal.", StringComparison.Ordinal)
            ? Render3DShaderBundle.Get(programId, variant)
            : TemporalDetailFixturePrograms.Bundle.Get(programId, variant);

    internal static IEnumerable<GpuShaderProgram> ProductionPrograms()
        => Roster().Where(key => key.ProgramId.StartsWith("temporal.", StringComparison.Ordinal))
            .Select(key => Program(key.ProgramId, key.Variant));

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
