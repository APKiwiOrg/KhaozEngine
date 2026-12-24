using System;
using KhaozEngine.Platform;
using KhaozEngine.Windowing;

namespace KhaozEngine.Game;

/// <summary>Where this process runs, as far as it decides whether a message would reach a player.</summary>
internal readonly record struct StartupFailureSurroundings(
    bool Desktop, bool ContinuousIntegration, bool Unattended, StandardStreamKind Output, StandardStreamKind Error)
{
    internal static StartupFailureSurroundings Read() => new(
        DesktopSession.IsPresent,
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")),
        FrameLimit.Read() > 0 || Environment.GetEnvironmentVariable("KE_AUTOMATION") == "1",
        StandardStream.Output,
        StandardStream.Error);

    internal bool HasPlayer(bool suppressed)
        => !suppressed && Desktop && !ContinuousIntegration && !Unattended && !IsCaptured(Output) && !IsCaptured(Error);

    // A box in a run nobody watches would hold it for ever, so a stream the system can't name counts as captured.
    static bool IsCaptured(StandardStreamKind stream)
        => stream is StandardStreamKind.File or StandardStreamKind.Pipe or StandardStreamKind.Socket or StandardStreamKind.Unknown;
}
