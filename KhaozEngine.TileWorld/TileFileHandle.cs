using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

internal sealed class TileFileHandle() : SafeHandle(IntPtr.Zero, ownsHandle: true)
{
    public override bool IsInvalid => handle == IntPtr.Zero;

    internal void Own(ulong token) => SetHandle(unchecked((nint)token));

    internal TResult Borrow<TResult>(Func<ulong, TResult> use)
    {
        bool borrowed = false;
        try
        {
            DangerousAddRef(ref borrowed);
            return use(Token);
        }
        finally
        {
            if (borrowed) DangerousRelease();
        }
    }

    internal byte[] Read(khaoz_tiles_file_data_kind kind) => Borrow(token => Read(token, kind));

    internal static unsafe khaoz_tiles_file_path PathView(char* path, int length) =>
        new() { byte_size = (uint)sizeof(khaoz_tiles_file_path), abi_version = KHAOZ_NATIVE_ABI_VERSION, path = TextView(path, length) };

    internal static unsafe khaoz_tiles_text_view TextView(char* text, int length) =>
        new() { units = (ushort*)text, count = (uint)length, present = 1 };

    private static unsafe byte[] Read(ulong token, khaoz_tiles_file_data_kind kind)
    {
        uint required;
        int status = khaoz_tiles_file_data(token, (uint)kind, null, 0, &required);
        if (status == (int)KHAOZ_OK && required == 0) return [];
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY || required == 0)
            throw new InvalidDataException($"Native tiles could not size file data ({(khaoz_status_code)status}).");
        byte[] bytes = GC.AllocateUninitializedArray<byte>(checked((int)required));
        fixed (byte* destination = bytes)
        {
            status = khaoz_tiles_file_data(token, (uint)kind, destination, (uint)bytes.Length, &required);
            if (status != (int)KHAOZ_OK || required != bytes.Length)
                throw new InvalidDataException($"Native tiles could not copy file data ({(khaoz_status_code)status}).");
        }
        return bytes;
    }

    private ulong Token => unchecked((ulong)(nuint)handle);

    protected override bool ReleaseHandle() => khaoz_tiles_release_file(Token) == (int)KHAOZ_OK;
}
