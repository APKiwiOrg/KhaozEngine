using System;
using System.Diagnostics;
using System.IO;
using KhaozEngine.Tools.Coverage;
using Xunit;

namespace KhaozEngine.Tests.Tools.Coverage;

/// <summary>Starts the coverage executable under test. Ordinary tooling CI runs the source-built tool assembly through
/// `dotnet`. An absolute `KE_COVERAGE_TOOL_EXECUTABLE` selects an installed `ke-coverage` instead, so a candidate
/// package runs exactly the same assertions. The selection never installs or changes a global tool.</summary>
internal static class CoverageToolProcess
{
    internal const string ExecutableVariable = "KE_COVERAGE_TOOL_EXECUTABLE";

    /// <summary>The installed executable, or the source-built tool assembly when none is selected.</summary>
    internal static string Selected => Installed() ?? typeof(Program).Assembly.Location;

    internal static ProcessStartInfo Create(string[] args) => Create(args, Installed());

    /// <summary>The source-built tool with no library path from outside, so only the libraries in its own folder count.</summary>
    internal static ProcessStartInfo CreateSource(string[] args, string workingDirectory) =>
        CreateSource(args, workingDirectory, typeof(Program).Assembly.Location);

    /// <summary>A copy of the source-built tool that lacks khaoz_native.</summary>
    internal static ProcessStartInfo CreateSourceWithoutNativeLibrary(string[] args, string workingDirectory)
    {
        string assembly = typeof(Program).Assembly.Location, source = Path.GetDirectoryName(assembly)!;
        string copy = Path.Combine(workingDirectory, "tool-without-native-library");
        Directory.CreateDirectory(copy);
        foreach (string file in Directory.EnumerateFiles(source))
            if (!Path.GetFileName(file).Contains("khaoz_native", StringComparison.OrdinalIgnoreCase))
                File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        Assert.Empty(Directory.EnumerateFiles(copy, "*khaoz_native*", SearchOption.AllDirectories));
        return CreateSource(args, workingDirectory, Path.Combine(copy, Path.GetFileName(assembly)));
    }

    static ProcessStartInfo CreateSource(string[] args, string workingDirectory, string assembly)
    {
        var start = Create(args, installed: null, assembly);
        start.WorkingDirectory = workingDirectory;
        start.Environment.Remove("KE_RUNTIME_IMAGE_CODEC");
        start.Environment.Remove("LD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
        return start;
    }

    static ProcessStartInfo Create(string[] args, string? installed, string? source = null)
    {
        var start = new ProcessStartInfo(installed ?? Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (installed == null) start.ArgumentList.Add(source ?? typeof(Program).Assembly.Location);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        start.Environment["KE_GPU_TESTS"] = "0";
        return start;
    }

    static string? Installed()
    {
        string? path = Environment.GetEnvironmentVariable(ExecutableVariable);
        if (string.IsNullOrEmpty(path)) return null;
        // A relative name could resolve to some other tool on the search path, which would prove nothing.
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new InvalidOperationException(ExecutableVariable + " must name an existing executable by absolute path.");
        return path;
    }
}
