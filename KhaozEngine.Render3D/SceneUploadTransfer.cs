using System;

namespace KhaozEngine.Render3D;

/// <summary>One copy of an admitted upload, advanced within a byte allowance. It keeps four-byte alignment until its
/// tail and stays within one row of <paramref name="rowBytes"/> at a time, or in one run when that is zero.</summary>
internal sealed class SceneUploadTransfer(SceneUploadTarget target, byte[] bytes, int rowBytes = 0)
{
    int _offset;

    internal bool Finished => _offset == bytes.Length;

    internal long Advance(long allowance)
    {
        int left = bytes.Length - _offset;
        int count = (int)Math.Min(left, Math.Min(allowance, int.MaxValue));
        if (rowBytes > 0) count = Math.Min(count, rowBytes - _offset % rowBytes);
        // All production buffer formats and destination offsets have a two-byte minimum alignment.
        if (count < left) count -= count % 4;
        if (count == 0) return 0;
        target.Write(bytes, _offset, count);
        _offset += count;
        return count;
    }
}
