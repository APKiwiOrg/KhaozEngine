using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Native;

internal static class NativeDiagnosticProbe
{
    internal static unsafe void Verify()
    {
        var seed = (delegate* unmanaged[Cdecl]<byte*, void>)NativeLibrary.GetExport(
            NativeLibraryGate.Require(), "khaoz_test_set_last_error");
        fixed (byte* message = "écho"u8)
            seed(message);

        uint initialLength = uint.MaxValue;
        uint workerLength = 0;
        var worker = new Thread(() =>
        {
            initialLength = KhaozNative.khaoz_last_error_message(null, 0);
            fixed (byte* message = "worker"u8)
                seed(message);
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
}
