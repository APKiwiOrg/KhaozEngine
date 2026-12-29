using System;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gltf_material_channels;

namespace KhaozEngine.Render3D;

internal sealed class NativeGltfSurfaces(NativeGltfDocument document, khaoz_gltf_image[] images,
    khaoz_gltf_material[] materials, uint singleMaterial)
{
    internal uint SingleMaterial => singleMaterial;

    internal GltfMaterialMaps Maps(uint index)
    {
        if (index == KHAOZ_GLTF_NONE) return default;
        var row = materials[index];
        Vector3 emissive = Emissive(row);
        return new(Decode(row.base_color), Decode(row.normal), Decode(row.metallic_roughness), row.alpha_cutoff,
            emissive == Vector3.Zero ? null : Decode(row.emissive), emissive);
    }

    internal khaoz_gltf_vec4[] FlattenedColors()
    {
        var colors = new khaoz_gltf_vec4[materials.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            var row = materials[i];
            if (row.has_pbr == 0)
            {
                colors[i].values[0] = 0.8f;
                colors[i].values[1] = 0.8f;
                colors[i].values[2] = 0.8f;
                colors[i].values[3] = 1f;
                continue;
            }
            var factor = row.base_color_factor;
            var average = Decode(row.base_color) is { } image ? GltfLoader.AverageAlbedo(image) : Vector3.One;
            colors[i].values[0] = factor[0] * average.X;
            colors[i].values[1] = factor[1] * average.Y;
            colors[i].values[2] = factor[2] * average.Z;
            colors[i].values[3] = factor[3];
        }
        return colors;
    }

    internal GltfMaterialMaps StrictMaps(uint index, GltfDecodeBudget budget, GltfDecodeAdmission admission)
    {
        if (index == KHAOZ_GLTF_NONE) return default;
        var row = materials[index];
        return new(StrictDecode(row, KHAOZ_GLTF_MATERIAL_BASE_COLOR, budget, admission),
            StrictDecode(row, KHAOZ_GLTF_MATERIAL_NORMAL, budget, admission),
            StrictDecode(row, KHAOZ_GLTF_MATERIAL_METALLIC_ROUGHNESS, budget, admission),
            row.alpha_cutoff, emissive: null, Emissive(row));
    }

    internal uint StrictImage(uint material, khaoz_gltf_material_channels channel)
    {
        var row = materials[material];
        return ImageIndex(row, channel);
    }

    DecodedImage? StrictDecode(in khaoz_gltf_material row, khaoz_gltf_material_channels channel, GltfDecodeBudget budget,
        GltfDecodeAdmission admission)
    {
        if ((row.textured & (uint)channel) == 0) return null;
        uint index = ImageIndex(row, channel);
        using var lease = document.Borrow();
        ReadOnlySpan<byte> bytes = Bytes(index);
        if (bytes.IsEmpty) throw MissingImage();
        try
        {
            var evaluated = admission.ImageDemand((int)index);
            ImageRgba image = ImageRgba.DecodeBounded(bytes, budget.Limits.MaxPeakBytes,
                budget.Limits.MaxImagePixels, budget.Limits, evaluated);
            return new(image.Pixels, image.Width, image.Height, Identity(index, bytes));
        }
        catch (ImageDecodeRefusal error) { throw new GltfDecodeRefusal(error); }
    }

    DecodedImage? Decode(uint image)
    {
        if (image == KHAOZ_GLTF_NONE) return null;
        using var lease = document.Borrow();
        ReadOnlySpan<byte> bytes = Bytes(image);
        if (bytes.IsEmpty) return null;
        var source = MaterialImageCache.Shared.Resolve(Identity(image, bytes), bytes);
        return source is null ? null : new DecodedImage(source);
    }

    internal ReadOnlySpan<byte> Bytes(uint index) =>
        index == KHAOZ_GLTF_NONE ? default : document.ImageBytes(images[index]);

    string Identity(uint index, ReadOnlySpan<byte> bytes)
    {
        var image = images[index];
        if (image.origin == (uint)khaoz_gltf_image_origin.KHAOZ_GLTF_IMAGE_ORIGIN_EXTERNAL)
            return "file:" + document.ExternalPath(image.file);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    static uint ImageIndex(in khaoz_gltf_material row, khaoz_gltf_material_channels channel) => channel switch
    {
        KHAOZ_GLTF_MATERIAL_BASE_COLOR => row.base_color,
        KHAOZ_GLTF_MATERIAL_NORMAL => row.normal,
        KHAOZ_GLTF_MATERIAL_METALLIC_ROUGHNESS => row.metallic_roughness,
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    static Vector3 Emissive(khaoz_gltf_material row) =>
        new(row.emissive_factor[0], row.emissive_factor[1], row.emissive_factor[2]);

    static GltfDecodeRefusal MissingImage() =>
        new(GltfDecodeStatus.Invalid, "Referenced material image is unavailable.");
}
