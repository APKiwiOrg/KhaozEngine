using System;
using System.IO;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    internal unsafe byte[] ReadTraceSettings()
    {
        using var read = EnterQuery();
        khaoz_counts counts = default;
        int status = _native.ReadTraceSettings(null, 0, &counts);
        if (status != (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY || counts.required == 0)
            PhysicsBatch.Check(status);

        var bytes = new byte[checked((int)counts.required)];
        fixed (byte* destination = bytes)
            PhysicsBatch.Check(_native.ReadTraceSettings(destination, (uint)bytes.Length, &counts));
        if (counts.written != bytes.Length || counts.required != bytes.Length)
            throw new InvalidDataException("The native solver trace did not fill its declared byte count.");
        return bytes;
    }
}
