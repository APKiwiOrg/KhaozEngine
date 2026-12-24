using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>Content digests for Metal pipeline diagnostics.</summary>
    internal static class MetalShaderKey
    {
        internal static string HashUtf8(string text)
            => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        internal static string Digest(Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true)) write(writer);
            return Convert.ToHexStringLower(SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length))));
        }

    }
}
