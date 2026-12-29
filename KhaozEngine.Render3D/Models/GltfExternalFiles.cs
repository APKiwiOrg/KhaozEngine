using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace KhaozEngine.Render3D;

internal readonly record struct GltfExternalFileRequest(string Model, string Path, string Uri, uint LevelsUp);

internal static class GltfExternalFiles
{
    internal static (string IdentityPath, string OpenPath) Resolve(string model, string modelPath, string relativePath, string uri, uint levelsUp,
        Func<GltfExternalFileRequest, string?>? allow)
    {
        string directory = Path.GetDirectoryName(modelPath)!;
        string path = Path.GetFullPath(relativePath, directory);
        string ancestor = directory;
        for (uint level = 0; level < levelsUp; level++)
        {
            if (Path.GetDirectoryName(ancestor) is not { } parent)
                throw Refuse(GltfImportRefusal.ExternalFileDenied, model, path);
            ancestor = parent;
        }

        if (allow is null) return (path, path);
        string openPath = allow(new(model, path, uri, levelsUp))
            ?? throw Refuse(GltfImportRefusal.ExternalFileDenied, model, path);
        return (path, openPath);
    }

    internal static ReadOnlyMemory<byte> Read(string path, string model, uint fileLimit,
        uint totalLimit = 0, uint alreadyRead = 0)
    {
        using SafeFileHandle file = GltfRegularFile.Open(path, model);
        long length = RandomAccess.GetLength(file);
        bool totalBinds = totalLimit != 0 && totalLimit - alreadyRead < fileLimit;
        uint counted = totalBinds ? alreadyRead : 0;
        uint limit = totalBinds ? totalLimit : fileLimit;
        int remaining = checked((int)(limit - counted));
        if (length > remaining)
            throw NativeGltfRefusals.Limit(model, (ulong)length + counted, limit);

        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
        int count = 0;
        Span<byte> probe = stackalloc byte[1];
        while (true)
        {
            if (count == bytes.Length)
            {
                // A regular file can grow after its length was sampled or advertise a length of zero.
                if (RandomAccess.Read(file, probe, count) == 0) break;
                if (count == remaining)
                    throw NativeGltfRefusals.Limit(model, (ulong)limit + 1, limit);
                Array.Resize(ref bytes, Math.Min(remaining, Math.Max(4096, count * 2)));
                bytes[count++] = probe[0];
                continue;
            }
            int read = RandomAccess.Read(file, bytes.AsSpan(count), count);
            if (read == 0) break;
            count += read;
        }
        return bytes.AsMemory(0, count);
    }

    internal static GltfImportStateException Refuse(GltfImportRefusal reason, string model, string path) =>
        new(reason, $"glTF asset '{model}' may not read '{path}'.")
        { Identity = model, ExternalPath = path };
}
