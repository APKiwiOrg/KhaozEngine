using System;
using System.Collections.Generic;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Render3D;

internal sealed unsafe class GltfLoadImages(NativeGltfDocument document, khaoz_gltf_image[] images)
{
    internal const long MaxBytes = 1L << 30;

    readonly record struct ByteRange(uint Source, uint File, ulong Offset, ulong Length, nint Owner);

    sealed class Result
    {
        internal string? HashIdentity, FileIdentity, CacheIdentity;
        internal ulong RgbaBytes;
        internal bool Resolved;
        internal MaterialImageSource? Source;
        internal DecodedImage? Strict;
        internal Vector3? Average;
    }

    ByteRange firstKey;
    Result? first;
    Dictionary<ByteRange, Result>? additional;
    ulong encodedBytes, decodedBytes;

    internal void Admit(uint index)
    {
        if (index == KHAOZ_GLTF_NONE) return;
        var row = images[index];
        if (row.length == 0) return;
        var range = Key(row);
        if (Find(range) is not null) return;
        using var lease = document.Borrow();
        ReadOnlySpan<byte> bytes = document.ImageBytes(row);
        Add(ref encodedBytes, (uint)bytes.Length);
        var result = new Result();
        result.CacheIdentity = Identity(result, row, bytes);
        if (MaterialImageCache.Shared.FindLive(result.CacheIdentity) is { } cached)
        {
            result.RgbaBytes = 4UL * (uint)cached.Width * (uint)cached.Height;
            result.Source = cached;
            result.Resolved = true;
        }
        else
        {
            try { result.RgbaBytes = RuntimeImageCodec.ProbeRgbaBytes(bytes); }
            catch (ImageDecodeException error) when (error.Status != ImageDecodeStatus.BackendUnavailable)
            { result.Resolved = true; }
            catch (Exception error) when (!RuntimeImageCodec.IsNative && error is not OutOfMemoryException)
            { result.Resolved = true; }
        }
        Add(ref decodedBytes, result.RgbaBytes);
        Remember(range, result);
    }

    internal DecodedImage? Decode(uint index)
    {
        if (index == KHAOZ_GLTF_NONE || images[index].length == 0) return null;
        var row = images[index];
        var result = Find(Key(row))!;
        if (result.Resolved && result.Source is null) return null;
        string? identity = IsExternal(row) ? result.FileIdentity : result.HashIdentity;
        if (result.Resolved && identity is not null) return new DecodedImage(result.Source!, identity);

        using var lease = document.Borrow();
        ReadOnlySpan<byte> bytes = document.ImageBytes(row);
        if (!result.Resolved)
        {
            result.Source = MaterialImageCache.Shared.Resolve(result.CacheIdentity!, bytes);
            if (result.Source is { } source)
            {
                ulong actual = 4UL * (uint)source.Width * (uint)source.Height;
                if (actual > result.RgbaBytes) Add(ref decodedBytes, actual - result.RgbaBytes);
            }
            result.Resolved = true;
        }
        return result.Source is { } decoded ? new DecodedImage(decoded, Identity(result, row, bytes)) : null;
    }

    internal Vector3 Average(uint index)
    {
        if (index == KHAOZ_GLTF_NONE || images[index].length == 0) return Vector3.One;
        var result = Find(Key(images[index]))!;
        return result.Average ??= Decode(index) is { } decoded ? GltfLoader.AverageAlbedo(decoded) : Vector3.One;
    }

    internal DecodedImage DecodeStrict(uint index, GltfDecodeBudget budget, ImageDecodeDemand demand)
    {
        if (index == KHAOZ_GLTF_NONE || images[index].length == 0)
            throw GltfDecodeAdmission.Invalid("Referenced material image is unavailable.");
        var row = images[index];
        var key = Key(row);
        if (Find(key) is { } known) return known.Strict!.Value;
        using var lease = document.Borrow();
        ReadOnlySpan<byte> bytes = document.ImageBytes(row);
        try
        {
            ImageRgba image = ImageRgba.DecodeBounded(bytes, budget.Limits.MaxPeakBytes,
                budget.Limits.MaxImagePixels, budget.Limits, demand);
            var result = new Result();
            var decoded = new DecodedImage(image.Pixels, image.Width, image.Height, Identity(result, row, bytes));
            result.Strict = decoded;
            Remember(key, result);
            return decoded;
        }
        catch (ImageDecodeRefusal error) { throw new GltfDecodeRefusal(error); }
    }

    Result? Find(ByteRange key) =>
        first is not null && firstKey == key ? first : additional?.GetValueOrDefault(key);

    void Remember(ByteRange key, Result result)
    {
        if (first is null)
        {
            firstKey = key;
            first = result;
        }
        else
        {
            (additional ??= new()).Add(key, result);
        }
    }

    void Add(ref ulong total, ulong bytes) => total = Charge(total, bytes, document.Identity);

    internal static ulong Charge(ulong total, ulong bytes, string identity)
    {
        ulong found = checked(total + bytes);
        if (found > MaxBytes) throw NativeGltfRefusals.Limit(identity, found, MaxBytes);
        return found;
    }

    string Identity(Result result, in khaoz_gltf_image image, ReadOnlySpan<byte> bytes) =>
        IsExternal(image)
            ? result.FileIdentity ??= "file:" + document.ExternalPath(image.file)
            : result.HashIdentity ??= "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    static bool IsExternal(in khaoz_gltf_image image) =>
        image.origin == (uint)khaoz_gltf_image_origin.KHAOZ_GLTF_IMAGE_ORIGIN_EXTERNAL;

    static ByteRange Key(in khaoz_gltf_image row) => new(row.source, row.file, row.offset, row.length, (nint)row.owned);
}
