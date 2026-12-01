using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Hosted FXC listings and source pins for the opaque foliage fragment variants.</summary>
public sealed class FoliageOpaqueDxbcFixtureTests
{
    internal static ShippedGraphicsProgram[] Programs =>
    [
        new("FoliageOpaque", ShaderSources.FoliageVert, ShaderSources.FoliageOpaqueFrag),
        new("FoliageOpaqueMotion", ShaderSources.FoliageMotionVert, ShaderSources.FoliageOpaqueMotionFrag),
        new("FoliageOpaqueVisibility", ShaderSources.FoliageVert,
            ShadowVisibilityTargets.Fragment(ShaderSources.FoliageOpaqueFrag, motion: false)),
        new("FoliageOpaqueMotionVisibility", ShaderSources.FoliageMotionVert,
            ShadowVisibilityTargets.Fragment(ShaderSources.FoliageOpaqueMotionFrag, motion: true)),
    ];

    public static IEnumerable<object[]> Cases => Programs.Select(program => new object[] { program.Name });
    static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "foliage-opaque-dxbc");
    static string BundledFixtures => Path.Combine(Fixtures, "bundled");

    [Fact]
    public void FixturesCoverExactlyTheShippedOpaqueFoliageKeys()
    {
        var expected = FoliageFxcKey.Opaque
            .SelectMany(key => new[] { key.FixtureName + ".hlsl.pin", key.FixtureName + ".dxbc.gz" })
            .Order(StringComparer.Ordinal);
        string[] pins = (Directory.Exists(BundledFixtures) ? Directory.GetFiles(BundledFixtures) : [])
            .Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, pins);
    }

    [Theory]
    [MemberData(nameof(D3D11FxcValidationTests.OpaqueFoliageKeys), MemberType = typeof(D3D11FxcValidationTests))]
    public void HostedFxcListingMatchesBundledPayload(string id, string variant)
    {
        var key = new FoliageFxcKey(id, variant);
        GpuShaderProgram program = key.Load();
        string stem = Path.Combine(BundledFixtures, key.FixtureName);
        Assert.Equal(FoliageFxcKey.HlslPin(program), File.ReadAllText(stem + ".hlsl.pin").TrimEnd('\r', '\n'));
        string listing = ReadListing(stem + ".dxbc.gz");
        Assert.Contains("ps_5_0", listing.Split('\n'));
        Assert.EndsWith("\n", listing, StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
            Assert.Equal(listing, DisassembleBundledFragment(program));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static string DisassembleBundledFragment(GpuShaderProgram program)
    {
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        return D3D11FxcValidationTests.Disassemble(compiled.FragmentDxbc).ReplaceLineEndings("\n");
    }

    [Fact]
    public void FixturesCoverTheFourHistoricalOpaqueFoliageVariants()
    {
        Assert.Equal(4, Programs.Length);
        string[] expected = Programs.SelectMany(program => new[] { program.Name + ".dxbc.gz",
            program.Name + ".glsl.sha256" }).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, Directory.GetFiles(Fixtures).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void HostedFxcListingMatchesCurrentSource(string name)
    {
        string source = Programs.Single(program => program.Name == name).FragmentGlsl;
        Assert.Equal(TemporalVisibilityFrozenD.Sha256(source), File.ReadAllText(Path.Combine(Fixtures, name + ".glsl.sha256")).Trim());
        string listing = ReadListing(Path.Combine(Fixtures, name + ".dxbc.gz"));
        Assert.Contains("ps_5_0", listing);
        if (OperatingSystem.IsWindows())
            Assert.Equal(listing, D3D11FxcValidationTests.Disassemble(source, name).ReplaceLineEndings("\n"));
    }

    static string ReadListing(string path)
    {
        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd();
    }
}
