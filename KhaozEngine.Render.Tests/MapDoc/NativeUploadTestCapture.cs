using KhaozEngine.Tests.Gpu;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>Captures an upload scene with the observation of the paired renderers.</summary>
internal static class NativeUploadTestCapture
{
    // The map editor tests link the scene without that observation.
    internal static byte[] Capture(this NativeUploadTestScene host) =>
        SkinnedFixturePreview.Observe(host.Device.Inner, host.Scene, 64, 48, () => { host.Render(); return host.Readback(); });
}
