using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gltf_material_channels;

namespace KhaozEngine.Render3D;

internal sealed class NativeGltfSurfaces(NativeGltfDocument document, khaoz_gltf_image[] images,
    khaoz_gltf_material[] materials, uint singleMaterial)
{
    GltfLoadImages? pictures;
    GltfLoadImages Pictures => pictures ??= new(document, images);

    internal void AdmitMaps(ReadOnlySpan<khaoz_gltf_part> parts)
    {
        foreach (var part in parts) AdmitMaps(part.material);
    }

    internal void AdmitMaps(uint index)
    {
        if (index == KHAOZ_GLTF_NONE) return;
        var row = materials[index];
        Admit(row.base_color);
        Admit(row.normal);
        Admit(row.metallic_roughness);
        if (Emissive(row) != Vector3.Zero) Admit(row.emissive);
    }

    void Admit(uint image)
    {
        if (image != KHAOZ_GLTF_NONE) Pictures.Admit(image);
    }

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
        foreach (var row in materials)
            if (row.has_pbr != 0) Admit(row.base_color);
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
            var average = row.base_color == KHAOZ_GLTF_NONE ? Vector3.One : Pictures.Average(row.base_color);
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

    DecodedImage? StrictDecode(in khaoz_gltf_material row, khaoz_gltf_material_channels channel, GltfDecodeBudget budget,
        GltfDecodeAdmission admission)
    {
        if ((row.textured & (uint)channel) == 0) return null;
        uint index = ImageIndex(row, channel);
        var demand = admission.ImageDemand((int)index);
        return Pictures.DecodeStrict(index, budget, demand);
    }

    DecodedImage? Decode(uint index) => index == KHAOZ_GLTF_NONE ? null : Pictures.Decode(index);

    static uint ImageIndex(in khaoz_gltf_material row, khaoz_gltf_material_channels channel) => channel switch
    {
        KHAOZ_GLTF_MATERIAL_BASE_COLOR => row.base_color,
        KHAOZ_GLTF_MATERIAL_NORMAL => row.normal,
        KHAOZ_GLTF_MATERIAL_METALLIC_ROUGHNESS => row.metallic_roughness,
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    static Vector3 Emissive(khaoz_gltf_material row) =>
        new(row.emissive_factor[0], row.emissive_factor[1], row.emissive_factor[2]);

}
