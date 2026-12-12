using System;

namespace KhaozEngine.Tests.Gpu;

internal static class NativeGoldenCapture
{
    internal static void Run(GoldenSnapshotTests fixture, string name, bool alternate)
    {
        Action capture = name switch
        {
            nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene) =>
                () => fixture.CaptureAtmosphereOffScene(alternate),
            nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip) =>
                () => fixture.CaptureOutlineScene(alternate),
            _ => typeof(GoldenSnapshotTests).GetMethod(name)!.CreateDelegate<Action>(fixture),
        };
        capture();
    }

    internal sealed class Verified : Exception { }
}
