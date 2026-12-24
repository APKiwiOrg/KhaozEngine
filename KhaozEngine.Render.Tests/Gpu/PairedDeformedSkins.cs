using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Sdk;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds the streams of a CPU skinned native frame to the bytes the managed renderer uploaded for it.</summary>
internal static class PairedDeformedSkins
{
    internal static void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList recording)
    {
        CompareStream(KHAOZ_RENDER_IMAGE_DEFORMED_VERTICES);
        CompareStream(KHAOZ_RENDER_IMAGE_DEFORMED_INSTANCES);

        void CompareStream(khaoz_render_image_kind kind)
        {
            var buffer = managed.ManagedFrameUploadBuffer(kind);
            byte[] expected = Assert.Single(recording.Uploads, upload => ReferenceEquals(upload.Buffer, buffer)).Data!;
            var actual = new byte[native.CopyNativePackedImage(kind, [])];
            Assert.Equal(expected.Length, actual.Length);
            Assert.Equal(actual.Length, native.CopyNativePackedImage(kind, actual));
            int difference = expected.AsSpan().CommonPrefixLength(actual);
            if (difference != expected.Length)
                throw new XunitException($"{kind} byte {difference}: expected {expected[difference]:X2}, got {actual[difference]:X2}.");
        }
    }
}
