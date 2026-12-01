using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Native;

internal static class NativeDiagnosticProbe
{
    internal static unsafe void Verify()
    {
        var record = RecordException();
        fixed (byte* message = "écho"u8)
            _ = record(message);

        uint initialLength = uint.MaxValue;
        uint workerLength = 0;
        var worker = new Thread(() =>
        {
            initialLength = KhaozNative.khaoz_last_error_message(null, 0);
            fixed (byte* message = "worker"u8)
                _ = record(message);
            workerLength = KhaozNative.khaoz_last_error_message(null, 0);
        });
        worker.Start();
        worker.Join();

        Assert.Equal(0u, initialLength);
        Assert.Equal(6u, workerLength);
        sbyte* buffer = stackalloc sbyte[4] { -1, -1, -1, -1 };
        Assert.Equal(5u, KhaozNative.khaoz_last_error_message(buffer, 3));
        Assert.Equal(unchecked((sbyte)0xC3), buffer[0]);
        Assert.Equal(unchecked((sbyte)0xA9), buffer[1]);
        Assert.Equal((sbyte)0, buffer[2]);
        Assert.Equal((sbyte)-1, buffer[3]);
    }

    internal static unsafe void VerifyUtf8()
    {
        var record = RecordException();
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        Assert.Equal("\u00E9\u20AC\U0001D11E", ReadDiagnostic("\u00E9\u20AC\U0001D11E"u8));

        byte[][] invalidMessages =
        [
            [0x80, 0],
            [0xC0, 0x80, 0],
            [0xC2, 0x41, 0],
            [0xE0, 0x80, 0x80, 0],
            [0xE2, 0x82, 0],
            [0xED, 0xA0, 0x80, 0],
            [0xF0, 0x80, 0x80, 0x80, 0],
            [0xF4, 0x90, 0x80, 0x80, 0],
            [0xF5, 0x80, 0x80, 0x80, 0],
        ];
        foreach (byte[] invalid in invalidMessages)
            Assert.NotEmpty(ReadDiagnostic(invalid));

        string ReadDiagnostic(ReadOnlySpan<byte> bytes)
        {
            fixed (byte* message = bytes)
                Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_INTERNAL, record(message));
            uint length = KhaozNative.khaoz_last_error_message(null, 0);
            byte[] buffer = new byte[length + 1];
            fixed (byte* destination = buffer)
                Assert.Equal(length, KhaozNative.khaoz_last_error_message((sbyte*)destination, length + 1));
            return utf8.GetString(buffer.AsSpan(0, (int)length));
        }
    }

    private static unsafe delegate* unmanaged[Cdecl]<byte*, int> RecordException()
        => (delegate* unmanaged[Cdecl]<byte*, int>)NativeLibrary.GetExport(
            NativeLibraryGate.Require(), "khaoz_test_record_exception");
}
