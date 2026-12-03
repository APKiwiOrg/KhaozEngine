using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Hosted FXC listings and source pins for the opaque foliage fragment variants.</summary>
public sealed class FoliageOpaqueDxbcFixtureTests
{
    static (string Name, string SourceHash, string ListingHash)[] Historical =>
    [
        ("FoliageOpaque", "30ef5c3d84adec5ee2acd55143472a536865a0cb466502c4cc3008dbf00cfd62",
            "c0702878ef2dce9a5e36fd38c077fe5da1149311890ab7e837fd96b0a8d63f8b"),
        ("FoliageOpaqueMotion", "6d346844fabb8140a3d492446fc1540fd79689f5059a2fa05486a73da775fb93",
            "62c0b368b059dacae5dd7fb0bb62d80959146b476a40ff676f364b329ce5586d"),
        ("FoliageOpaqueVisibility", "064425cefdc34ea201bfaebffc4b4ab705063e1d356fe064d56c454a5cb6ee49",
            "cadb039d34958deca60721c7f827f43040b9fcebfe7ec64a594c42a7ff61b071"),
        ("FoliageOpaqueMotionVisibility", "caf79f641b9b11bb77bbaa62526a7fa180b0530d23425ee4240e6b3692a94268",
            "941e80a8a1d234be4009ae0a86d647f6f575f798eefe7ba53d4272686ff7a77f"),
    ];

    public static IEnumerable<object[]> HistoricalCases =>
        Historical.Select(row => new object[] { row.Name, row.SourceHash, row.ListingHash });

    static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "foliage-opaque-dxbc");
    static string BundledFixtures => Path.Combine(Fixtures, "bundled");
    static string Archive => Path.Combine(Fixtures, "archive");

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
        var expected = Historical.SelectMany(row => new[] { row.Name + ".dxbc.gz", row.Name + ".glsl.sha256" })
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected, Directory.GetFiles(Archive).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(HistoricalCases))]
    public void HistoricalPinsAndListingsStayFrozen(string name, string sourceHash, string listingHash)
    {
        string stem = Path.Combine(Archive, name);
        Assert.Equal(sourceHash, File.ReadAllText(stem + ".glsl.sha256").TrimEnd('\r', '\n'));
        using var input = File.OpenRead(stem + ".dxbc.gz");
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        Assert.Equal(listingHash, Convert.ToHexStringLower(SHA256.HashData(gzip)));
    }

    static string ReadListing(string path)
    {
        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd();
    }
}
