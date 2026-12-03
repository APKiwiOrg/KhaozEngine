using System;

namespace KhaozEngine.Gpu.D3D11.Internal;

internal readonly record struct D3D11MappedTextureRows(IntPtr Data, uint RowPitch, ulong ColumnBytes,
    uint FirstRow, int RowBytes, uint RowCount)
{
    internal unsafe void Write(ReadOnlySpan<byte> source)
    {
        for (int row = 0; row < RowCount; row++)
        {
            nint offset = checked((nint)(((ulong)FirstRow + (uint)row) * RowPitch + ColumnBytes));
            source.Slice(row * RowBytes, RowBytes).CopyTo(new Span<byte>((void*)(Data + offset), RowBytes));
        }
    }
}
