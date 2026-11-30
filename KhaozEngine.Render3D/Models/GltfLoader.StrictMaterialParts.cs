using System;
using System.Collections.Generic;
using KhaozEngine.Render2D;
using SharpGLTF.Schema2;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    /// <summary>Opt-in complete decode with one shared reservation covering model, weld, images and copies.</summary>
    public static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterialsStrict(ReadOnlyMemory<byte> glb, string identity,
        GltfDecodeBudget budget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        return LoadPartsWithMaterialsStrict(glb, identity, budget, GltfDecodeAdmission.Measure(glb, budget));
    }

    internal static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterialsStrict(ReadOnlyMemory<byte> glb, string identity,
        GltfDecodeBudget budget, GltfDecodeAdmission admission)
    {
        var capacity = admission.Capacity;
        if (!admission.Allowed || !budget.TryReserve(admission.OwnedBytes, admission.PeakBytes - admission.OwnedBytes, out capacity))
            throw new GltfDecodeRefusal(GltfDecodeStatus.CapacityExceeded, capacity?.Message ?? "glTF decode allowance exceeded for " + identity) { Capacity = capacity };
        bool success = false;
        try
        {
            var result = TranslateModelErrors(identity,
                () => BuildParts(LoadModel(glb, identity), identity, readMaps: material => StrictMaps(material, budget, admission), admitted: true));
            success = true;
            return result;
        }
        finally
        {
            budget.ReleaseTemporary(admission.PeakBytes - admission.OwnedBytes);
            if (!success) budget.ReleaseOwned(admission.OwnedBytes);
        }
    }

    static GltfMaterialMaps StrictMaps(SharpGLTF.Schema2.Material? material, GltfDecodeBudget budget, GltfDecodeAdmission admission)
    {
        // Admission refuses the emissive texture and every material extension, so a strict material glows only
        // through its core emissiveFactor. The decoded arrays stay owned by this load, because the budget accounts
        // for them, and still carry their identity so a scene uploads one texture per image.
        if (material is null) return default;
        return new(Decode("BaseColor"), Decode("Normal"), Decode("MetallicRoughness"), ReadAlphaCutoff(material),
            emissive: null, ReadEmissiveFactor(material));
        DecodedImage? Decode(string key)
        {
            if (material.FindChannel(key)?.Texture is null) return null;
            if (ChannelImage(material, key) is not { } source)
                throw new GltfDecodeRefusal(GltfDecodeStatus.Invalid, "Referenced material image is unavailable.");
            try
            {
                string identity = ImageIdentity(source, assetDirectory: null);
                string keyForDemand = string.IsNullOrEmpty(source.SourcePath) ? identity : EmbeddedImageIdentity(source.Content.Span);
                var evaluated = admission.ImageDemand(keyForDemand);
                ImageRgba image = ImageRgba.DecodeBounded(source.Content.Span, budget.Limits.MaxPeakBytes,
                    budget.Limits.MaxImagePixels, budget.Limits, evaluated);
                return new(image.Pixels, image.Width, image.Height, identity);
            }
            catch (ImageDecodeRefusal ex) { throw new GltfDecodeRefusal((GltfDecodeStatus)ex.Status, ex.Message); }
        }
    }
}
