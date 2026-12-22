using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace KhaozEngine.Tests.Native;

public static class NativeTestProcess
{
    public static Task<string> Run(Assembly entryAssembly, IReadOnlyDictionary<string, string?> environment,
        string? nativeFixture, params string[] args) =>
        RunChild(entryAssembly, environment, nativeFixture, nativeFixture is not null, args);

    public static Task<string> RunWithNativeAsset(Assembly entryAssembly, IReadOnlyDictionary<string, string?> environment,
        string? nativeAsset, params string[] args) =>
        RunChild(entryAssembly, environment, nativeAsset, true, args);

    public static Task<string> RunWithoutLibrary(Assembly entryAssembly, params string[] args) =>
        RunChild(entryAssembly, new Dictionary<string, string?>(), null, true, args);

    private static async Task<string> RunChild(Assembly entryAssembly, IReadOnlyDictionary<string, string?> environment,
        string? nativeFixture, bool isolate, string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        DirectoryInfo? isolated = isolate ? Directory.CreateTempSubdirectory("ke-native-test-") : null;
        try
        {
            string output = AppContext.BaseDirectory;
            if (isolated is not null)
            {
                StageFixture(output, isolated.FullName, nativeFixture);
                output = isolated.FullName;
            }

            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = output,
            };
            foreach (var entry in environment) start.Environment[entry.Key] = entry.Value;
            if (isolated is not null)
            {
                start.Environment.Remove("LD_LIBRARY_PATH");
                start.Environment.Remove("DYLD_LIBRARY_PATH");
                start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
            }

            start.ArgumentList.Add(Path.Combine(output, entryAssembly.GetName().Name + ".dll"));
            foreach (string arg in args)
                start.ArgumentList.Add(arg);

            using Process child = Process.Start(start) ?? throw new InvalidOperationException("The native probe did not start.");
            Task<string> result = child.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> error = child.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await child.WaitForExitAsync(timeout.Token);
                Assert.True(child.ExitCode == 0, $"Native probe {string.Join('/', args)} exited {child.ExitCode}. {await error}");
                return (await result).Trim();
            }
            catch (OperationCanceledException)
            {
                if (!child.HasExited)
                    child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
                throw;
            }
        }
        finally
        {
            isolated?.Delete(recursive: true);
        }
    }

    private static void StageFixture(string output, string destination, string? fixture)
    {
        string library = LibraryFile("khaoz_native");
        foreach (string file in Directory.EnumerateFiles(output))
            if (Path.GetFileName(file) != library)
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        string relativeAssets = Path.Combine("runtimes", RuntimeInformation.RuntimeIdentifier, "native");
        string asset = Path.Combine(destination, relativeAssets);
        Directory.CreateDirectory(asset);
        string originalAssets = Path.Combine(output, relativeAssets);
        if (Directory.Exists(originalAssets))
            foreach (string file in Directory.EnumerateFiles(originalAssets))
                if (Path.GetFileName(file) != library)
                    File.Copy(file, Path.Combine(asset, Path.GetFileName(file)));
        if (fixture is not null) File.Copy(fixture, Path.Combine(asset, library));
    }

    public static string LibraryFile(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";
}
