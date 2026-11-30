using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace KhaozEngine.Tests.Gpu;

internal static class FrozenWaterShaders
{
    internal const string Revision = "bf0ed8096";

    internal static readonly string SurfaceVertex = Load("surface.vert", "f24c8949e7917941d080d5e23fcba1bdb9d32d37f7baeed25d6fbed8c25b6780");
    internal static readonly string ClipmapVertex = Load("clipmap.vert", "b7fd68bfdc6ddb7478f448704259cb90eba095638f6b17dfb2f3ea0a001da52b");
    internal static readonly string SurfaceFragment = Load("surface.frag", "fb67a9550e6cab39bbc9ed0b1ee2508222ef1e625fc792f346a106b765f44824");
    internal static readonly string TriangleFragment = Load("triangle.frag", "f9f3adb7098893e02470d1ab7beccfd078be7f132f756a1ff231fe850948c6f8");

    static string Load(string name, string digest)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "water-optics-frozen", name + ".glsl.gz"));
        using var unpack = new GZipStream(file, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        unpack.CopyTo(buffer);
        byte[] bytes = buffer.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidDataException($"Frozen shader {name} differs from {Revision}.");
        return Encoding.UTF8.GetString(bytes);
    }
}
