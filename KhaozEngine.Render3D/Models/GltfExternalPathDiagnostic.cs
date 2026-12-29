using System;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gltf_reason;
using static KhaozEngine.Native.Interop.khaoz_gltf_table;

namespace KhaozEngine.Render3D;

internal static class GltfExternalPathDiagnostic
{
    internal static string? Read(ReadOnlyMemory<byte> bytes, in khaoz_gltf_refusal refusal)
    {
        if ((khaoz_gltf_reason)refusal.reason is not
            (KHAOZ_GLTF_REASON_EXTERNAL_PATH_ROOTED or KHAOZ_GLTF_REASON_EXTERNAL_PATH_CHARACTER or
             KHAOZ_GLTF_REASON_EXTERNAL_PATH_NAMES_NO_FILE or KHAOZ_GLTF_REASON_EXTERNAL_PATH_DEVICE_NAME or
             KHAOZ_GLTF_REASON_EXTERNAL_PATH_PART_ENDING))
            return null;
        string? table = (khaoz_gltf_table)refusal.table switch
        {
            KHAOZ_GLTF_TABLE_BUFFERS => "buffers",
            KHAOZ_GLTF_TABLE_IMAGES => "images",
            _ => null,
        };
        if (table is null) return null;

        // The reader refuses these URIs before returning a document or an external-file request.
        try
        {
            var chunk = GltfByteImagePolicy.FindJsonChunk(bytes);
            using var json = JsonDocument.Parse(chunk.IsEmpty ? bytes : chunk);
            if (!json.RootElement.TryGetProperty(table, out var rows) || refusal.index >= rows.GetArrayLength() ||
                !rows[(int)refusal.index].TryGetProperty("uri", out var uri) || uri.GetString() is not { } path)
                return null;
            return JsonSerializer.Serialize(path);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }
}
