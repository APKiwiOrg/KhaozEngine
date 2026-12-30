using System;
using System.IO;
using KhaozEngine.ShaderBuild;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>One class's clean builds: stages shared between its manifests, and the model output bundle it reads twice.</summary>
public sealed class CleanShaderStages : IDisposable
{
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-clean-shader-stages", Guid.NewGuid().ToString("N"));
    private readonly Lazy<(string Version, ResolvedSlangc Slangc)> _toolchain = new(() =>
    {
        var pins = SlangcPins.Load(Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"));
        return (pins.Version, SlangcResolver.ResolveToolchain(pins,
            Environment.GetEnvironmentVariable(SlangcResolver.OverrideVariable), SlangcResolver.DefaultCacheRoot()));
    });
    private readonly Lazy<(int Exit, string Error, byte[] Bundle)> _modelOutputs;

    public CleanShaderStages() => _modelOutputs = new(() => BundleBuildTests.BuildFolder(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "modelOutputs"), Path.Combine(_folder, "model-outputs.json")));

    internal (int Exit, string Error, byte[] Bundle) ModelOutputs => _modelOutputs.Value;

    // Each build has a project cache of its own, so a stage is reused only when its arguments and sources are equal.
    internal byte[] Build(string manifest)
    {
        var project = Path.Combine(_folder, "projects", Guid.NewGuid().ToString("N"));
        var output = Path.Combine(project, "bundle.json");
        var (version, slangc) = _toolchain.Value;
        ShaderBundleBuilder.BuildToFile(manifest, slangc, version, Environment.GetEnvironmentVariable, TextWriter.Null,
            output, project, Path.Combine(_folder, "stages"));
        return File.ReadAllBytes(output);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}
