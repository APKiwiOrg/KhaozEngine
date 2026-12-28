using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

internal static class TileContentPath
{
    internal static unsafe string Resolve(string contentRoot, string directory, string reference)
    {
        try
        {
            fixed (char* rootChars = contentRoot, directoryChars = directory, referenceChars = reference)
            {
                var root = TileFileHandle.PathView(rootChars, contentRoot.Length);
                var basePath = TileFileHandle.PathView(directoryChars, directory.Length);
                var name = TileFileHandle.TextView(referenceChars, reference.Length);
                Span<char> shortPath = stackalloc char[512];
                uint required;
                khaoz_tiles_refusal refusal;
                int status;
                fixed (char* output = shortPath)
                    status = khaoz_tiles_resolve_content_path(&root, &basePath, &name, (ushort*)output,
                        (uint)shortPath.Length, &required, &refusal);
                if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
                {
                    TileNativeRefusal.ThrowIfFileFailed(status, refusal, reference);
                    return new string(shortPath[..checked((int)required)]);
                }

                char[] longPath = new char[checked((int)required)];
                fixed (char* output = longPath)
                    status = khaoz_tiles_resolve_content_path(&root, &basePath, &name, (ushort*)output,
                        (uint)longPath.Length, &required, &refusal);
                TileNativeRefusal.ThrowIfFileFailed(status, refusal, reference);
                return new string(longPath, 0, checked((int)required));
            }
        }
        catch (EntryPointNotFoundException)
        {
            throw new NativeLibraryUnavailableException(NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });
        }
    }
}
