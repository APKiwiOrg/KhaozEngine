using System;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderBundleCacheInvalidationTests : ShaderBundleCacheCase, IClassFixture<ShaderBundleCacheInvalidationTests.ComputeSeed>
{
    private readonly ComputeSeed _seed;

    public ShaderBundleCacheInvalidationTests(ComputeSeed seed) => _seed = seed;

    [Fact]
    public void Changing_a_Metal_fragment_define_replaces_only_its_cached_payload()
    {
        var folder = BundleBuildCase.CopyFragmentTargetFixture(Path.Combine(_folder, "fragmentTargets"));
        var manifest = Path.Combine(folder, "programs.json");
        WriteManifest("2.0");
        var before = ReadProgram(BuildCached(manifest));

        WriteManifest("4.0");
        var warmBytes = BuildCached(manifest);
        var cleanBytes = BuildUncached(manifest, degree: "1");
        var warm = ReadProgram(warmBytes);

        Assert.NotEqual(before.Fragment.Msl, warm.Fragment.Msl);
        BundleBuildCase.AssertStageBytesEqual(before.Vertex, warm.Vertex);
        Assert.True(before.Fragment.Spirv.Span.SequenceEqual(warm.Fragment.Spirv.Span));
        Assert.Equal(before.Fragment.Hlsl, warm.Fragment.Hlsl);
        Assert.Equal(cleanBytes, warmBytes);

        void WriteManifest(string metalGain) => File.WriteAllText(manifest, $$"""
            {"programs":[{"id":"{{BundleBuildCase.FragmentTargetProgram}}","source":"precision.slang",
              "vertex":"vertexMain","fragment":"fragmentMain","variants":[{"name":"","defines":{"SHARED_GAIN":"3.0"},
              "fragmentTargetDefines":{
                "metal":{"TARGET_GAIN":"{{metalGain}}","USE_HALF":"1"}
              }
            }]}]}
            """);

        static GpuShaderProgram ReadProgram(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes);
            return GpuShaderBundle.Load(stream, "fragment-target-cache").Get(BundleBuildCase.FragmentTargetProgram);
        }
    }

    [Fact]
    public void Editing_an_imported_module_invalidates_its_cached_output()
    {
        var sources = BundleBuildCase.KeepFamilyPrograms(
            BundleBuildCase.CopyFamilyFixture(Path.Combine(_folder, "sources")), "a.one");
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
        var (clean, cold, entries) = _seed.Value;
        Assert.Equal(clean, cold);
        Directory.CreateDirectory(Cache);
        foreach (var path in Directory.GetFiles(entries, "*.stage"))
            File.Copy(path, Path.Combine(Cache, Path.GetFileName(path)));
        var entry = Directory.GetFiles(Cache, "*.stage").Order(StringComparer.Ordinal).First();
        var intact = File.ReadAllBytes(entry);
        var damaged = truncate ? intact[..(intact.Length / 2)] : (byte[])intact.Clone();
        if (!truncate)
            damaged[^1] ^= 0xff;
        File.WriteAllBytes(entry, damaged);

        var warm = BuildCached(ComputeManifest);

        Assert.Equal(clean, warm);
        Assert.False(damaged.AsSpan().SequenceEqual(File.ReadAllBytes(entry)));
    }

    /// <summary>The compute fixture built once without a cache and once cold into entries that no test writes to.</summary>
    public sealed class ComputeSeed : IDisposable
    {
        private readonly string _folder =
            Path.Combine(Path.GetTempPath(), $"khaozengine-stage-cache-seed-{Guid.NewGuid():N}");
        private readonly Lazy<(byte[] Clean, byte[] Cold, string Entries)> _value;

        public ComputeSeed() => _value = new(() =>
        {
            var entries = Path.Combine(_folder, "cache");
            var output = Path.Combine(_folder, "bundle.json");
            using var error = new StringWriter();
            var exit = RunCached(ComputeManifest, output, entries, error, compiler: null, strictDiagnostics: false);
            Assert.True(exit == 0, error.ToString());
            return (BuildUncached(ComputeManifest, degree: "1"), File.ReadAllBytes(output), entries);
        });

        internal (byte[] Clean, byte[] Cold, string Entries) Value => _value.Value;

        public void Dispose()
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, recursive: true);
        }
    }
}
