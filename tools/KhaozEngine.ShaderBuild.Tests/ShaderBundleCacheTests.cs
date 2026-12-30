using System;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderBundleCacheTests : IDisposable, IClassFixture<ShaderBundleCacheTests.ComputeSeed>
{
    private static readonly string PinsPath = Path.Combine(AppContext.BaseDirectory, "slangc.pins.json");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"khaozengine-stage-cache-tests-{Guid.NewGuid():N}");
    private string Cache => Path.Combine(_folder, "cache");
    private static string ComputeManifest => Path.Combine(AppContext.BaseDirectory, "Fixtures", "compute", "programs.json");
    private readonly ComputeSeed _seed;

    public ShaderBundleCacheTests(ComputeSeed seed) => _seed = seed;

    [Theory]
    [InlineData("")]
    [InlineData("compute")]
    [InlineData("fragmentTargets")]
    public void Warm_cache_matches_clean_serial_bundle_bytes(string fixture)
    {
        var manifest = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture, "programs.json");
        var serial = BuildUncached(manifest, degree: "1");
        var parallel = BuildUncached(manifest, degree: "4");
        var cold = BuildCached(manifest);
        Assert.NotEmpty(Directory.GetFiles(Cache, "*.stage"));
        var warm = BuildCached(manifest);

        Assert.Equal(serial, parallel);
        Assert.Equal(serial, cold);
        Assert.Equal(serial, warm);
    }

    [Fact]
    public void Changing_a_Metal_fragment_define_replaces_only_its_cached_payload()
    {
        var folder = BundleBuildTests.CopyFragmentTargetFixture(Path.Combine(_folder, "fragmentTargets"));
        var manifest = Path.Combine(folder, "programs.json");
        WriteManifest("2.0");
        var before = ReadProgram(BuildCached(manifest));

        WriteManifest("4.0");
        var warmBytes = BuildCached(manifest);
        var cleanBytes = BuildUncached(manifest, degree: "1");
        var warm = ReadProgram(warmBytes);

        Assert.NotEqual(before.Fragment.Msl, warm.Fragment.Msl);
        BundleBuildTests.AssertStageBytesEqual(before.Vertex, warm.Vertex);
        Assert.True(before.Fragment.Spirv.Span.SequenceEqual(warm.Fragment.Spirv.Span));
        Assert.Equal(before.Fragment.Hlsl, warm.Fragment.Hlsl);
        Assert.Equal(cleanBytes, warmBytes);

        void WriteManifest(string metalGain) => File.WriteAllText(manifest, $$"""
            {"programs":[{"id":"{{BundleBuildTests.FragmentTargetProgram}}","source":"precision.slang",
              "vertex":"vertexMain","fragment":"fragmentMain","variants":[{"name":"","defines":{"SHARED_GAIN":"3.0"},
              "fragmentTargetDefines":{
                "metal":{"TARGET_GAIN":"{{metalGain}}","USE_HALF":"1"}
              }
            }]}]}
            """);

        static GpuShaderProgram ReadProgram(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes);
            return GpuShaderBundle.Load(stream, "fragment-target-cache").Get(BundleBuildTests.FragmentTargetProgram);
        }
    }

    [Fact]
    public void Editing_an_imported_module_invalidates_its_cached_output()
    {
        var sources = BundleBuildTests.KeepFamilyPrograms(
            BundleBuildTests.CopyFamilyFixture(Path.Combine(_folder, "sources")), "a.one");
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

    [Fact]
    public void Strict_diagnostics_refuse_a_successful_compile_without_replacing_the_bundle()
    {
        var folder = BundleBuildTests.CopyFragmentTargetFixture(Path.Combine(_folder, "diagnostics"));
        var manifest = Path.Combine(folder, "programs.json");
        var source = Path.Combine(folder, "precision.slang");
        var output = Path.Combine(_folder, "bundle.json");
        File.WriteAllText(manifest, $$"""
            {"programs":[{"id":"{{BundleBuildTests.FragmentTargetProgram}}","source":"precision.slang",
              "vertex":"vertexMain","fragment":"fragmentMain",
              "variants":[{"name":"warning","defines":{"SHARED_GAIN":"3.0"} }]}]}
            """);
        var clean = BuildCached(manifest);
        File.AppendAllText(source, "\n#if UNDEFINED_DIAGNOSTIC_PROBE\n#endif\n");
        using var diagnostics = new StringWriter();
        Assert.Equal(0, RunBuild(manifest, Path.Combine(_folder, "warning-control.json"), diagnostics));
        Assert.NotEmpty(diagnostics.ToString());

        var pins = SlangcPins.Load(PinsPath);
        var compiler = SlangcResolver.ResolveToolchain(pins, slangcOverride: null, SlangcResolver.DefaultCacheRoot());
        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderBundleBuilder.BuildToFile(manifest, compiler,
            pins.Version, Environment.GetEnvironmentVariable, TextWriter.Null, output, Cache,
            sharedCacheRoot: null, strictDiagnostics: true));
        Assert.Equal(ShaderBuildFailure.StrictDiagnostics, refusal.Failure);
        Assert.Equal(BundleBuildTests.FragmentTargetProgram, refusal.ProgramId);
        Assert.Equal("warning", refusal.Variant);
        Assert.Equal(1, RunBuild(manifest, output, TextWriter.Null, strictDiagnostics: true));
        Assert.Equal(clean, File.ReadAllBytes(output));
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

    [Fact]
    public void A_same_version_compiler_replaced_at_the_override_path_is_used()
    {
        Directory.CreateDirectory(_folder);
        var manifest = ComputeManifest;
        var compiler = Path.Combine(_folder, OperatingSystem.IsWindows() ? "slangc.cmd" : "slangc");
        var pins = SlangcPins.Load(PinsPath);
        var realCompiler = ResolvePinnedCompiler(pins);
        File.WriteAllText(compiler, OperatingSystem.IsWindows()
            ? $"@\"{realCompiler}\" %*\r\n"
            : $"#!/bin/sh\nexec '{realCompiler.Replace("'", "'\\''", StringComparison.Ordinal)}' \"$@\"\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(compiler, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var output = Path.Combine(_folder, "bundle.json");
        using var error = new StringWriter();
        Assert.True(RunBuild(manifest, output, error, compiler) == 0, error.ToString());
        var firstBundle = File.ReadAllBytes(output);

        File.WriteAllText(compiler, OperatingSystem.IsWindows()
            ? $"@if \"%~1\"==\"-version\" (echo {pins.Version}& exit /b 0)\r\n@exit /b 1\r\n"
            : $"#!/bin/sh\nif [ \"$1\" = '-version' ]; then echo '{pins.Version}'; exit 0; fi\nexit 1\n");

        Assert.Equal(1, RunBuild(manifest, output, error, compiler));
        Assert.Equal(firstBundle, File.ReadAllBytes(output));
    }

    [Fact]
    public void A_failed_bundle_replacement_preserves_unused_cache_entries()
    {
        var sources = BundleBuildTests.CopyComputeFixture(Path.Combine(_folder, "sources"));
        var manifest = Path.Combine(sources, "programs.json");
        BuildCached(manifest);
        var entries = Directory.GetFiles(Cache, "*.stage").Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(entries);
        File.WriteAllText(manifest, """{"programs":[]}""");
        var blockedOutput = Path.Combine(_folder, "blocked-output");
        Directory.CreateDirectory(blockedOutput);
        using var error = new StringWriter();

        Assert.Equal(2, RunBuild(manifest, blockedOutput, error));

        Assert.Equal(entries, Directory.GetFiles(Cache, "*.stage").Order(StringComparer.Ordinal));
        Assert.True(RunBuild(manifest, Path.Combine(_folder, "bundle.json"), error) == 0, error.ToString());
        Assert.Empty(Directory.GetFiles(Cache, "*.stage"));
    }

    private static byte[] BuildUncached(string manifest, string degree)
    {
        var pins = SlangcPins.Load(PinsPath);
        return ShaderBundleBuilder.Build(manifest, ResolvePinnedCompiler(pins), pins.Version,
            name => name == "KHAOZ_SHADER_BUILD_JOBS" ? degree : Environment.GetEnvironmentVariable(name), TextWriter.Null);
    }

    private static string ResolvePinnedCompiler(SlangcPins pins) =>
        SlangcResolver.Resolve(pins, slangcOverride: null, SlangcResolver.DefaultCacheRoot());

    private byte[] BuildCached(string manifest)
    {
        var output = Path.Combine(_folder, "bundle.json");
        using var error = new StringWriter();
        var exit = RunBuild(manifest, output, error);
        Assert.True(exit == 0, error.ToString());
        return File.ReadAllBytes(output);
    }

    private int RunBuild(string manifest, string output, TextWriter error, string? compiler = null,
        bool strictDiagnostics = false) => RunCached(manifest, output, Cache, error, compiler, strictDiagnostics);

    private static int RunCached(string manifest, string output, string cache, TextWriter error, string? compiler,
        bool strictDiagnostics)
    {
        string? EnvironmentForBuild(string name) => name switch
        {
            "KHAOZ_SHADER_BUILD_JOBS" => "4",
            SlangcResolver.OverrideVariable => compiler,
            SharedStageStore.Variable => "off",
            _ => Environment.GetEnvironmentVariable(name),
        };
        string[] arguments = ["--manifest", manifest, "--out", output, "--pins", PinsPath, "--cache-dir", cache];
        if (strictDiagnostics) arguments = [.. arguments, "--strict-diagnostics", "true"];
        return Program.Run(arguments, TextWriter.Null, error, EnvironmentForBuild);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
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
