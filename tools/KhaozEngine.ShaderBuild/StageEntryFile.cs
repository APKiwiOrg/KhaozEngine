using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace KhaozEngine.ShaderBuild;

internal sealed record CachedStage(
    string Key, IReadOnlyDictionary<string, string> Dependencies, byte[] Code, string Reflection, string Diagnostics);

/// <summary>The bytes of one cached stage: a SHA-256 of the rest, the key and dependency hashes, then the compressed outputs.</summary>
internal static class StageEntryFile
{
    public const string Extension = ".stage";

    public static byte[] Encode(CachedStage stage)
    {
        using var file = new MemoryStream();
        file.Write(stackalloc byte[SHA256.HashSizeInBytes]);
        using (var header = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            header.Write(stage.Key);
            header.Write(stage.Dependencies.Count);
            foreach (var (path, hash) in stage.Dependencies)
            {
                header.Write(path);
                header.Write(hash);
            }
        }
        using (var outputs = new BinaryWriter(new BrotliStream(file, CompressionLevel.Fastest, leaveOpen: true), Encoding.UTF8))
        {
            outputs.Write(stage.Diagnostics);
            outputs.Write(stage.Reflection);
            outputs.Write(stage.Code.Length);
            outputs.Write(stage.Code);
        }
        var bytes = file.ToArray();
        SHA256.HashData(bytes.AsSpan(SHA256.HashSizeInBytes), bytes);
        return bytes;
    }

    /// <summary>Returns null for damaged bytes, another key or a dependency that is not current.</summary>
    public static CachedStage? Decode(byte[] bytes, string key, Func<string, string, bool> isCurrent)
    {
        if (bytes.Length <= SHA256.HashSizeInBytes
            || !bytes.AsSpan(0, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(bytes.AsSpan(SHA256.HashSizeInBytes))))
            return null;
        using var file = new MemoryStream(bytes, SHA256.HashSizeInBytes, bytes.Length - SHA256.HashSizeInBytes);
        var dependencies = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var header = new BinaryReader(file, Encoding.UTF8, leaveOpen: true))
        {
            if (header.ReadString() != key)
                return null;
            for (var remaining = header.ReadInt32(); remaining > 0; remaining--)
            {
                var path = header.ReadString();
                var hash = header.ReadString();
                if (!isCurrent(path, hash))
                    return null;
                dependencies.Add(path, hash);
            }
        }
        using var outputs = new BinaryReader(new BrotliStream(file, CompressionMode.Decompress), Encoding.UTF8);
        var diagnostics = outputs.ReadString();
        var reflection = outputs.ReadString();
        var code = outputs.ReadBytes(outputs.ReadInt32());
        return dependencies.Count == 0 || reflection.Length == 0 || code.Length == 0
            ? null
            : new CachedStage(key, dependencies, code, reflection, diagnostics);
    }
}
