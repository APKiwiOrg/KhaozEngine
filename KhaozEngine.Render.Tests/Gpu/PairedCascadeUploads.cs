using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Sdk;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

internal static class PairedCascadeUploads
{
    internal static void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList recording)
    {
        byte[] model = Upload(managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_MODEL_FRAME)!);
        CompareImage(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL, model.AsSpan(688, 304));
        CompareImage(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE, Upload(managed.ManagedCascadeDepthUploadBuffer));

        byte[] Upload(IGpuBuffer buffer)
        {
            var writes = recording.Uploads.Where(upload => ReferenceEquals(upload.Buffer, buffer)).ToArray();
            return writes.Length == 0 ? [] : Assert.Single(writes).Data!;
        }

        void CompareImage(khaoz_render_diagnostic_kind kind, ReadOnlySpan<byte> expected)
        {
            int bytes = native.CopyNativeRecordedDiagnostics((uint)kind, []);
            Assert.Equal(expected.Length, bytes);
            if (bytes == 0) return;
            byte[] actual = new byte[bytes];
            Assert.Equal(bytes, native.CopyNativeRecordedDiagnostics((uint)kind, actual));
            int firstDifference = expected.CommonPrefixLength(actual);
            if (firstDifference != bytes)
            {
                int lane = firstDifference / sizeof(float) * sizeof(float);
                throw new XunitException($"{kind} byte {firstDifference}: expected {expected[firstDifference]:X2}, " +
                    $"got {actual[firstDifference]:X2}. Float {BitConverter.ToSingle(expected[lane..]):R} vs " +
                    $"{BitConverter.ToSingle(actual.AsSpan(lane)):R}.");
            }
        }
    }
}
