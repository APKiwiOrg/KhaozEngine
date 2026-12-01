using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace KhaozEngine.Tests.Native;

public static class ImageCodecTestProcess
{
    public const string CodecVariable = "KE_RUNTIME_IMAGE_CODEC";

    public static Task<string> Run(Assembly entryAssembly, string? provider, bool staleAbi, params string[] args)
    {
        string? fixture = staleAbi
            ? Path.Combine(System.AppContext.BaseDirectory, "ImageCodecTestAssets",
                NativeTestProcess.LibraryFile("khaoz_native_stale_abi_fixture"))
            : null;
        return NativeTestProcess.Run(entryAssembly, new Dictionary<string, string?> { [CodecVariable] = provider },
            fixture, args);
    }
}
