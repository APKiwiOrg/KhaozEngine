using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Benchmarks.Items;
using Xunit;

namespace KhaozEngine.Tests.Benchmarks;

internal readonly record struct BenchmarkRun(int ExitCode, string Output, string Error);

/// <summary>Runs a mode of the benchmark program in a process of its own.</summary>
// The modes write to the console, set the exit code of their process or measure all of its memory.
internal static class BenchmarkProcess
{
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    internal static async Task<BenchmarkRun> RunAsync(string mode)
    {
        string benchmarks = typeof(ResidentMemory).Assembly.Location;
        string runtimeConfig = Path.ChangeExtension(benchmarks, ".runtimeconfig.json");
        Assert.True(File.Exists(runtimeConfig), $"Benchmark runtime config is missing beside {benchmarks}.");

        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(benchmarks);
        start.ArgumentList.Add(mode);

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"The benchmark mode {mode} did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(Limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"The benchmark mode {mode} did not end within {Limit}.\n{await output}\n{await error}");
        }

        return new BenchmarkRun(process.ExitCode, await output, await error);
    }
}
