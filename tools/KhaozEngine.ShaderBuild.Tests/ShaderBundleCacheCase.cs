using System;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>Builds through the command line into a project cache of the test's own, or without one.</summary>
public abstract class ShaderBundleCacheCase : IDisposable
{
    protected static readonly string PinsPath = Path.Combine(AppContext.BaseDirectory, "slangc.pins.json");
    protected readonly string _folder = Path.Combine(Path.GetTempPath(), $"khaozengine-stage-cache-tests-{Guid.NewGuid():N}");
    protected string Cache => Path.Combine(_folder, "cache");
    protected static string ComputeManifest => Path.Combine(AppContext.BaseDirectory, "Fixtures", "compute", "programs.json");

    protected static byte[] BuildUncached(string manifest, string degree)
    {
        var pins = SlangcPins.Load(PinsPath);
        return ShaderBundleBuilder.Build(manifest, ResolvePinnedCompiler(pins), pins.Version,
            name => name == "KHAOZ_SHADER_BUILD_JOBS" ? degree : Environment.GetEnvironmentVariable(name), TextWriter.Null);
    }

    protected static string ResolvePinnedCompiler(SlangcPins pins) =>
        SlangcResolver.Resolve(pins, slangcOverride: null, SlangcResolver.DefaultCacheRoot());

    protected byte[] BuildCached(string manifest)
    {
        var output = Path.Combine(_folder, "bundle.json");
        using var error = new StringWriter();
        var exit = RunBuild(manifest, output, error);
        Assert.True(exit == 0, error.ToString());
        return File.ReadAllBytes(output);
    }

    protected int RunBuild(string manifest, string output, TextWriter error, string? compiler = null,
        bool strictDiagnostics = false) => RunCached(manifest, output, Cache, error, compiler, strictDiagnostics);

    protected static int RunCached(string manifest, string output, string cache, TextWriter error, string? compiler,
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
}
