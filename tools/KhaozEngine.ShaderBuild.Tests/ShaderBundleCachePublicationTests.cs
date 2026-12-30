using System;
using System.IO;
using System.Linq;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderBundleCachePublicationTests : ShaderBundleCacheCase
{
    [Fact]
    public void Strict_diagnostics_refuse_a_successful_compile_without_replacing_the_bundle()
    {
        var folder = BundleBuildCase.CopyFragmentTargetFixture(Path.Combine(_folder, "diagnostics"));
        var manifest = Path.Combine(folder, "programs.json");
        var source = Path.Combine(folder, "precision.slang");
        var output = Path.Combine(_folder, "bundle.json");
        File.WriteAllText(manifest, $$"""
            {"programs":[{"id":"{{BundleBuildCase.FragmentTargetProgram}}","source":"precision.slang",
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
        Assert.Equal(BundleBuildCase.FragmentTargetProgram, refusal.ProgramId);
        Assert.Equal("warning", refusal.Variant);
        Assert.Equal(1, RunBuild(manifest, output, TextWriter.Null, strictDiagnostics: true));
        Assert.Equal(clean, File.ReadAllBytes(output));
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
        var sources = BundleBuildCase.CopyComputeFixture(Path.Combine(_folder, "sources"));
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
}
