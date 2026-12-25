using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace KhaozEngine.ShaderBuild;

/// <summary>Moves a folder and waits for a while if Windows refuses because a program holds one of its files.</summary>
internal static class HeldFolder
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(100);

    // Windows renames no folder with an open file below it, and a virus scanner opens files that were just written or run.
    // These are the two answers, see https://learn.microsoft.com/windows/win32/debug/system-error-codes--0-499-
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int SharingViolation = unchecked((int)0x80070020);

    public static void Move(string source, string destination, TimeSpan timeout, Action<string, string>? move = null)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                (move ?? Directory.Move)(source, destination);
                return;
            }
            catch (IOException problem) when (problem.HResult is AccessDenied or SharingViolation)
            {
                if (Stopwatch.GetElapsedTime(started) >= timeout)
                    throw new ShaderBuildException(
                        ShaderBuildFailure.ToolchainMissing,
                        $"Windows refused for {timeout} to move the slangc folder {source} to {destination}: {problem.Message} "
                        + "Another program probably holds one of its files, often a virus scanner. Build again, or set "
                        + $"{SlangcResolver.OverrideVariable} to a slangc executable to build without the cache.",
                        overrideVariable: SlangcResolver.OverrideVariable,
                        innerException: problem);
            }
            Thread.Sleep(RetryInterval);
        }
    }
}
