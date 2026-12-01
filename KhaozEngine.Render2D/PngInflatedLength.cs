using System;
using static KhaozEngine.Render2D.ImageDecodeAdmission;

namespace KhaozEngine.Render2D;

internal static class PngInflatedLength
{
    internal static long Measure(ReadOnlySpan<byte> encoded)
    {
        var reader = new PngDeflateReader(encoded);
        int method = reader.ReadBits(8), flags = reader.ReadBits(8);
        if ((method & 15) != 8 || (flags & 32) != 0 || (method * 256 + flags) % 31 != 0)
            throw Invalid("PNG has an unsupported zlib header.");

        Span<byte> lengths = stackalloc byte[288 + 32];
        var literalTree = new DeflateCodeTree(stackalloc ushort[16], stackalloc ushort[288]);
        var distanceTree = new DeflateCodeTree(stackalloc ushort[16], stackalloc ushort[32]);
        long bytes = 0;
        bool final;
        do
        {
            final = reader.ReadBits(1) != 0;
            int type = reader.ReadBits(2);
            switch (type)
            {
                case 0:
                    bytes += reader.SkipStored();
                    break;
                case 1:
                    Fixed(lengths, literalTree, distanceTree);
                    bytes = CountCodes(ref reader, literalTree, distanceTree, bytes);
                    break;
                case 2:
                    Dynamic(ref reader, lengths, literalTree, distanceTree);
                    bytes = CountCodes(ref reader, literalTree, distanceTree, bytes);
                    break;
                default:
                    throw Invalid("PNG has a reserved DEFLATE block type.");
            }
        } while (!final);
        return bytes;
    }

    private static void Fixed(scoped Span<byte> lengths, scoped DeflateCodeTree literals, scoped DeflateCodeTree distances)
    {
        lengths[..144].Fill(8);
        lengths[144..256].Fill(9);
        lengths[256..280].Fill(7);
        lengths[280..288].Fill(8);
        lengths[288..].Fill(5);
        literals.Build(lengths[..288]);
        distances.Build(lengths[288..]);
    }

    private static void Dynamic(scoped ref PngDeflateReader reader, scoped Span<byte> lengths,
        scoped DeflateCodeTree literals, scoped DeflateCodeTree distances)
    {
        int literalCount = 257 + reader.ReadBits(5);
        int distanceCount = 1 + reader.ReadBits(5);
        int codeCount = 4 + reader.ReadBits(4);
        if (literalCount > 286)
            throw Invalid("PNG has too many DEFLATE literal codes.");
        int total = literalCount + distanceCount;
        Span<byte> codeLengths = stackalloc byte[19];
        codeLengths.Clear();
        ReadOnlySpan<byte> order = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];
        for (int i = 0; i < codeCount; i++)
            codeLengths[order[i]] = (byte)reader.ReadBits(3);

        var lengthTree = new DeflateCodeTree(stackalloc ushort[16], stackalloc ushort[19]);
        lengthTree.Build(codeLengths);
        int offset = 0;
        while (offset < total)
        {
            int code = DeflateCodeTree.Read(lengthTree, ref reader);
            if (code < 16)
            {
                lengths[offset++] = (byte)code;
                continue;
            }
            if (code == 16 && offset == 0)
                throw Invalid("PNG repeats a missing DEFLATE code length.");
            int count = code switch
            {
                16 => 3 + reader.ReadBits(2),
                17 => 3 + reader.ReadBits(3),
                _ => 11 + reader.ReadBits(7),
            };
            if (count > total - offset)
                throw Invalid("PNG has too many DEFLATE code lengths.");
            lengths.Slice(offset, count).Fill(code == 16 ? lengths[offset - 1] : (byte)0);
            offset += count;
        }

        literals.Build(lengths[..literalCount]);
        distances.Build(lengths.Slice(literalCount, distanceCount));
    }

    private static long CountCodes(scoped ref PngDeflateReader reader,
        scoped DeflateCodeTree literals, scoped DeflateCodeTree distances, long bytes)
    {
        ReadOnlySpan<ushort> lengthBases =
            [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
        ReadOnlySpan<ushort> distanceBases =
            [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049,
                3073, 4097, 6145, 8193, 12289, 16385, 24577];
        while (true)
        {
            int code = DeflateCodeTree.Read(literals, ref reader);
            if (code == 256)
                return bytes;
            if (code < 256)
            {
                bytes++;
                continue;
            }

            int lengthCode = code - 257;
            if (lengthCode >= lengthBases.Length)
                throw Invalid("PNG has a reserved DEFLATE length code.");
            int length = lengthBases[lengthCode] + reader.ReadBits(lengthCode is < 8 or 28 ? 0 : (lengthCode - 4) / 4);
            int distanceCode = DeflateCodeTree.Read(distances, ref reader);
            if (distanceCode >= distanceBases.Length)
                throw Invalid("PNG has a reserved DEFLATE distance code.");
            int distance = distanceBases[distanceCode] + reader.ReadBits(distanceCode < 4 ? 0 : distanceCode / 2 - 1);
            if (distance > bytes)
                throw Invalid("PNG has a DEFLATE match before the start of its output.");
            bytes += length;
        }
    }
}
