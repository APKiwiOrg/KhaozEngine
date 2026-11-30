using System;
using System.IO;
using System.Linq;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderBundleCacheTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"khaozengine-stage-cache-tests-{Guid.NewGuid():N}");
    private string Cache => Path.Combine(_folder, "cache");

    [Theory]
    [InlineData("")]
    [InlineData("compute")]
    public void Warm_cache_matches_clean_serial_bundle_bytes(string fixture)
    {
        var manifest = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture, "programs.json");
        var serial = BuildUncached(manifest, degree: "1");
        var parallel = BuildUncached(manifest, degree: "4");
        var cold = BuildCached(manifest);
        var warm = BuildCached(manifest);

        Assert.Equal(serial, parallel);
        Assert.Equal(serial, cold);
        Assert.Equal(serial, warm);
    }

    [Fact]
    public void Editing_an_imported_module_invalidates_its_cached_output()
    {
        var sources = BundleBuildTests.CopyFamilyFixture(Path.Combine(_folder, "sources"));
        var manifest = Path.Combine(sources, "programs.json");
        var before = BuildCached(manifest);
        Assert.Equal(BuildUncached(manifest, degree: "1"), BuildCached(manifest));
        File.WriteAllText(Path.Combine(sources, "khaoz", "shared.slang"), """
            module "khaoz.shared";
            public float4 sharedColor() { return float4(0.0, 0.5, 0.0, 1.0); }
            """);

        var warm = BuildCached(manifest);
        var clean = BuildUncached(manifest, degree: "1");

        Assert.False(before.AsSpan().SequenceEqual(clean));
        Assert.Equal(clean, warm);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_damaged_cache_entry_is_replaced_without_changing_the_bundle(bool truncate)
    {
        var manifest = Path.Combine(AppContext.BaseDirectory, "Fixtures", "compute", "programs.json");
        var clean = BuildUncached(manifest, degree: "1");
        Assert.Equal(clean, BuildCached(manifest));
        var entry = Directory.GetFiles(Cache, "*.stage").Order(StringComparer.Ordinal).First();
        var intact = File.ReadAllBytes(entry);
        var damaged = truncate ? intact[..(intact.Length / 2)] : (byte[])intact.Clone();
        if (!truncate)
            damaged[^1] ^= 0xff;
        File.WriteAllBytes(entry, damaged);

        var warm = BuildCached(manifest);

        Assert.Equal(clean, warm);
        Assert.False(damaged.AsSpan().SequenceEqual(File.ReadAllBytes(entry)));
    }

    private static byte[] BuildUncached(string manifest, string degree)
    {
        var slangc = BundleBuildTests.PinnedSlangc.Value;
        var pins = SlangcPins.Load(Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"));
        return ShaderBundleBuilder.Build(manifest, slangc, pins.Version,
            name => name == "KHAOZ_SHADER_BUILD_JOBS" ? degree : Environment.GetEnvironmentVariable(name), TextWriter.Null);
    }

    private byte[] BuildCached(string manifest)
    {
        var output = Path.Combine(_folder, "bundle.json");
        using var error = new StringWriter();
        var exit = Program.Run(
            [
                "--manifest", manifest, "--out", output,
                "--pins", Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"),
                "--slangc", BundleBuildTests.PinnedSlangc.Value, "--cache-dir", Cache,
            ],
            TextWriter.Null, error);
        Assert.True(exit == 0, error.ToString());
        return File.ReadAllBytes(output);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}
