using System;
using System.Runtime.CompilerServices;
using KhaozEngine.Render3D.Internal.Animation;

namespace KhaozEngine.Tests;

/// <summary>Sets how this test process evaluates animation, before anything is constructed.</summary>
internal static class AnimationTestHost
{
    /// <summary>managed, portable or native. Unset leaves the engine's own choice.</summary>
    internal const string Variable = "KE_TEST_ANIMATION";

    internal static AnimationEngine? Requested { get; private set; }

    [ModuleInitializer]
    internal static void Configure()
    {
        NativeClipUpload.VerifyLoadedTracks = true;
        Requested = Environment.GetEnvironmentVariable(Variable) switch
        {
            null or "" => null,
            "managed" => AnimationEngine.Managed,
            "portable" => AnimationEngine.Portable,
            "native" => AnimationEngine.Native,
            var other => throw new InvalidOperationException($"{Variable} does not take '{other}'."),
        };
        AnimationEngines.Override = Requested;
    }
}
