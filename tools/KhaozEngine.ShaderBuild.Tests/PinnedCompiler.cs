using System;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>The pinned slangc, which the tool unpacks in a process of its own when this machine has none yet.</summary>
internal static class PinnedCompiler
{
    private static readonly Lazy<bool> Cached = new(FillCache);

    internal static string PinsPath { get; } = Path.Combine(AppContext.BaseDirectory, "slangc.pins.json");

    internal static ResolvedSlangc Resolve(string? slangcOverride = null)
    {
        if (string.IsNullOrEmpty(slangcOverride))
            RequireCached();
        return SlangcResolver.ResolveToolchain(SlangcPins.Load(PinsPath), slangcOverride, SlangcResolver.DefaultCacheRoot());
    }

    /// <summary>Comes before a build in this process that finds the compiler itself.</summary>
    internal static void RequireCached() => _ = Cached.Value;

    // A compiler unpacked by this process has the problem that ExecutableStub describes.
    private static bool FillCache()
    {
        var folder = Directory.CreateTempSubdirectory("khaozengine-pinned-compiler-").FullName;
        try
        {
            var manifest = Path.Combine(folder, "programs.json");
            File.WriteAllText(manifest, """{"programs":[]}""");
            // The empty --slangc keeps an override of this machine out.
            var (exitCode, _, error) = ToolProcess.Run(
                Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                [typeof(SlangcResolver).Assembly.Location, "--manifest", manifest, "--out", Path.Combine(folder, "bundle.json"),
                    "--pins", PinsPath, "--slangc", ""]);
            Assert.True(exitCode == 0, error);
            return true;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
