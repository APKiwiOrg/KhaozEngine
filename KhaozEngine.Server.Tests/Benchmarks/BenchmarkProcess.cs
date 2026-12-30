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
internal static class BenchmarkProcess
{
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return new BenchmarkRun(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
