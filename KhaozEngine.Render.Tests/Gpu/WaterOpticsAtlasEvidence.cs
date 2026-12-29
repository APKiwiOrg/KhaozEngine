using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

internal sealed class WaterOpticsAtlasEvidence(WaterOpticsTriangleField source)
{
    internal object Description => new
    {
        source.TextureWidth,
        source.TextureHeight,
        Format = "R32Float, little-endian, tightly packed rows, mip 0",
        BinRecords = new { FirstTexel = 16, Count = source.BinColumns * source.BinRows, TexelsPerRecord = 2 },
        CandidateOrdinals = new { FirstTexel = (int)source.AtlasScalars[3], Count = source.CandidateReferenceCount },
        Triangles = new { FirstTexel = (int)source.AtlasScalars[4], Count = source.TriangleCount, TexelsPerRecord = 12 },
        EdgeLines = new { FirstTexel = (int)source.AtlasScalars[5], Count = source.EdgeLineCount, TexelsPerRecord = 4 },
    };

    internal void WriteUploaded(string directory) => File.WriteAllBytes(Path.Combine(directory, "atlas-uploaded.r32"),
        MemoryMarshal.AsBytes(source.AtlasScalars));

    internal void WriteReadback(string directory, byte[] readback)
    {
        File.WriteAllBytes(Path.Combine(directory, "atlas-gpu.r32"), readback);
        ReadOnlySpan<byte> uploaded = MemoryMarshal.AsBytes(source.AtlasScalars);
        int first = FirstDifference(uploaded, readback);
        string comparison = Compare(uploaded, readback);
        if (first >= 0 && first < Math.Min(uploaded.Length, readback.Length))
        {
            int texel = first / sizeof(float), word = texel * sizeof(float);
            uint cpu = BinaryPrimitives.ReadUInt32LittleEndian(uploaded[word..]);
            uint gpu = BinaryPrimitives.ReadUInt32LittleEndian(readback.AsSpan(word));
            comparison += $" Texel {texel} ({texel % source.TextureWidth}, {texel / source.TextureWidth}),"
                + $" {NameTexel(texel)}. Uploaded word 0x{cpu:X8}, GPU word 0x{gpu:X8}.";
        }
        File.WriteAllText(Path.Combine(directory, "atlas-comparison.txt"), comparison + Environment.NewLine);
    }

    string NameTexel(int texel)
    {
        ReadOnlySpan<float> header = source.AtlasScalars;
        int candidates = (int)header[3], triangles = (int)header[4], edges = (int)header[5];
        if (texel < 16) return "header";
        if (texel < candidates) return $"bin record {(texel - 16) / 2}, word {(texel - 16) % 2}";
        if (texel < triangles) return $"candidate ordinal {texel - candidates}";
        if (texel < edges)
        {
            int triangle = (texel - triangles) / 12, word = (texel - triangles) % 12;
            return word is 2 or 5 or 8 ? $"triangle {triangle}, vertex {word / 3} signed depth (word {word})"
                : $"triangle {triangle}, word {word}";
        }
        return texel < (int)header[8] ? $"edge line {(texel - edges) / 4}, word {(texel - edges) % 4}" : "padding";
    }

    static string Compare(ReadOnlySpan<byte> uploaded, ReadOnlySpan<byte> readback)
    {
        int first = FirstDifference(uploaded, readback);
        return first < 0 ? $"Equal ({uploaded.Length} bytes)." : first == Math.Min(uploaded.Length, readback.Length)
            ? $"Different lengths at byte {first}. Uploaded {uploaded.Length}, GPU {readback.Length}."
            : $"Different at byte {first}. Uploaded 0x{uploaded[first]:X2}, GPU 0x{readback[first]:X2}.";
    }

    static int FirstDifference(ReadOnlySpan<byte> uploaded, ReadOnlySpan<byte> readback)
    {
        int limit = Math.Min(uploaded.Length, readback.Length);
        for (int offset = 0; offset < limit; offset++)
            if (uploaded[offset] != readback[offset]) return offset;
        return uploaded.Length == readback.Length ? -1 : limit;
    }
}
