using System;
using System.IO;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalVisibilityFrozenDClosure
{
    internal enum Role { Prepare, DepthStore, Resolve, Accumulate, AccumulateDisplay }
    internal enum Lock { Precise, Ordered }

    internal static string FullscreenVertex => Read("fullscreen.vert");
    internal static string Decision => Read("decision.frag");
    internal static string FxcDecision => Read("decision-fxc.frag");

    internal static string Fragment(Role role, bool half, Lock lockRelease, bool precisionFloor = false,
        bool neverReleases = false)
    {
        if (role == Role.Prepare) return Read("prepare.frag");
        if (role == Role.DepthStore) return Read("depth-store.frag");

        string body = Read(role switch
        {
            Role.Resolve => "resolve.frag",
            Role.Accumulate or Role.AccumulateDisplay => "accumulate.frag",
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        });
        if (lockRelease == Lock.Ordered)
            body = ReplaceOnce(body, Read("lock-release-precise"), Read("lock-release-ordered"));
        if (precisionFloor)
            body = ReplaceOnce(body, Read("clip-original"), Read("clip-precision-floor"));
        if (neverReleases)
            body = ReplaceOnce(body, "abs(signedVisibilityChange) > VisibilityReleaseThreshold",
                "abs(signedVisibilityChange) > 2.0");

        string precision = Read(half ? "precision-half" : "precision-full");
        string display = role == Role.AccumulateDisplay ? "#define TemporalAtDisplaySize\n" : "";
        return precision + display + body;
    }

    static string ReplaceOnce(string source, string original, string replacement)
    {
        int at = source.IndexOf(original, StringComparison.Ordinal);
        if (at < 0 || source.IndexOf(original, at + original.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidDataException("The frozen GLSL fragment must contain exactly one copy of the splice.");
        return source[..at] + replacement + source[(at + original.Length)..];
    }

    static string Read(string name) => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-visibility-frozen", name + ".glsl"));
}
