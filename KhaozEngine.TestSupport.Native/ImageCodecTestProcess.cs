using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace KhaozEngine.Tests.Native;

public static class ImageCodecTestProcess
{
    public const string CodecVariable = "KE_RUNTIME_IMAGE_CODEC";

    public static async Task<string> Run(Assembly entryAssembly, string provider, bool staleAbi, params string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        DirectoryInfo? isolated = staleAbi ? Directory.CreateTempSubdirectory("ke-image-abi-") : null;
        try
        {
            string output = AppContext.BaseDirectory;
            if (isolated is not null)
            {
                StageStaleAbi(output, isolated.FullName);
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
            start.Environment[CodecVariable] = provider;
            if (isolated is not null)
            {
                start.Environment.Remove("LD_LIBRARY_PATH");
                start.Environment.Remove("DYLD_LIBRARY_PATH");
                start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
            }

            start.ArgumentList.Add(Path.Combine(output, entryAssembly.GetName().Name + ".dll"));
            foreach (string arg in args)
                start.ArgumentList.Add(arg);

            using Process child = Process.Start(start) ?? throw new InvalidOperationException("The image decode probe did not start.");
            Task<string> result = child.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> error = child.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await child.WaitForExitAsync(timeout.Token);
                Assert.True(child.ExitCode == 0, $"Image decode probe {provider}/{string.Join('/', args)} exited {child.ExitCode}. {await error}");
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

    private static void StageStaleAbi(string output, string destination)
    {
        string library = LibraryFile("khaoz_native");
        foreach (string file in Directory.EnumerateFiles(output))
            if (Path.GetFileName(file) != library)
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        string asset = Path.Combine(destination, "runtimes", RuntimeInformation.RuntimeIdentifier, "native");
        Directory.CreateDirectory(asset);
        File.Copy(Path.Combine(output, "ImageCodecTestAssets", LibraryFile("khaoz_native_stale_abi_fixture")),
            Path.Combine(asset, library));
    }

    private static string LibraryFile(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";
}
