using System;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class TemporalVisibilityDxbcRealProgramTests
{
    public static TheoryData<string, string> ActiveFragments()
    {
        var rows = new TheoryData<string, string>();
        foreach (var (program, variant) in TemporalDxbcCapture.Roster()) rows.Add(program, variant);
        return rows;
    }

    [Theory, MemberData(nameof(ActiveFragments))]
    public void ActiveFragmentWasCapturedFromBundledHlsl(string programId, string variant)
    {
        GpuShaderProgram program = TemporalDxbcCapture.Program(programId, variant);
        string path = TemporalDxbcCapture.FragmentPath(programId, variant);
        Assert.True(File.Exists(path + ".dxbc.gz"), path);
        Assert.Equal(TemporalDxbcCapture.Hash(program.Fragment.Hlsl), File.ReadAllText(path + ".hlsl.sha256").Trim());
        string listing = TemporalDxbcCapture.LoadFragment(programId, variant);
        if (TemporalActiveDxbcChains.Covers(program))
            output.WriteLine($"Unclassified position chains for {programId}/{variant}: {string.Join(", ", TemporalVisibilityDxbc.Unread(listing))}");
        RequireActiveShape(program, listing);
    }

    internal static void RequireActiveShape(GpuShaderProgram program, string listing)
    {
        Assert.Empty(TemporalActiveDxbc.Inspect(program, listing));
        if (!TemporalActiveDxbcChains.Covers(program)) return;
        string slow = TemporalDxbcCapture.LoadFragment(TemporalActiveDxbcChains.Slow, "");
        string? certified = program.Variant == "checked" ? TemporalDxbcCapture.LoadFragment(program.Id, "certified") : null;
        Assert.Empty(TemporalActiveDxbcChains.Inspect(program, listing, slow, certified));
    }

    [Fact]
    public void BundledCaptureRosterCoversProductionAndBothDecisionWitnesses()
    {
        var expected = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly).Programs
            .Where(program => program.Id.StartsWith("temporal.", StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant))
            .Append(("temporalVisibilityProbe.decision", ""))
            .Append(("temporalVisibilityProbe.decisionSlow", ""));
        var captured = TemporalDxbcCapture.Roster().ToArray();
        Assert.Equal(expected.Order(), captured.Order());

        var nativeSignatures = D3D11FxcValidationTests.TemporalSignatures()
            .Select(row => ((string)row[0], (string)row[1])).ToHashSet();
        Assert.All(captured, key => Assert.Contains(key, nativeSignatures));

        var expectedFiles = captured.SelectMany(key => new[] { ".dxbc.gz", ".hlsl.sha256" }
                .Select(extension => TemporalDxbcCapture.FragmentPath(key.ProgramId, key.Variant) + extension))
            .Order(StringComparer.Ordinal);
        var copied = Directory.EnumerateFiles(TemporalDxbcCapture.DirectoryPath)
            .Where(path => path.EndsWith(".dxbc.gz", StringComparison.Ordinal) || path.EndsWith(".hlsl.sha256", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(expectedFiles, copied);
    }
}
