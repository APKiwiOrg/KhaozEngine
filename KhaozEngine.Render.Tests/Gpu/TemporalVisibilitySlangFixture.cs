using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalVisibilitySlangFixture
{
    static readonly Lazy<GpuShaderBundle> Bundle = new(Build);

    internal static GpuShaderProgram Program(string role, string variant = "") =>
        Bundle.Value.Get("temporalVisibilityProbe." + role, variant);

    static GpuShaderBundle Build()
    {
        string root = RepositoryRoot();
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        string tool = Path.Combine(root, "tools", "KhaozEngine.ShaderBuild", "bin", output.Parent!.Name,
            output.Name, "KhaozEngine.ShaderBuild.dll");
        string fixture = Path.Combine(root, "KhaozEngine.Render.Tests", "Fixtures", "taa-visibility-slang");
        string shaders = Path.Combine(root, "KhaozEngine.Render3D", "Shaders", "khaoz");

        DirectoryInfo work = Directory.CreateTempSubdirectory("taa-visibility-slang-");
        try
        {
            foreach (string name in new[] { "programs.json", "decision.slang", "gather.slang", "math.slang" })
                File.Copy(Path.Combine(fixture, name), Path.Combine(work.FullName, name));
            DirectoryInfo modules = work.CreateSubdirectory("khaoz");
            foreach (string name in new[] { "fullscreen.slang", "temporalVisibility.slang",
                "temporalVisibility.generated.slang", "temporalLockRelease.slang", "temporalPrecision.slang" })
                File.Copy(Path.Combine(shaders, name), Path.Combine(modules.FullName, name));

            string bundlePath = Path.Combine(work.FullName, "bundle.json");
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string argument in new[] { "exec", tool, "--manifest", Path.Combine(work.FullName, "programs.json"),
                "--out", bundlePath, "--pins", Path.Combine(root, "build", "slangc.pins.json") })
                start.ArgumentList.Add(argument);
            if (Environment.GetEnvironmentVariable("SLANGC") is { Length: > 0 } slangc)
            {
                start.ArgumentList.Add("--slangc");
                start.ArgumentList.Add(slangc);
            }

            using Process process = Process.Start(start)!;
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            string diagnostics = stderr.GetAwaiter().GetResult();
            Assert.True(process.ExitCode == 0 && diagnostics.Length == 0, stdout.GetAwaiter().GetResult() + diagnostics);
            using FileStream stream = File.OpenRead(bundlePath);
            return GpuShaderBundle.Load(stream, "standalone temporal visibility fixtures");
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    static string RepositoryRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
}
