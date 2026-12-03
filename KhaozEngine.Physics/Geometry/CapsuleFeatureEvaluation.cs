using System;

namespace KhaozEngine.Physics.Geometry;

internal readonly struct CapsuleFeatureEvaluation(CapsuleFeatureResult result, CapsuleIncidentFace[]? faces = null,
    int[]? addresses = null, int featureAddress = -1)
{
    internal CapsuleFeatureResult Result { get; } = result;
    internal ReadOnlySpan<CapsuleIncidentFace> Faces => faces;

    internal static CapsuleFeatureEvaluation Refused(CapsuleFeatureStatus status, int required = 0) =>
        new(CapsuleFeatureResult.Refused(status, required));

    internal void CopyTo(Span<CapsuleIncidentFace> destination, out int authoredFeature, AuthoredSupportOutput authored)
    {
        authoredFeature = Result.Status == CapsuleFeatureStatus.Complete ? featureAddress : -1;
        if (faces is null) return;
        faces.AsSpan().CopyTo(destination);
        if (addresses is null) return;
        for (int i = 0; i < addresses.Length; i++) authored.Write(i, addresses[i]);
    }
}
